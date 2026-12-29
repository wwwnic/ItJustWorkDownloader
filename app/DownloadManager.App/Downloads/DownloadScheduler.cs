using System.Collections.Concurrent;
using System.Diagnostics;
using DownloadManager.App.Engine;
using DownloadManager.App.Http;
using DownloadManager.App.Playback;
using DownloadManager.App.Settings;

namespace DownloadManager.App.Downloads;

/// <summary>Create Download input (HTTP API). <paramref name="Force"/> skips the duplicate check (ticket 08).</summary>
/// <param name="Headers">Headers the player sent for the media URL; kept only when the Download works from its media URL.</param>
public sealed record NewDownload(string? PageUrl, string? MediaUrl, string FormatId, string? FormatLabel, string? Title, bool Force = false,
    RequestHeaders? Headers = null, string? WatchPageUrl = null,
    long? SourceSizeBytes = null, bool SizeIsExact = false, double? DurationSeconds = null);

/// <summary>
/// Create File Download input: the request to replay, the probe's answer, the Extension's suggested name.
/// LinkUrl: the address Chrome started from (before redirects), the duplicate key. Force skips the duplicate check.
/// </summary>
public sealed record NewFileDownload(FileRequest Request, string? PageUrl, string? SuggestedName, FileProbe Probe,
    string? LinkUrl = null, bool Force = false);

/// <summary>Create answer: the new Download, or (not forced) what the App already downloaded from that address.</summary>
public sealed record CreateResult(Download? Download, PreviousDownload? Duplicate);

/// <summary>
/// The "already downloaded" answer: the newest row in the Download List asked for at that address, that you still have.
/// Download: that row (with live progress). FileExists: the file is on disk right now. InList: always true (the
/// check only reads the list; kept for the Extension's sake).
/// </summary>
public sealed record PreviousDownload(string Title, DateTimeOffset DownloadedAt, string? FileName, bool FileExists, bool InList,
    [property: System.Text.Json.Serialization.JsonIgnore] Download? Download, bool Possible = false);

/// <summary>Delete answer. FileDeleted: file + partials all removed (false when not asked, or some stayed locked).</summary>
public sealed record DeleteResult(long Id, bool FileDeleted);

