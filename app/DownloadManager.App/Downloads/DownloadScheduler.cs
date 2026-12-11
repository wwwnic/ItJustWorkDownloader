using System.Collections.Concurrent;
using System.Diagnostics;
using DownloadManager.App.Engine;
using DownloadManager.App.Settings;

namespace DownloadManager.App.Downloads;

/// <summary>Create Download input (HTTP API). <paramref name="Force"/> skips the duplicate check (ticket 08).</summary>
public sealed record NewDownload(string? PageUrl, string? MediaUrl, string FormatId, string? FormatLabel, string? Title, bool Force = false);

/// <summary>Create answer: the new Download, or (not forced) the Download List entry for the same video.</summary>
public sealed record CreateResult(Download? Download, Download? Duplicate);

/// <summary>A user action the Download's current state doesn't allow (HTTP 409).</summary>
public sealed class InvalidTransitionException(string message) : Exception(message);

/// <summary>Delete answer. FileDeleted: file + partials all removed (false when not asked, or some stayed locked).</summary>
public sealed record DeleteResult(long Id, bool FileDeleted);

/// <summary>
/// Owns the Download state machine. At most <see cref="MaxDownloading"/> Downloads run at once; the rest
/// are Waiting and start in queue order when a slot frees (order added; resume/retry go to the back).
/// Live progress of running Downloads is kept in memory
/// (<see cref="List"/> overlays it) and written to the store at most every <see cref="SaveInterval"/>,
/// plus on every state change. Pause cancels one Engine run (partial files kept, it ends Paused).
/// Stopping the App cancels running Engine runs without touching their stored state; the next
/// startup turns Downloading/Waiting into Paused.
/// </summary>
public sealed class DownloadScheduler(DownloadStore store, IEngine engine, AppSettings settings, ILogger<DownloadScheduler> log)
    : IHostedService
{
    /// <summary>Most Downloads Downloading at once; the rest are Waiting.</summary>
    public const int MaxDownloading = 3;

    static readonly TimeSpan SaveInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Guards slots (who is running, Waiting → Downloading), file name reservation and every state change.
    /// Lock order: <c>gate</c> before any <c>run.Gate</c>.
    /// </summary>
    readonly Lock gate = new();
    readonly CancellationTokenSource stopping = new();
    readonly ConcurrentDictionary<long, Run> running = new();

    /// <summary>
    /// A Download being fetched: its live copy (guarded by Gate), the Engine task, and its own cancel
    /// (linked to App stopping; cancel just this run, e.g. pause).
    /// </summary>
    sealed class Run(Download live, CancellationToken stopping)
    {
        public Download Live { get; } = live;
        public Lock Gate { get; } = new();
        public CancellationTokenSource Cancel { get; } = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        public Task Task { get; set; } = Task.CompletedTask;
        /// <summary>Set (under Gate) when the user stopped this run: it ends Paused. Unset → App stopping.</summary>
        public bool StoppedByUser { get; set; }
        public Download Snapshot() { lock (Gate) return Live.Clone(); }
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
            if (d.State == DownloadState.Waiting
                || (d.State == DownloadState.Downloading && !running.ContainsKey(id))) // App stopping
            {
                d.State = DownloadState.Paused;
                d.SpeedBytesPerSecond = null;
                store.Update(d);
                return d;
            }
            if (d.State != DownloadState.Downloading)
                throw new InvalidTransitionException($"Only a Downloading or Waiting Download can be paused (this one is {d.State}).");
        }
        await StopRunAsync(id);
        var after = Get(id);
        if (after?.State is DownloadState.Done or DownloadState.Failed) // the run ended on its own first
            throw new InvalidTransitionException($"The Download ended before it could be paused (it is {after.State}).");
        return after;
    }

    /// <summary>Resume: Paused → Waiting (back of the queue; yt-dlp continues from the partial files). Null when unknown.</summary>
    /// <exception cref="InvalidTransitionException">Not Paused.</exception>
    public Task<Download?> ResumeAsync(long id) =>
        Task.FromResult(Requeue(id, DownloadState.Paused, "Only a Paused Download can be resumed"));

    /// <summary>Retry: Failed → Waiting (back of the queue; error message cleared). Null when unknown.</summary>
    /// <exception cref="InvalidTransitionException">Not Failed.</exception>
    public Task<Download?> RetryAsync(long id) =>
        Task.FromResult(Requeue(id, DownloadState.Failed, "Only a Failed Download can be retried"));

    Download? Requeue(long id, DownloadState from, string invalid)
    {
        lock (gate)
        {
            var d = store.Get(id);
            if (d is null) return null;
            if (d.State != from) throw new InvalidTransitionException($"{invalid} (this one is {d.State}).");
            d.State = DownloadState.Waiting;
            d.QueueOrder = store.NextQueueOrder();
            d.ErrorMessage = null;
            d.SpeedBytesPerSecond = null;
            store.Update(d);
            StartWaiting();
            return Get(id);
        }
    }

    /// <summary>
    /// Stops a Downloading Download's Engine run (yt-dlp killed, partial files kept) and waits until it has
    /// ended: the Download is then Paused, its slot is free and the next Waiting has started. Returns false
    /// if it was not running (nothing done). Delete (07) calls this before removing a Downloading Download.
    /// </summary>
    public async Task<bool> StopRunAsync(long id)
    {
        if (!running.TryGetValue(id, out var run)) return false;
        lock (run.Gate)
        {
            if (!running.TryGetValue(id, out var current) || current != run) return false; // just ended; Cancel disposed
            run.StoppedByUser = true;
            run.Cancel.Cancel();
        }
        await run.Task;
        return true;
    }

    /// <summary>
    /// Delete: removes the Download from the list, stopping its Engine run first if Downloading (the next
    /// Waiting starts). With <paramref name="deleteFile"/>, also removes its file and partials (retried a
    /// few times while e.g. ffmpeg still holds them). Null when unknown.
    /// </summary>
    public async Task<DeleteResult?> DeleteAsync(long id, bool deleteFile)
    {
        IReadOnlyList<string> files;
        while (true)
        {
            await StopRunAsync(id); // no-op unless Downloading
            lock (gate)
            {
                var d = store.Get(id);
                if (d is null) return null;
                if (running.ContainsKey(id)) continue; // resumed and restarted in between: stop again
                store.Delete(id);
                // Listed now, while the row's stem is still known; a new Download can't take this stem
                // while these files exist (FileNames.FreeStem checks the disk).
                files = deleteFile
                    ? FileNames.FilesOf(d.OutputStem, d.FormatId, d.FilePath, store.All().Select(o => o.OutputStem))
                    : [];
                break;
            }
        }
        return new DeleteResult(id, deleteFile && await DeleteFilesAsync(files));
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

    const int DeleteRetries = 4; // waits 0.1 + 0.2 + 0.3 + 0.4 s

    /// <summary>One Download with live progress, or null.</summary>
    public Download? Get(long id) =>
        running.TryGetValue(id, out var r) ? r.Snapshot() : store.Get(id);

    /// <summary>The whole Download List, newest first, with live progress.</summary>
    public IReadOnlyList<Download> List() =>
        store.All().Select(d => running.TryGetValue(d.Id, out var r) ? r.Snapshot() : d).ToList();

    /// <summary>
    /// Adds a Waiting Download, then starts it at once if a slot is free (and nobody waits before it).
    /// Unless forced, does nothing when the same video is already in the Download List and returns that one.
    /// </summary>
    public CreateResult Create(NewDownload input)
    {
        lock (gate) // duplicate check + reserve the file name + insert + take a slot atomically
        {
            if (!input.Force && FindDuplicate(input.PageUrl, input.MediaUrl) is { } existing)
                return new CreateResult(null, existing);

            var d = new Download
            {
                PageUrl = Blank(input.PageUrl),
                MediaUrl = Blank(input.MediaUrl),
                Title = Blank(input.Title) ?? Blank(input.PageUrl) ?? input.MediaUrl ?? "",
                FormatId = input.FormatId,
                FormatLabel = Blank(input.FormatLabel) ?? input.FormatId,
                State = DownloadState.Waiting,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            d.OutputStem = FileNames.FreeStem(settings.DownloadFolder, Blank(input.Title), store.IsStemTaken);
            d.QueueOrder = store.NextQueueOrder();
            store.Insert(d);
            StartWaiting();
            return new CreateResult(running.TryGetValue(d.Id, out var r) ? r.Snapshot() : store.Get(d.Id) ?? d, null);
        }
    }

    /// <summary>
    /// Same video = same page URL; with no page URL, same media URL. Any state counts.
    /// Newest match wins (List is newest first, with live progress).
    /// </summary>
    Download? FindDuplicate(string? pageUrl, string? mediaUrl)
    {
        var page = NormaliseUrl(pageUrl);
        var media = NormaliseUrl(mediaUrl);
        return page is not null
            ? List().FirstOrDefault(d => NormaliseUrl(d.PageUrl) == page)
            : List().FirstOrDefault(d => NormaliseUrl(d.MediaUrl) == media);
    }

    /// <summary>Duplicate key: trimmed, fragment (#...) dropped. Otherwise exact (case-sensitive).</summary>
    static string? NormaliseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var s = url.Trim();
        var hash = s.IndexOf('#');
        return hash < 0 ? s : s[..hash];
    }

    /// <summary>
    /// Fills free slots with Waiting Downloads, oldest first. Call after anything that adds a Waiting
    /// Download or frees a slot.
    /// </summary>
    void StartWaiting()
    {
        lock (gate)
        {
            while (!stopping.IsCancellationRequested && running.Count < MaxDownloading
                   && store.OldestWaiting() is { } next)
            {
                next.State = DownloadState.Downloading;
                store.Update(next);
                Start(next);
            }
        }
    }

    void Start(Download d)
    {
        var run = new Run(d, stopping.Token);
        lock (run.Gate) // RunAsync waits for Task to be set before it can finish
        {
            running[d.Id] = run;
            run.Task = Task.Run(() => RunAsync(run, run.Cancel.Token));
        }
    }

    async Task RunAsync(Run run, CancellationToken ct)
    {
        var d = run.Live;
        var lastSave = Stopwatch.StartNew();
        var progress = new SyncProgress(p =>
        {
            lock (run.Gate)
            {
                d.ProgressPercent = p.Percent;
                d.DownloadedBytes = p.DownloadedBytes;
                d.TotalBytes = p.TotalBytes;
                d.SpeedBytesPerSecond = p.SpeedBytesPerSecond;
                if (lastSave.Elapsed < SaveInterval || ct.IsCancellationRequested) return;
                lastSave.Restart();
                store.Update(d);
            }
        });

        try
        {
            var outcome = await engine.DownloadAsync(
                new DownloadRequest(d.SourceUrl, d.FormatId, d.OutputStem), progress, ct);
            var size = new FileInfo(outcome.FilePath).Length;
            Finish(run, () =>
            {
                d.State = DownloadState.Done;
                d.FilePath = outcome.FilePath;
                d.DownloadedBytes = size;
                d.TotalBytes = size;
                d.ProgressPercent = 100;
                d.SpeedBytesPerSecond = null;
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            bool byUser;
            lock (run.Gate) byUser = run.StoppedByUser;
            if (byUser)
                Finish(run, () =>
                {
                    d.State = DownloadState.Paused;
                    d.SpeedBytesPerSecond = null;
                });
            else // App stopping: leave the stored state as is (startup turns it into Paused).
                lock (run.Gate) Drop(run);
        }
        catch (Exception e)
        {
            if (e is not EngineException) log.LogError(e, "Download {Id} crashed", d.Id);
            Finish(run, () =>
            {
                d.State = DownloadState.Failed;
                d.ErrorMessage = e.Message;
                d.SpeedBytesPerSecond = null;
            });
        }
    }

    /// <summary>Applies the final state, saves it, drops the live copy, then gives the slot to the next Waiting.</summary>
    void Finish(Run run, Action apply)
    {
        lock (gate) // the row leaves Downloading: no resume/retry may see it half-way
        {
            lock (run.Gate)
            {
                apply();
                store.Update(run.Live);
                Drop(run);
            }
            StartWaiting();
        }
    }

    /// <summary>Frees the run's slot. Call under run.Gate: once out of <c>running</c>, its Cancel is disposed.</summary>
    void Drop(Run run)
    {
        running.TryRemove(KeyValuePair.Create(run.Live.Id, run)); // only this run, never a newer one
        run.Cancel.Dispose();
    }

    static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>App startup: Downloading and Waiting Downloads become Paused (nothing starts without the user).</summary>
    public Task StartAsync(CancellationToken ct)
    {
        lock (gate)
        {
            foreach (var d in store.All().Where(d => d.State is DownloadState.Downloading or DownloadState.Waiting))
            {
                d.State = DownloadState.Paused;
                d.SpeedBytesPerSecond = null;
                store.Update(d);
            }
        }
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken ct)
    {
        lock (gate) stopping.Cancel(); // no run can start after this
        try { await Task.WhenAll(running.Values.Select(r => r.Task)).WaitAsync(ct); }
        catch (OperationCanceledException) { /* host gave up waiting */ }
    }

    /// <summary>IProgress that reports synchronously, in order (Progress&lt;T&gt; posts to the thread pool).</summary>
    sealed class SyncProgress(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }
}
