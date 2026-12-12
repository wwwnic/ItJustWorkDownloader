using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DownloadManager.App.Engine;

/// <summary>
/// Fetches a Stream Download itself (instead of yt-dlp), so it fills in order from the Play Position like a player's
/// buffer, with every connection asked for, and a player can read it while it downloads: plain files (Segments, as
/// File Downloads), VOD HLS and DASH (Fragments, each saved as its own file). Picture and sound Tracks are fetched side
/// by side, then joined with ffmpeg. Work files live in "stem.parts/" so a pause or restart continues where it was; the
/// App deletes that folder once no player reads it any more (<see cref="Downloads.DownloadScheduler.PlaybackKeep"/>).
/// </summary>
public sealed class StreamEngine(FileEngine files, Func<string> ffmpeg, Func<string, CancellationToken, Task<string>> remux)
{
    const long MaxPlaylistBytes = 32L << 20, MaxInitBytes = 16L << 20, MaxFragmentBytes = 512L << 20;

    /// <summary>Folder of a Stream Download's work files (Tracks, Fragments).</summary>
    public static string PartsDir(string stem) => stem + ".parts";

    /// <summary>
    /// Gets ready to fetch <paramref name="plan"/>: reads the playlists and keys, fetches the init segments and the first
    /// missing Fragment, and checks plain files answer. Null when any of it fails (the caller lets yt-dlp download it):
    /// a site that only yt-dlp can talk to still downloads.
    /// </summary>
    public async Task<StreamJob?> PrepareAsync(StreamPlan plan, DownloadRequest request, IProgress<DownloadProgress> progress,
        TransferControl control, CancellationToken ct)
    {
        var stem = request.OutputPathWithoutExtension;
        var dir = PartsDir(stem);
        var created = !Directory.Exists(dir);
        try
        {
            Directory.CreateDirectory(dir);
            var job = new StreamJob(this, plan, request, stem, new Meter(progress), control);
            for (int i = 0; i < plan.Tracks.Count; i++)
                job.Tracks.Add(plan.Tracks[i].Protocol == "http"
                    ? await PreparePlainAsync(job, i, ct)
                    : await PrepareFragmentsAsync(job, i, ct));
            try
            {
                // The first missing Fragment of each Track proves the App can fetch them (else yt-dlp, which may know
                // the site's tricks).
                await Task.WhenAll(job.Tracks.Where(t => t.Queue is not null).Select(async t =>
                {
                    var first = Enumerable.Range(0, t.Pieces!.Count).FirstOrDefault(idx => !t.Queue!.IsDone(idx), -1);
                    if (first < 0) return;
                    await FetchFragmentAsync(job, t, first, ct);
                    t.Queue!.Complete(first);
                }));
            }
            catch
            {
                control.SetTracks([]);
                throw;
            }
            // A player can start only now: had the check above failed, yt-dlp would take over and the player's
            // Fragments would be gone.
            job.Publish();
            return job;
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is EngineException or StreamUnsupportedException
                                      or HttpRequestException or IOException or JsonException or CryptographicException
                                      or UriFormatException or UnauthorizedAccessException or FormatException or OverflowException
                                      or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            if (created) TryDeleteDir(dir);
            return null;
        }
    }

    async Task<TrackJob> PreparePlainAsync(StreamJob job, int i, CancellationToken ct)
    {
        var track = job.Plan.Tracks[i];
        var request = job.RequestFor(track, track.Url);
        await files.ProbeAsync(request, ct); // the server answers: else yt-dlp
        return new TrackJob(i, track) { Target = Path.Combine(PartsDir(job.Stem), $"t{i}{track.Ext}") };
    }