/// <summary>
/// Owns the Download state machine (transitions themselves live on <see cref="Download"/>). At most
/// <see cref="AppSettings.MaxDownloads"/> Downloads are Downloading at once; the rest are Waiting and start in
/// Waiting order when a slot frees (order added; resume/retry go to the back).
/// Live progress of Downloading Downloads is kept in memory
/// (<see cref="List"/> overlays it) and written to the store at most every <see cref="SaveInterval"/>,
/// plus on every state change. Pause cancels one Engine run (partial files kept, it ends Paused).
/// Stopping the App cancels the Engine runs without touching their stored state; the next
/// startup turns Downloading/Waiting into Paused.
/// </summary>
public sealed partial class DownloadScheduler(
    DownloadStore store, IEngine engine, IFileEngine fileEngine, AppSettings settings, ILogger<DownloadScheduler> log,
    FormatLister formats, TimeProvider? timeProvider = null, SitePolicy? sites = null)
    : IHostedService
{
    /// <summary>Default number downloading at once; the rest are Waiting.</summary>
    public const int MaxDownloading = AppSettings.DefaultMaxDownloads;

    static readonly TimeSpan SaveInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Guards slots (who is downloading, Waiting → Downloading), file name reservation and every state change.
    /// Lock order: <c>gate</c> before any <c>fetch.Gate</c>.
    /// </summary>
    readonly Lock gate = new();
    readonly CancellationTokenSource stopping = new();
    readonly ConcurrentDictionary<long, Fetch> downloading = new();

    /// <summary>
    /// A Downloading Download being fetched: its live copy (guarded by Gate), the Engine task, and its own
    /// cancel (linked to App stopping; cancel just this fetch, e.g. pause).
    /// </summary>
    sealed class Fetch(Download live, CancellationToken stopping, AppSettings settings, TimeProvider clock)
    {
        public Download Live { get; } = live;
        public Lock Gate { get; } = new();
        /// <summary>Shared with the engine: live connection count (override, else the settings) and the readable Tracks.</summary>
        public TransferControl Control { get; } = new(fragments =>
        {
            int? chosen;
            lock (live) chosen = live.ConnectionsOverride;
            return AppSettings.ClampConnections(chosen ?? (fragments ? settings.StreamConnections : settings.FileConnections));
        });
        public CancellationTokenSource Cancel { get; } = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        public Task Task { get; set; } = Task.CompletedTask;
        /// <summary>Set (under Gate) when the user stopped this fetch: it ends Paused. Unset → App stopping.</summary>
        public bool PausedByUser { get; set; }
        public long? LastProgress { get; set; }

        public Download Snapshot()
        {
            lock (Gate)
            {
                var snapshot = Live.Clone();
                // Allow a few missed one-second polls before treating the speed as unknown.
                if (LastProgress is not long at || clock.GetElapsedTime(at) >= TimeSpan.FromSeconds(5))
                    snapshot.SpeedBytesPerSecond = null;
                return snapshot;
            }
        }
    }

    /// <summary>
    /// Pause: Downloading → Paused (Engine run cancelled, partial files kept; waits until yt-dlp has exited)
    /// or Waiting → Paused. Null when there is no such Download.
    /// </summary>
    /// <exception cref="InvalidTransitionException">Not Downloading or Waiting.</exception>
    public async Task<Download?> PauseAsync(long id)
    {
        lock (gate)
        {
            var d = store.Get(id);
            if (d is null) return null;
            // Not downloading (Waiting, App stopping, or a state that can't pause → throws): just the row.
            if (!(d.State == DownloadState.Downloading && downloading.ContainsKey(id)))
            {
                d.Pause();
                store.Update(d);
                CancelCheck(id);
                ClearRecovery(id);
                StartWaiting();
                return d;
            }
        }
        await StopDownloadingAsync(id);
        var after = Get(id);
        if (after?.State is DownloadState.Done or DownloadState.Failed) // the fetch ended on its own first
            throw new InvalidTransitionException($"The Download ended before it could be paused (it is {after.State}).");
        return after;
    }

    /// <summary>Resume: Paused → Waiting (last in Waiting order; yt-dlp continues from the partial files). Null when unknown.</summary>
    /// <exception cref="InvalidTransitionException">Not Paused.</exception>
    public Task<Download?> ResumeAsync(long id) =>
        Task.FromResult(MoveToWaiting(id, (d, order) => d.Resume(order)));

    /// <summary>Retry: Failed → Waiting (last in Waiting order; error message cleared). Null when unknown.</summary>
    /// <exception cref="InvalidTransitionException">Not Failed.</exception>
    public Task<Download?> RetryAsync(long id) =>
        Task.FromResult(MoveToWaiting(id, (d, order) =>
        {
            if (d.DuplicateWarning) throw new InvalidTransitionException("Choose Download anyway to confirm a duplicate.");
            d.Retry(order);
        }));

    internal Task<Download?> ForceAsync(long id) =>
        Task.FromResult(MoveToWaiting(id, (d, order) =>
        {
            if (!d.DuplicateWarning) throw new InvalidTransitionException("No duplicate to confirm.");
            d.Retry(order);
            d.DuplicateWarning = false;
            d.ForceDuplicate = true;
        }));

    Download? MoveToWaiting(long id, Action<Download, long> transition)
    {
        lock (gate)
        {
            var d = store.Get(id);
            if (d is null) return null;
            transition(d, store.NextWaitingOrder());
            ClearRecovery(id);
            store.Update(d);
            StartWaiting();
            return Get(id);
        }
    }

    /// <summary>
    /// Stops a Downloading Download's Engine run (yt-dlp killed, partial files kept) and waits until it has
    /// ended: the Download is then Paused, its slot is free and the next Waiting has started. Returns false
    /// if it was not downloading (nothing done). Delete (07) calls this before removing a Downloading Download.
    /// </summary>
    public async Task<bool> StopDownloadingAsync(long id)
    {
        if (!downloading.TryGetValue(id, out var fetch)) return false;
        lock (fetch.Gate)
        {
            if (!downloading.TryGetValue(id, out var current) || current != fetch) return false; // just ended; Cancel disposed
            fetch.PausedByUser = true;
            fetch.Cancel.Cancel();
        }
        await fetch.Task;
        return true;
    }

    /// <summary>
    /// Delete: removes the Download from the list, stopping its Engine run first if Downloading (the next
    /// Waiting starts). With <paramref name="deleteFile"/>, also removes its file and partials (retried a
    /// few times while e.g. ffmpeg still holds them). Null when unknown.
    /// </summary>
    public async Task<DeleteResult?> DeleteAsync(long id, bool deleteFile, string? expectedPath = null)
    {
        IReadOnlyList<string> files;
        string? partsDir = null;
        while (true)
        {
            await StopDownloadingAsync(id); // no-op unless Downloading
            lock (gate)
            {
                var d = store.Get(id);
                if (d is null) return null;
                if (downloading.ContainsKey(id)) continue; // resumed and restarted in between: stop again
                if (deleteFile && expectedPath is not null && !string.Equals(expectedPath, d.FilePath ?? "", StringComparison.Ordinal))
                    throw new DownloadFileException("The saved file changed. Review the download before deleting its file.");
                store.Delete(id);
                CancelCheck(id);
                ClearRecovery(id);
                retained.TryRemove(id, out var retainedPlayback);
                StartWaiting();
                if (d.NeedsCheck) return new DeleteResult(id, deleteFile);
                // Listed now, while the row's stem is still known; a new Download can't take this stem
                // while these files exist (FileNames.FreeStem checks the disk).
                files = !deleteFile ? []
                    : d.FileReassigned || d.OutputStem.Length == 0 ? (File.Exists(d.FilePath) ? [d.FilePath!] : [])
                    : d.Kind == DownloadKind.File ? FileDownloadFiles(d)
                    : FilesOfVideo(d);
                // Stream work files: with the file, or when Done (the file is whole, so they are only a second copy).
                if (d.Kind == DownloadKind.Video && (deleteFile || d.State == DownloadState.Done))
                    partsDir = d.OutputStem.Length == 0 ? retainedPlayback?.PartsDir : StreamEngine.PartsDir(d.OutputStem);
                if (files.Count > 0 || partsDir is not null) deletingFiles.Add(id, (files, partsDir));
                break;
            }
        }
        try
        {
            var deleted = deleteFile && await DeleteFilesAsync(files);
            if (partsDir is not null && Directory.Exists(partsDir))
            {
                // The App's own stream work files (Tracks, Fragments).
                try { Directory.Delete(partsDir, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    log.LogWarning(e, "Could not delete {Folder}", partsDir);
                    if (deleteFile) deleted = false;
                }
            }
            return new DeleteResult(id, deleted);
        }
        finally
        {
            if (files.Count > 0 || partsDir is not null)
                lock (gate) deletingFiles.Remove(id);
        }
    }

    /// <summary>A video Download's files on disk, leaving out what other Downloads' stems and files claim.</summary>
    IReadOnlyList<string> FilesOfVideo(Download d)
    {
        var stems = store.Stems();
        return FileNames.FilesOf(d.OutputStem, d.FormatId, d.FilePath, stems.Where(o => o.OutputStem.Length > 0).Select(o => o.OutputStem),
            stems.Where(o => o.Id != d.Id).SelectMany(o => o.Kind == DownloadKind.File && o.OutputStem.Length > 0
                ? FileDownloadPaths(o.OutputStem, o.FilePath)
                : o.FilePath is { } path ? [path] : Array.Empty<string>()));
    }

    /// <summary>True when every file is gone. Retries locked files (ffmpeg may hold one briefly after a kill).</summary>
    async Task<bool> DeleteFilesAsync(IReadOnlyList<string> files)
    {
        var left = files.ToList();
        for (int attempt = 0; ; attempt++)
        {
            left.RemoveAll(f =>
            {
                try { File.Delete(f); return true; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
            });
            if (left.Count == 0) return true;
            if (attempt == DeleteRetries)
            {
                log.LogWarning("Could not delete {Files}", string.Join(", ", left));
                return false;
            }
            await Task.Delay(100 * (attempt + 1));
        }
    }

    /// <summary>A File Download's final file and work files that exist on disk.</summary>
    static IReadOnlyList<string> FileDownloadFiles(Download d) => FileDownloadPaths(d).Where(File.Exists).ToList();

    /// <summary>Every path a File Download owns: final file and work files.</summary>
    static IEnumerable<string> FileDownloadPaths(Download d) => FileDownloadPaths(d.OutputStem, d.FilePath);

    static IEnumerable<string> FileDownloadPaths(string outputStem, string? filePath) =>
        new[] { filePath ?? outputStem, outputStem }.Concat(FileEngine.WorkFiles(outputStem)).Distinct();

    /// <summary>
    /// A video stem "X" and a File Download path "X.ext" would share files on disk (yt-dlp writes "X.ext"),
    /// so each reservation also blocks the other kind. Called under the lock.
    /// </summary>
    bool StemTaken(string stem) =>
        store.IsStemTaken(stem)
        || store.Stems().Any(o => o.FilePath?.StartsWith(stem + ".", StringComparison.OrdinalIgnoreCase) == true
            || o.Kind == DownloadKind.File && o.OutputStem.StartsWith(stem + ".", StringComparison.OrdinalIgnoreCase));

    bool FilePathTaken(string path) =>
        store.IsStemTaken(path)
        || store.Stems().Any(o => string.Equals(path, o.FilePath, StringComparison.OrdinalIgnoreCase)
            || o.Kind == DownloadKind.Video && o.OutputStem.Length > 0 && path.StartsWith(o.OutputStem + ".", StringComparison.OrdinalIgnoreCase));

    const int DeleteRetries = 4; // waits 0.1 + 0.2 + 0.3 + 0.4 s

    /// <summary>One Download with live progress, or null.</summary>
    public Download? Get(long id) => store.Get(id) is { } d ? Live(d) : null;

    /// <summary>The whole Download List, newest first, with live progress.</summary>
    public IReadOnlyList<Download> List() => store.All().Select(Live).ToList();

    /// <summary>A stored row with its live progress (when Downloading) and play links.</summary>
    Download Live(Download d)
    {
        if (!downloading.TryGetValue(d.Id, out var r)) return Decorate(d, null);
        var live = r.Snapshot();
        live.WatchedAt = d.WatchedAt;
        live.ResumeSeconds = d.ResumeSeconds;
        live.PlaybackLength = d.PlaybackLength;
        live.CollectionIds = d.CollectionIds; // memberships can change while a transfer runs
        return Decorate(live, r);
    }

    // ---- Download List views (download-list-search): only the rows returned are decorated ----

    /// <summary>List Version (see <see cref="DownloadStore.Version"/>).</summary>
    public long ListVersion => store.Version;

    /// <summary>The Running block matching the filter, with live progress.</summary>
    public IReadOnlyList<Download> Running(ListFilter filter) => store.Running(filter).Select(Live).ToList();

    /// <summary>A page of the rest of the list (Paused, Done, Failed), newest first.</summary>
    public ListPage Page(ListFilter filter, ListCursor? after, int limit)
    {
        var page = store.Page(filter, after, limit);
        return page with { Items = page.Items.Select(Live).ToList() };
    }

    /// <summary>The rows a page already shows, from the top through a cursor (at most <paramref name="max"/>).</summary>
    public ListPage Through(ListFilter filter, ListCursor through, int max, ListCursor? after = null)
    {
        var page = store.Through(filter, through, max, after);
        return page with { Items = page.Items.Select(Live).ToList() };
    }

    // ---- connections and playback ----

    /// <summary>What was on disk when each Download last stopped (memory only), so a Paused row still shows its buffer.</summary>
    readonly ConcurrentDictionary<long, IReadOnlyList<double[]>> lastBuffered = new();

    void KeepBuffered(Fetch fetch)
    {
        if (MainTrack(fetch.Control.Tracks) is { } t) lastBuffered[fetch.Live.Id] = ToArrays(t.Buffered());
    }

    static IReadOnlyList<double[]> ToArrays(IReadOnlyList<(double From, double To)> ranges) =>
        ranges.Select(r => new[] { Math.Round(r.From, 5), Math.Round(r.To, 5) }).ToList();

    /// <summary>The Track the buffer bar shows: the one with the picture.</summary>
    static PlaybackTrack? MainTrack(IReadOnlyList<PlaybackTrack> tracks) =>
        tracks.FirstOrDefault(t => t.Content != TrackContent.Audio) ?? tracks.FirstOrDefault();

    /// <summary>Fills the playback fields (and Play's availability) of a Download copy.</summary>
    Download Decorate(Download d, Fetch? fetch)
    {
        d.FileAvailable = d.State == DownloadState.Done && File.Exists(d.FilePath);
        var media = d.Kind == DownloadKind.Video || PlaybackLinks.IsMediaFile(d.FilePath ?? d.OutputStem);
        d.CanPlay = !d.NeedsCheck && !d.DuplicateWarning && media &&
            (d.State != DownloadState.Done || d.FileAvailable);
        d.Playable = false;
        d.PlayUrl = null;
        d.Buffered = null;
        var tracks = fetch?.Control.Tracks ?? [];
        if (d.State == DownloadState.Done && d.CanPlay)
        {
            d.Playable = true;
            d.PlayUrl = PlaybackLinks.FilePath(PlayKey(d.Id), d.Id, d.FilePath!);
            d.Buffered = [[0, 1]];
        }
        else if (media && MainTrack(tracks) is { } main)
        {
            d.Playable = true;
            var name = Path.GetFileName(d.FilePath ?? d.OutputStem ?? "video");
            if (main is FileTrack ft && !Path.HasExtension(name)) name += ft.Extension;
            d.PlayUrl = PlaybackLinks.LivePath(PlayKey(d.Id), d.Id, tracks, name);
            d.Buffered = ToArrays(main.Buffered());
        }
        else if (lastBuffered.TryGetValue(d.Id, out var kept))
            d.Buffered = kept;
        if (d.State == DownloadState.Waiting)
        {
            d.WaitReason = !d.NeedsCheck ? "Ready" : checks.ContainsKey(d.Id) ? "Checking" : "Waiting to check";
            DescribeWait(d);
        }
        return d;
    }

    /// <summary>Secret part of a Download's Playback Link (VLC can't send the token header): HMAC of the token.</summary>
    public string PlayKey(long id)
    {
        var mac = System.Security.Cryptography.HMACSHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(settings.Token), System.Text.Encoding.UTF8.GetBytes($"play:{id}"));
        return Convert.ToHexString(mac)[..32].ToLowerInvariant();
    }

    /// <summary>What a player can read of a Download now: its live Tracks, or its file when Done. Null when unknown.</summary>
    public (Download Download, IReadOnlyList<PlaybackTrack> Tracks)? PlaybackOf(long id)
    {
        if (downloading.TryGetValue(id, out var f)) return (Decorate(f.Snapshot(), f), f.Control.Tracks);
        if (store.Get(id) is not { } d) return null;
        return (Decorate(d, null), retained.TryGetValue(id, out var r) ? r.Tracks : []);
    }

    /// <summary>
    /// Tracks of Downloads that stopped (Done or Paused) while a player may still read them, by id: a player that was
    /// watching a stream keeps going to the end after it finishes. A Done stream's work files ("stem.parts") are
    /// deleted once no player has had them open for <see cref="PlaybackKeep"/>.
    /// </summary>
    readonly ConcurrentDictionary<long, Retained> retained = new();

    sealed class Retained(IReadOnlyList<PlaybackTrack> tracks, string? partsDir)
    {
        public IReadOnlyList<PlaybackTrack> Tracks { get; } = tracks;
        /// <summary>Work folder to delete when no player needs it any more (Done streams), else null.</summary>
        public string? PartsDir { get; } = partsDir;
        public long LastUsed = Environment.TickCount64;
    }

    /// <summary>
    /// How long a finished stream's work files stay after the last player request ended. Long, so a VLC paused for a
    /// while still finds the next part (VLC holds no request open while paused on HLS); they also go at App start.
    /// </summary>
    public TimeSpan PlaybackKeep { get; set; } = TimeSpan.FromHours(2);

    Timer? sweeper;

    /// <summary>Player requests still being answered, by Download id: work files never go while one is open.</summary>
    readonly ConcurrentDictionary<long, int> openReads = new();

    /// <summary>
    /// A player request for Download <paramref name="id"/> starts; disposing the result ends it. Work files stay while
    /// any request is open (VLC reads a plain track over one long request) and for <see cref="PlaybackKeep"/> after.
    /// </summary>
    public IDisposable OpenPlayback(long id)
    {
        openReads.AddOrUpdate(id, 1, (_, n) => n + 1);
        TouchPlayback(id);
        return new PlaybackRead(this, id);
    }

    sealed class PlaybackRead(DownloadScheduler s, long id) : IDisposable
    {
        int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 1) return;
            s.TouchPlayback(id);
            if (s.openReads.AddOrUpdate(id, 0, (_, n) => n - 1) <= 0) s.openReads.TryRemove(KeyValuePair.Create(id, 0));
        }
    }

    /// <summary>A player read Download <paramref name="id"/>'s Tracks: its work files stay a while longer.</summary>
    public void TouchPlayback(long id)
    {
        if (retained.TryGetValue(id, out var r)) Interlocked.Exchange(ref r.LastUsed, Environment.TickCount64);
    }

    /// <summary>On Finish: keeps a stopped Download's Tracks readable (called under fetch.Gate).</summary>
    void Retain(Fetch fetch)
    {
        var d = fetch.Live;
        retained.TryRemove(d.Id, out _);
        if (fetch.Control.Tracks is not { Count: > 0 } tracks) return;
        if (d.State == DownloadState.Done)
        {
            if (d.Kind == DownloadKind.Video) retained[d.Id] = new Retained(tracks, StreamEngine.PartsDir(d.OutputStem));
        }
        else if (d.State == DownloadState.Paused) retained[d.Id] = new Retained(tracks, null);
    }

    /// <summary>Deletes the work files of finished streams that no player read for <see cref="PlaybackKeep"/>.</summary>
    void Sweep()
    {
        var now = Environment.TickCount64;
        foreach (var (id, r) in retained)
        {
            if (r.PartsDir is null || openReads.ContainsKey(id)
                || now - Interlocked.Read(ref r.LastUsed) < PlaybackKeep.TotalMilliseconds) continue;
            if (!retained.TryRemove(KeyValuePair.Create(id, r))) continue;
            DeletePartsDir(r.PartsDir);
        }
    }

    void DeletePartsDir(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogWarning(e, "Could not delete {Folder}", dir);
        }
    }

    /// <summary>
    /// Sets (or clears, null) the Download's own connection count; a running Download uses it at once.
    /// Null when unknown.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Not within 1..16.</exception>
    public Download? SetConnections(long id, int? connections)
    {
        if (connections is { } n && (n < AppSettings.MinConnections || n > AppSettings.MaxConnections))
            throw new ArgumentOutOfRangeException(nameof(connections), $"connections must be {AppSettings.MinConnections} to {AppSettings.MaxConnections}");
        lock (gate)
        {
            var d = store.Get(id);
            if (d is null) return null;
            if (downloading.TryGetValue(id, out var f))
            {
                lock (f.Gate)
                {
                    lock (f.Live) f.Live.ConnectionsOverride = connections;
                    store.Update(f.Live);
                }
            }
            else
            {
                d.ConnectionsOverride = connections;
                store.Update(d);
            }
            return Get(id);
        }
    }

    /// <summary>
    /// Start playback only if a slot is free. Leave the current state unchanged when full.
    /// </summary>
    public Download? StartForPlay(long id)
    {
        lock (gate)
        {
            var d = store.Get(id);
            if (d is null) return null;
            if (d.State is DownloadState.Paused or DownloadState.Failed or DownloadState.Waiting && !downloading.ContainsKey(id))
            {
                if (downloading.Count >= settings.MaxDownloads || d.NeedsCheck || d.DuplicateWarning ||
                    !Eligible(d) || !ConfirmReady(d)) return Get(id);
                if (d.State == DownloadState.Paused) d.Resume(0);
                else if (d.State == DownloadState.Failed) d.Retry(0);
                d.Start();
                store.Update(d);
                if (!stopping.IsCancellationRequested) Start(d);
            }
            return Get(id);
        }
    }

    /// <summary>
    /// Adds a Waiting Download, then starts it at once if a slot is free (and nobody waits before it).
    /// Unless forced, does nothing when that address was downloaded before (<see cref="FindPrevious"/>).
    /// </summary>
    public CreateResult Create(NewDownload input)
    {
        lock (gate) // duplicate check + reserve the file name + insert + take a slot atomically
        {
            var key = DuplicateKey.For(input.PageUrl) ?? DuplicateKey.For(input.MediaUrl);
            if (!input.Force && FindPrevious(key) is { } previous)
                return new CreateResult(null, previous);

            var d = new Download
            {
                PageUrl = TrimToNull(input.PageUrl),
                WatchPageUrl = TrimToNull(input.WatchPageUrl),
                SourceSizeBytes = input.SourceSizeBytes > 0 ? input.SourceSizeBytes : null,
                SizeIsExact = input.SourceSizeBytes > 0 && input.SizeIsExact,
                DurationSeconds = input.DurationSeconds > 0 ? input.DurationSeconds : null,
                MediaUrl = TrimToNull(input.MediaUrl),
                Title = TrimToNull(input.Title) ?? TrimToNull(input.PageUrl) ?? input.MediaUrl ?? "",
                FormatId = input.FormatId,
                FormatLabel = TrimToNull(input.FormatLabel) ?? input.FormatId,
                State = DownloadState.Waiting,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            if (!input.Force && FindSimilar(d) is { } similar)
                return new CreateResult(null, similar);

            if (d.PageUrl is null && input.Headers is { } h) // yt-dlp works from the media URL: fetch it like the player did
            {
                d.Referrer = h.Referrer;
                d.Origin = h.Origin;
                d.UserAgent = h.UserAgent;
                d.Cookies = h.Cookies;
            }
            d.OutputStem = FileNames.FreeStem(settings.DownloadFolder, TrimToNull(input.Title), StemTaken);
            d.WaitingOrder = store.NextWaitingOrder();
            store.Insert(d, key);
            StartWaiting();
            return new CreateResult(downloading.TryGetValue(d.Id, out var r) ? r.Snapshot() : store.Get(d.Id) ?? d, null);
        }
    }

    /// <summary>
    /// Adds a Waiting File Download, then starts it at once if a slot is free. Name: the server's, else the
    /// suggested one, else the URL's. Unless forced, does nothing when that link was downloaded before.
    /// </summary>
    public CreateResult CreateFile(NewFileDownload input)
    {
        lock (gate)
        {
            var key = DuplicateKey.For(input.LinkUrl) ?? DuplicateKey.For(input.Request.Url);
            if (!input.Force && FindPreviousFile(input.LinkUrl, input.Request.Url) is { } previous)
                return new CreateResult(null, previous);
            var name = input.Probe.FileName ?? TrimToNull(input.SuggestedName) ?? NameFromUrl(input.Request.Url);
            var d = new Download
            {
                Kind = DownloadKind.File,
                LinkUrl = input.LinkUrl,
                PageUrl = TrimToNull(input.PageUrl),
                MediaUrl = input.Request.Url,
                Referrer = TrimToNull(input.Request.Referrer),
                Cookies = TrimToNull(input.Request.Cookies),
                UserAgent = TrimToNull(input.Request.UserAgent),
                FormatId = FileFormatId,
                FormatLabel = ConnectionsLabel(1),
                TotalBytes = input.Probe.Size,
                State = DownloadState.Waiting,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            d.OutputStem = FileNames.FreeFilePath(settings.DownloadFolder, name, FilePathTaken);
            d.Title = Path.GetFileName(d.OutputStem);
            d.WaitingOrder = store.NextWaitingOrder();
            store.Insert(d, key);
            StartWaiting();
            return new CreateResult(downloading.TryGetValue(d.Id, out var r) ? r.Snapshot() : store.Get(d.Id) ?? d, null);
        }
    }

    /// <summary>Format id of every File Download.</summary>
    public const string FileFormatId = "file";

    static string ConnectionsLabel(int n) => n == 1 ? "1 connection" : $"{n} connections";

    /// <summary>Last path part of the URL, decoded; null when there is none.</summary>
    static string? NameFromUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        var last = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        return last is null ? null : TrimToNull(Uri.UnescapeDataString(last));
    }

    /// <summary>
    /// The "already downloaded" check, the same for videos and files: is a row in the Download List asked for at that
    /// address (<see cref="DuplicateKey"/>) something you still have? Waiting, Downloading, Paused and Failed rows
    /// count (you'd resume or retry it); a Done row counts unless its file was deleted. A deleted row is forgotten.
    /// Newest first. Null when nothing counts. Call under <c>gate</c>.
    /// </summary>
    PreviousDownload? FindPrevious(string? key)
    {
        if (key is null) return null;
        return FirstAvailable(store.WithDuplicateKey(key));
    }

    PreviousDownload? FindSimilar(Download video)
    {
        var matches = store.VideoCandidates(video)
            .Where(row => row.Id != video.Id && !row.DuplicateWarning)
            .Select(row => (Row: row, Score: VideoMatch.Score(video, row)))
            .Where(match => match.Score >= VideoMatch.Threshold)
            .OrderByDescending(match => match.Score).ThenByDescending(match => match.Row.Id)
            .Select(match => match.Row);
        return FirstAvailable(matches) is { } hit ? hit with { Possible = true } : null;
    }

    PreviousDownload? FirstAvailable(IEnumerable<Download> candidates)
    {
        foreach (var row in candidates)
        {
            var d = Live(row);
            var fileThere = d.Kind == DownloadKind.Video && d.State == DownloadState.Done ? d.CanPlay : FileThere(d.FilePath);
            if (d.State == DownloadState.Done && !fileThere && !DriveOutOfReach(d.FilePath)) continue; // deleted outside the App
            return new PreviousDownload(d.Title, d.CreatedAt, FileNameOf(d.FilePath), fileThere, true, d);
        }
        return null;
    }

    /// <summary>
    /// The file's drive or share isn't there (unplugged, offline). Its file missing then is not a delete (you still
    /// have it, it's just out of reach), so the check keeps warning. Otherwise a missing file was deleted.
    /// </summary>
    static bool DriveOutOfReach(string? path)
    {
        var root = path is null ? null : Path.GetPathRoot(path);
        return !string.IsNullOrEmpty(root) && !Directory.Exists(root);
    }

    /// <summary>
    /// The check for a File Download: its link, then its URL (rows from before the check are found by URL; for a link
    /// that doesn't redirect both are the same).
    /// </summary>
    PreviousDownload? FindPreviousFile(string? linkUrl, string url) =>
        FindPrevious(DuplicateKey.For(linkUrl)) ?? FindPrevious(DuplicateKey.For(url));

    /// <summary>
    /// Same check, before the File Engine's probe: a repeat click answers at once and never reaches the server
    /// again (a one-time link would fail the probe and stay in Chrome). <see cref="CreateFile"/> checks again
    /// under the lock, for two clicks at once.
    /// </summary>
    public PreviousDownload? AlreadyDownloadedFile(string? linkUrl, string url)
    {
        lock (gate) return FindPreviousFile(linkUrl, url);
    }

    static string? FileNameOf(string? path) => path is null ? null : Path.GetFileName(path);
    static bool FileThere(string? path) => path is not null && File.Exists(path);

    /// <summary>
    /// Fills free slots with Waiting Downloads, oldest first. Call after anything that adds a Waiting
    /// Download or frees a slot.
    /// </summary>
    internal void StartWaiting()
    {
        lock (gate)
        {
            if (stopping.IsCancellationRequested) return;
            var waiting = store.Waiting().Where(d => Eligible(d)).ToList();
            var ready = 0;
            DateTimeOffset? passAfter = null;
            foreach (var next in waiting)
            {
                // Keep normal paste order across hosts. Once an earlier lookup has taken a full
                // pacing interval, a ready link from another site can use the free slot.
                if (next.NeedsCheck)
                {
                    if (checks.TryGetValue(next.Id, out var check) && check.PassAfter > clock.GetUtcNow() &&
                        (passAfter is null || check.PassAfter > passAfter)) passAfter = check.PassAfter;
                    continue;
                }
                if (!Eligible(next) || downloading.Count >= settings.MaxDownloads)
                {
                    ready++;
                    continue;
                }
                if (next.BatchMode != null && passAfter is { } until)
                {
                    WakeAt(until);
                    ready++;
                    continue;
                }
                if (!ConfirmReady(next)) continue;
                next.Start();
                store.Update(next);
                Start(next);
            }
            PrepareAhead(waiting, ready);
        }
    }

    void Start(Download d)
    {
        PaceReconnect();
        var fetch = new Fetch(d, stopping.Token, settings, clock);
        retained.TryRemove(d.Id, out _); // its new run publishes new Tracks
        lock (fetch.Gate) // FetchAsync waits for Task to be set before it can finish
        {
            downloading[d.Id] = fetch;
            fetch.Task = Task.Run(() => FetchAsync(fetch, fetch.Cancel.Token));
        }
    }

    async Task FetchAsync(Fetch fetch, CancellationToken ct)
    {
        using var attempt = NetworkAttempt(ct);
        var d = fetch.Live;
        var lastSave = Stopwatch.StartNew();
        var progress = new SyncProgress(p =>
        {
            lock (fetch.Gate)
            {
                d.ProgressPercent = p.Percent;
                d.DownloadedBytes = p.DownloadedBytes;
                d.TotalBytes = p.TotalBytes;
                d.SpeedBytesPerSecond = p.SpeedBytesPerSecond;
                fetch.LastProgress = clock.GetTimestamp();
                d.Connections = p.Connections;
                if (p.Connections is { } n && d.Kind == DownloadKind.File) d.FormatLabel = ConnectionsLabel(n);
                if (lastSave.Elapsed < SaveInterval || ct.IsCancellationRequested) return;
                lastSave.Restart();
                store.Update(d);
            }
        });

        try
        {
            using var scope = policy?.Origin(WorkUrl(d));
            DownloadOutcome outcome;
            if (d.Kind == DownloadKind.File)
            {
                FileRequest request;
                lock (fetch.Gate) request = new FileRequest(d.MediaUrl ?? "", d.Referrer, d.Cookies, d.UserAgent);
                outcome = await fileEngine.DownloadAsync(request, d.OutputStem, progress, fetch.Control, attempt.Token);
            }
            else
            {
                DownloadRequest request;
                lock (fetch.Gate)
                    request = new DownloadRequest(d.SourceUrl, d.FormatId, d.OutputStem,
                        RequestHeaders.From(d.Referrer, d.Origin, d.UserAgent, d.Cookies));
                outcome = await engine.DownloadAsync(request, progress, fetch.Control, attempt.Token);
            }
            var size = new FileInfo(outcome.FilePath).Length;
            Finish(fetch, () =>
            {
                d.Finish(outcome.FilePath, size);
                ClearRecovery(d.Id);
                d.Cookies = null; // only needed to fetch it
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            bool byUser;
            lock (fetch.Gate) byUser = fetch.PausedByUser;
            if (byUser)
                Finish(fetch, () => { ClearRecovery(d.Id); d.Pause(); });
            else // App stopping: leave the stored state as is (startup turns it into Paused).
                lock (fetch.Gate) Drop(fetch);
        }
        catch (Exception e)
        {
            Finish(fetch, () =>
            {
                if (fetch.PausedByUser) { ClearRecovery(d.Id); d.Pause(); return; }
                RecordProgress(d.Id, fetch.Control);
                if (attempt.IsCancellationRequested && RetryPolicy.IsTransient(e)) { WaitForNetwork(d); return; }
                if (TryRecover(d, e)) return;
                if (e is not EngineException) log.LogError("Download {Id} failed ({Type})", d.Id, e.GetType().Name);
                d.Fail(e.Message);
                // A video's player cookies aren't kept for a Retry: the hosting site's link has usually expired, and a
                // new click in the Extension sends fresh ones. (File Downloads keep theirs: Chrome handed them over.)
                if (d.Kind == DownloadKind.Video) d.Cookies = null;
            });
        }
    }

    /// <summary>Applies the final state, saves it, drops the live copy, then gives the slot to the next Waiting.</summary>
    void Finish(Fetch fetch, Action apply)
    {
        lock (gate) // the row leaves Downloading: no resume/retry may see it half-way
        {
            lock (fetch.Gate)
            {
                KeepBuffered(fetch);
                fetch.Live.Connections = null;
                apply();
                Retain(fetch);
                store.Update(fetch.Live);
                Drop(fetch);
            }
            StartWaiting();
        }
    }

    /// <summary>Frees the fetch's slot. Call under fetch.Gate: once out of <c>downloading</c>, its Cancel is disposed.</summary>
    void Drop(Fetch fetch)
    {
        downloading.TryRemove(KeyValuePair.Create(fetch.Live.Id, fetch)); // only this fetch, never a newer one
        fetch.Cancel.Dispose();
    }

    static string? TrimToNull(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>App startup: Downloading and Waiting Downloads become Paused (nothing starts without the user).</summary>
    public Task StartAsync(CancellationToken ct)
    {
        lock (gate)
        {
            foreach (var d in store.All().Where(d => d.State is DownloadState.Downloading or DownloadState.Waiting))
            {
                d.Pause();
                store.Update(d);
            }
            // Finished streams' work files left by an App stop (no player can be reading them now).
            foreach (var d in store.All().Where(d => d is { State: DownloadState.Done, Kind: DownloadKind.Video, OutputStem.Length: > 0 }))
                DeletePartsDir(StreamEngine.PartsDir(d.OutputStem));
        }
        sweeper = new Timer(_ => Sweep(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        StartRecovery();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken ct)
    {
        Task[] pending;
        lock (gate)
        {
            stopping.Cancel();
            StopRecovery();
            pending = StopPreparations();
        }
        sweeper?.Dispose();
        try { await Task.WhenAll(downloading.Values.Select(r => r.Task).Concat(pending)).WaitAsync(ct); }
        catch (OperationCanceledException) { /* host gave up waiting */ }
    }

    /// <summary>IProgress that reports synchronously, in order (Progress&lt;T&gt; posts to the thread pool).</summary>
    sealed class SyncProgress(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }
}