    async Task<TrackJob> PrepareFragmentsAsync(StreamJob job, int i, CancellationToken ct)
    {
        var track = job.Plan.Tracks[i];
        IReadOnlyList<StreamPiece> pieces;
        StreamPiece? init;
        if (track.Protocol == "hls")
        {
            var (bytes, landed) = await files.GetWithUrlAsync(job.RequestFor(track, track.Url), null, MaxPlaylistBytes, null, ct);
            var media = HlsPlaylist.Parse(Encoding.UTF8.GetString(bytes), landed);
            (pieces, init) = (media.Pieces, media.Init);
        }
        else (pieces, init) = (track.Pieces!, track.Init);

        var t = new TrackJob(i, track)
        {
            Pieces = pieces,
            Init = init,
            Dir = Path.Combine(PartsDir(job.Stem), $"t{i}"),
            FragmentExt = init is not null ? ".m4s" : ".ts",
        };
        PrepareFolder(t);

        foreach (var keyUrl in pieces.Select(p => p.Key?.KeyUrl).Append(init?.Key?.KeyUrl).OfType<string>().Distinct())
        {
            var key = await files.GetBytesAsync(job.RequestFor(track, keyUrl), null, 64, null, ct);
            if (key.Length != 16) throw new StreamUnsupportedException("an encryption key that isn't AES-128");
            t.Keys[keyUrl] = key;
        }
        if (init is not null && !File.Exists(t.InitPath))
        {
            var bytes = await files.GetBytesAsync(job.RequestFor(track, init.Url), init.Range is { } r ? (r.From, r.To) : null,
                MaxInitBytes, null, ct);
            if (init.Key is { } k) bytes = Decrypt(bytes, t.Keys[k.KeyUrl], HlsPlaylist.IvOf(init));
            WriteAtomically(t.InitPath!, bytes);
        }

        t.Queue = new FetchQueue(pieces.Count, idx => File.Exists(t.FragmentPath(idx)));
        foreach (var f in Directory.EnumerateFiles(t.Dir, "*" + t.FragmentExt))
        {
            t.DoneBytes += new FileInfo(f).Length;
            t.DoneCount++;
        }
        t.MeterKey = job.Meter.AddTrack(t.Estimate(), t.DoneBytes);
        t.Playback = new FragmentTrack(track.Content, t.Queue, pieces.Select(p => p.Duration).ToList(),
            pieces.Select(p => p.Discontinuity).ToList(), t.InitPath, t.FragmentPath, init is not null);
        return t;
    }

    /// <summary>Fragment folder of an earlier run is kept when it is for the same stream; else started afresh.</summary>
    static void PrepareFolder(TrackJob t)
    {
        var meta = Path.Combine(t.Dir!, "track.json");
        var wanted = new TrackMeta(t.Track.FormatId, t.Pieces!.Count, t.Init is not null);
        try
        {
            if (File.Exists(meta) && JsonSerializer.Deserialize<TrackMeta>(File.ReadAllText(meta)) == wanted) return;
        }
        catch (JsonException) { }
        if (Directory.Exists(t.Dir)) Directory.Delete(t.Dir!, recursive: true);
        Directory.CreateDirectory(t.Dir!);
        File.WriteAllText(meta, JsonSerializer.Serialize(wanted));
    }

    sealed record TrackMeta(string FormatId, int Count, bool Init);

    internal async Task FetchFragmentAsync(StreamJob job, TrackJob t, int index, CancellationToken ct)
    {
        var p = t.Pieces![index];
        var bytes = await files.GetBytesAsync(job.RequestFor(t.Track, p.Url), p.Range is { } r ? (r.From, r.To) : null,
            MaxFragmentBytes, n => job.Meter.Add(t.MeterKey, n), ct);
        if (p.Key is { } k) bytes = Decrypt(bytes, t.Keys[k.KeyUrl], HlsPlaylist.IvOf(p));
        try { WriteAtomically(t.FragmentPath(index), bytes); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new EngineException($"Could not write the file: {e.Message}", e);
        }
        lock (t)
        {
            t.DoneBytes += bytes.Length;
            t.DoneCount++;
        }
        job.Meter.SetTotal(t.MeterKey, t.Estimate());
    }

    static byte[] Decrypt(byte[] data, byte[] key, byte[] iv)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.DecryptCbc(data, iv, PaddingMode.PKCS7);
    }

    static void WriteAtomically(string path, byte[] bytes)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
    }

    internal static void TryDeleteDir(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* removed with the Download */ }
    }

    /// <summary>Fetches every Track side by side, then joins them into the finished file.</summary>
    internal async Task<DownloadOutcome> RunAsync(StreamJob job, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var running = job.Tracks.Select(async t =>
        {
            try
            {
                if (t.Target is not null)
                    await files.FetchToPartAsync(job.RequestFor(t.Track, t.Track.Url), t.Target, t.Track.Content, job.Meter,
                        new TransferControl(_ => job.ConnectionsOf(t)), ft => job.Publish(t, ft), stop.Token);
                else
                    await FileEngine.RunWorkersAsync(t.Queue!, () => job.ConnectionsOf(t), n => job.Meter.SetConnections(t.MeterKey, n),
                        (index, token) => FetchFragmentAsync(job, t, index, token), () => { }, stop.Token);
                t.Finished = true;
            }
            catch
            {
                stop.Cancel(); // one Track failing stops the others (their work is kept)
                throw;
            }
        }).ToList();
        try { await Task.WhenAll(running); }
        catch
        {
            ct.ThrowIfCancellationRequested();
            var failure = running.Select(r => r.Exception?.InnerException).FirstOrDefault(e => e is not null and not OperationCanceledException);
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            throw;
        }
        finally { job.Meter.Report(force: true); }

        var final = await AssembleAsync(job, ct);
        // The Fragments and Tracks stay while a player may still be reading them (the App deletes "stem.parts" later).
        foreach (var joined in Directory.EnumerateFiles(PartsDir(job.Stem), "t*.joined.*"))
            try { File.Delete(joined); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return new DownloadOutcome(final);
    }

    /// <summary>The Tracks on disk → one finished file beside the stem ("stem.mp4", else "stem.mkv").</summary>
    async Task<string> AssembleAsync(StreamJob job, CancellationToken ct)
    {
        var inputs = new List<(string Path, TrackContent Content)>();
        foreach (var t in job.Tracks)
        {
            if (t.Target is not null) { inputs.Add((FileEngine.PartPath(t.Target), t.Track.Content)); continue; }
            var joined = Path.Combine(PartsDir(job.Stem), $"t{t.Index}.joined{(t.Init is not null ? ".mp4" : ".ts")}");
            await JoinFragmentsAsync(t, joined, ct);
            inputs.Add((joined, t.Track.Content));
        }

        if (inputs.Count == 1 && job.Tracks[0].Target is not null)
        {
            // One plain file with picture and sound: it is the video (MPEG-TS / FLV remuxed so players seek in it).
            var target = job.Stem + job.Tracks[0].Track.Ext;
            Move(inputs[0].Path, target);
            return await remux(target, ct);
        }

        foreach (var (ext, muxer, extra) in new[] { (".mp4", "mp4", new[] { "-movflags", "+faststart" }), (".mkv", "matroska", []) })
        {
            var target = job.Stem + ext;
            var part = target + ".part";
            try
            {
                var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-y" };
                foreach (var input in inputs) args.AddRange(["-i", input.Path]);
                // Picture and sound only: HLS often carries ID3 / timed-metadata data streams that mp4 and mkv refuse.
                for (int i = 0; i < inputs.Count; i++)
                    args.AddRange(inputs[i].Content switch
                    {
                        TrackContent.Video => ["-map", $"{i}:v"],
                        TrackContent.Audio => ["-map", $"{i}:a"],
                        _ => ["-map", $"{i}:v?", "-map", $"{i}:a?"],
                    });
                args.AddRange(["-dn", "-ignore_unknown", "-c", "copy", .. extra, "-f", muxer, part]);
                var r = await ProcessRunner.RunAsync(ffmpeg(), args, null, ct);
                if (r.ExitCode == 0 && File.Exists(part) && new FileInfo(part).Length > 0)
                {
                    Move(part, target);
                    return target;
                }
            }
            catch (EngineException) { /* ffmpeg can't run */ }
            finally
            {
                try { File.Delete(part); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        if (inputs.Count == 1)
        {
            // ffmpeg failed: the joined stream itself is still a video.
            var target = job.Stem + Path.GetExtension(inputs[0].Path);
            Move(inputs[0].Path, target);
            return target;
        }
        throw new EngineException("Could not join the picture and the sound (ffmpeg failed)");
    }

    static async Task JoinFragmentsAsync(TrackJob t, string joined, CancellationToken ct)
    {
        try
        {
            await using var output = new FileStream(joined, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20, useAsync: true);
            if (t.InitPath is not null)
                await using (var init = File.OpenRead(t.InitPath)) await init.CopyToAsync(output, ct);
            for (int i = 0; i < t.Pieces!.Count; i++)
            {
                await using var piece = File.OpenRead(t.FragmentPath(i));
                await piece.CopyToAsync(output, ct);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new EngineException($"Could not write the file: {e.Message}", e);
        }
    }

    static void Move(string from, string to)
    {
        try { File.Move(from, to); }
        catch (IOException e) when (File.Exists(to))
        {
            throw new EngineException($"A file named {Path.GetFileName(to)} is already in the download folder", e);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new EngineException($"Could not write the file: {e.Message}", e);
        }
    }
}

/// <summary>One Stream Download ready to run: its Tracks, progress and connections.</summary>
public sealed class StreamJob
{
    readonly StreamEngine engine;
    readonly TransferControl control;

    internal StreamJob(StreamEngine engine, StreamPlan plan, DownloadRequest request, string stem, Meter meter, TransferControl control)
    {
        this.engine = engine;
        this.control = control;
        Plan = plan;
        Request = request;
        Stem = stem;
        Meter = meter;
    }

    internal StreamPlan Plan { get; }
    internal DownloadRequest Request { get; }
    internal string Stem { get; }
    internal Meter Meter { get; }
    internal List<TrackJob> Tracks { get; } = [];

    public Task<DownloadOutcome> RunAsync(CancellationToken ct) => engine.RunAsync(this, ct);

    /// <summary>
    /// Connections for one Track: all of them for a single Track; with picture and sound, a quarter (at least one) for
    /// the sound until it is complete, the rest for the picture.
    /// </summary>
    internal int ConnectionsOf(TrackJob t)
    {
        var n = Math.Max(1, control.ConnectionsFor(true));
        if (Tracks.Count < 2) return n;
        var audio = Tracks.FirstOrDefault(x => x.Track.Content == TrackContent.Audio);
        if (audio is null || audio.Finished) return n;
        var share = Math.Max(1, n / 4);
        return t == audio ? share : Math.Max(1, n - share);
    }

    /// <summary>A plain Track's playable view, known once its size is: publishes them all when every one is known.</summary>
    internal void Publish(TrackJob t, PlaybackTrack playback)
    {
        t.Playback = playback;
        Publish();
    }

    internal void Publish()
    {
        if (Tracks.Count == Plan.Tracks.Count && Tracks.All(t => t.Playback is not null))
            control.SetTracks(Tracks.Select(t => t.Playback!).ToList());
    }

    /// <summary>
    /// A request for <paramref name="url"/> with the stream's own headers (yt-dlp's), the page's where yt-dlp gave none,
    /// and the page's cookies only for the host they were given for.
    /// </summary>
    internal FileRequest RequestFor(StreamTrack track, string url)
    {
        var page = Request.Headers;
        string? Header(string name) => track.Headers.TryGetValue(name, out var v) ? v : null;
        var others = track.Headers
            .Where(h => !h.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase) && !h.Key.Equals("Referer", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (page?.Origin is { } origin && Header("Origin") is null) others.Add(new("Origin", origin));
        var cookies = page?.Cookies is { } c && Uri.TryCreate(Request.Url, UriKind.Absolute, out var media)
            && Uri.TryCreate(url, UriKind.Absolute, out var target)
            && string.Equals(media.Host, target.Host, StringComparison.OrdinalIgnoreCase) ? c : null;
        return new FileRequest(url, Header("Referer") ?? page?.Referrer, cookies, Header("User-Agent") ?? page?.UserAgent, others);
    }
}

/// <summary>One Track of a Stream Download: a plain file (<see cref="Target"/>) or Fragments (<see cref="Dir"/>).</summary>
internal sealed class TrackJob(int index, StreamTrack track)
{
    public int Index { get; } = index;
    public StreamTrack Track { get; } = track;
    public string? Target { get; init; }
    public IReadOnlyList<StreamPiece>? Pieces { get; init; }
    public StreamPiece? Init { get; init; }
    public string? Dir { get; init; }
    public string FragmentExt { get; init; } = ".ts";
    public Dictionary<string, byte[]> Keys { get; } = new(StringComparer.Ordinal);
    public FetchQueue? Queue { get; set; }
    public int MeterKey { get; set; }
    public long DoneBytes { get; set; }
    public int DoneCount { get; set; }
    public PlaybackTrack? Playback { get; set; }
    public volatile bool Finished;

    public string? InitPath => Init is null ? null : Path.Combine(Dir!, "init.mp4");
    public string FragmentPath(int i) => Path.Combine(Dir!, i.ToString("D5") + FragmentExt);

    /// <summary>Size of the whole Track: yt-dlp's figure, else the Fragments so far times their count.</summary>
    public long? Estimate()
    {
        lock (this)
        {
            if (Pieces is null) return null;
            if (DoneCount == Pieces.Count) return DoneBytes;
            if (Track.ApproxSize is { } a) return Math.Max(a, DoneBytes);
            return DoneCount > 0 ? DoneBytes / DoneCount * Pieces.Count : null;
        }
    }
}
