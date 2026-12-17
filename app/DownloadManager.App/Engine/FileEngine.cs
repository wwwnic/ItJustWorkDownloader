using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace DownloadManager.App.Engine;

/// <summary>
/// HTTP-backed File Engine. Follows redirects itself so cookies only go to the host they belong to.
/// Asks for no compression (byte ranges must address the file's own bytes).
/// </summary>
public sealed class FileEngine(SitePolicy? sites = null) : IFileEngine, IDisposable
{
    internal static bool IsAllDebrid(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        var host = uri.IdnHost.TrimEnd('.');
        return host is "debrid.it" or "alldebrid.com"
            || host.EndsWith(".debrid.it", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".alldebrid.com", StringComparison.OrdinalIgnoreCase);
    }

    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(15);
    const int MaxRedirects = 10;
    static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(30);
    static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(1);
    const int BufferSize = 64 * 1024;

    readonly HttpClient http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.None,
        MaxConnectionsPerServer = 64,
        ConnectTimeout = TimeSpan.FromSeconds(15),
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    public void Dispose() => http.Dispose();

    public Task<FileProbe> ProbeAsync(FileRequest request, CancellationToken ct = default) =>
        ProbeAsync(request, ct, ProbeTimeout);

    internal async Task<FileProbe> ProbeAsync(FileRequest request, CancellationToken ct, TimeSpan timeout)
    {
        // Count time on the wire across redirects and the fallback, never time
        // waiting for another worker to finish a site's recovery trial.
        using var budget = new NetworkBudget(ct, timeout);
        try
        {
            using var transfer = await SendAsync(request, (0, 0), budget.Token, budget);
            var response = transfer.Response;
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                // Empty file (no byte 0 to ask for): ask for the whole thing.
                using var fallback = await SendAsync(request, null, budget.Token, budget);
                var whole = fallback.Response;
                EnsureSuccess(whole);
                return ProbeOf(whole, acceptsRanges: false, size: whole.Content.Headers.ContentLength);
            }
            EnsureSuccess(response);
            if (response.StatusCode == HttpStatusCode.PartialContent
                && response.Content.Headers.ContentRange is { HasLength: true, Length: { } total, From: 0 })
                return ProbeOf(response, acceptsRanges: true, size: total);
            return ProbeOf(response, acceptsRanges: false,
                size: response.StatusCode == HttpStatusCode.OK ? response.Content.Headers.ContentLength : null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new EngineException("The server did not answer in time", transient: true);
        }
        catch (HttpRequestException e)
        {
            throw new EngineException(NetworkMessage(e), e);
        }
    }

    static FileProbe ProbeOf(HttpResponseMessage r, bool acceptsRanges, long? size) => new(
        acceptsRanges, size,
        r.Headers.ETag?.ToString(),
        r.Content.Headers.LastModified?.ToString("R"),
        FileNameOf(r.Content.Headers.ContentDisposition),
        r.Content.Headers.ContentType?.MediaType?.ToLowerInvariant())
        { Resource = ResourceId(r.RequestMessage!.RequestUri!) };

    // ETags are scoped to a resource. Don't store redirected URLs with signed queries.
    static string ResourceId(Uri uri) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(uri.AbsoluteUri)));

    static string? FileNameOf(ContentDispositionHeaderValue? cd)
    {
        var name = cd?.FileNameStar ?? cd?.FileName;
        name = name?.Trim().Trim('"').Trim();
        return string.IsNullOrEmpty(name) ? null : Path.GetFileName(name.Replace('\\', '/'));
    }

    public async Task<DownloadOutcome> DownloadAsync(FileRequest request, string targetPath,
        IProgress<DownloadProgress> progress, TransferControl? control = null, CancellationToken ct = default)
    {
        control ??= TransferControl.Fixed(Settings.AppSettings.DefaultFileConnections, Settings.AppSettings.DefaultStreamConnections);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(targetPath))!);
        var meter = new Meter(progress);
        await FetchToPartAsync(request, targetPath, TrackContent.Both, meter, control, t => control.SetTracks([t]), ct);
        meter.Report(force: true);
        CompletePart(targetPath);
        return new DownloadOutcome(targetPath);
    }

    /// <summary>
    /// Fetches <paramref name="request"/> into "<paramref name="targetPath"/>.part" (Segments in order when the server
    /// takes ranges, else one connection). <paramref name="onTrack"/> gets the Track a player can read once the size is
    /// known. Leaves the partial file in place: the caller renames it (<see cref="CompletePart"/>) or assembles it.
    /// </summary>
    internal async Task<FileProbe> FetchToPartAsync(FileRequest request, string targetPath, TrackContent content, Meter meter,
        TransferControl control, Action<FileTrack>? onTrack, CancellationToken ct)
    {
        var part = PartPath(targetPath);
        var ctrl = ControlPath(targetPath);
        var probe = await ProbeAsync(request, ct);
        try
        {
            if (probe is { AcceptsRanges: true, Size: > 0 })
                await RunSegmentedAsync(request, probe, part, ctrl, Path.GetExtension(targetPath), content, meter, control, onTrack, ct);
            else
            {
                File.Delete(ctrl);
                await RunSingleAsync(request, part, Path.GetExtension(targetPath), content, meter, onTrack, ct);
            }
        }
        catch (HttpRequestException e)
        {
            throw new EngineException(NetworkMessage(e), e);
        }
        catch (IOException e) when (!ct.IsCancellationRequested)
        {
            throw DiskError(e);
        }
        return probe;
    }

    /// <summary>Partial file → <paramref name="targetPath"/>, control file removed.</summary>
    internal static void CompletePart(string targetPath)
    {
        try { File.Move(PartPath(targetPath), targetPath); }
        catch (IOException e) when (File.Exists(targetPath))
        {
            throw new EngineException($"A file named {Path.GetFileName(targetPath)} is already in the download folder", e);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw DiskError(e);
        }
        TryDelete(ControlPath(targetPath));
    }

    /// <summary>A local file problem (disk full, file locked, no permission): not a network failure, not retried.</summary>
    static EngineException DiskError(Exception e) => new($"Could not write the file: {e.Message}", e);

    static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a stale control file is checked on the next run */ }
    }

    /// <summary>Partial file of a File Download.</summary>
    public static string PartPath(string targetPath) => targetPath + ".part";

    /// <summary>Every file a File Download may leave beside its target (for delete).</summary>
    public static IReadOnlyList<string> WorkFiles(string targetPath) =>
        [PartPath(targetPath), ControlPath(targetPath), ControlPath(targetPath) + ".tmp"];

    /// <summary>Segment progress of a File Download, beside its partial file.</summary>
    static string ControlPath(string targetPath) => PartPath(targetPath) + ".ctrl";

    /// <summary>One connection, from the start (no range support, unknown size, or a resume we can't trust).</summary>
    async Task RunSingleAsync(FileRequest request, string part, string extension, TrackContent content, Meter meter,
        Action<FileTrack>? onTrack, CancellationToken ct)
    {
        using var transfer = await SendAsync(request, null, ct);
        var response = transfer.Response;
        EnsureSuccess(response);
        var total = response.Content.Headers.ContentLength;
        var key = meter.AddTrack(total, 0);
        meter.SetConnections(key, 1);
        meter.Report(force: true);
        var written = 0L;
        var queue = new FetchQueue(1);
        await using (var body = await response.Content.ReadAsStreamAsync(ct))
        await using (var file = OpenOrDiskError(() => new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.Read | FileShare.Delete, BufferSize, useAsync: true)))
        {
            if (total is > 0 && onTrack is not null) // the file grows from its start: a player can read the start
                onTrack(new FileTrack(content, part, total.Value, extension, queue,
                    offset => Math.Max(0, Interlocked.Read(ref written) - offset), _ => 0, () => [(0, Interlocked.Read(ref written) - 1)]));
            var buffer = new byte[BufferSize];
            int n;
            while ((n = await ReadAsync(body, buffer, transfer.Token, ct)) > 0)
            {
                try
                {
                    await file.WriteAsync(buffer.AsMemory(0, n), ct);
                    await file.FlushAsync(ct); // a player reading the partial file sees it
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw DiskError(e); }
                Interlocked.Add(ref written, n);
                meter.Add(key, n);
                queue.Changed.Signal();
            }
        }
        if (total is { } t && written != t)
            throw new EngineException($"The connection closed early ({written} of {t} bytes)", transient: true);
        meter.SetConnections(key, 0);
        queue.Complete(0);
    }

    static T OpenOrDiskError<T>(Func<T> open)
    {
        try { return open(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw DiskError(e); }
    }

    // ---- Segments ----

    /// <summary>One byte range [Start, End] and how many of its bytes (from Start) are on disk. Mutated under the run's lock.</summary>
    sealed class Segment
    {
        public long Start { get; set; }
        public long End { get; set; }
        public long Done { get; set; }
        public long Length => End - Start + 1;
        public bool Complete => Done >= Length;
    }

    /// <summary>
    /// What a later run needs to continue: which file (size + validators), the Segment size and each Segment's bytes on
    /// disk. Version 2: <see cref="Complete"/> is a bitmap (base64) of complete Segments, <see cref="Partial"/> the bytes
    /// of the others. Version 1 (no Version) listed up to 8 big <see cref="Segments"/>: converted when loaded.
    /// </summary>
    sealed class Control
    {
        public int Version { get; set; }
        public string Url { get; set; } = "";
        public string? Resource { get; set; }
        public long Size { get; set; }
        public string? ETag { get; set; }
        public string? LastModified { get; set; }
        public long SegmentSize { get; set; }
        public string? Complete { get; set; }
        public Dictionary<int, long>? Partial { get; set; }
        public List<Segment>? Segments { get; set; }
    }

    /// <summary>Smallest and largest Segment. About 4096 Segments in a big file.</summary>
    public const long MinSegmentBytes = 1024 * 1024, MaxSegmentBytes = 8 * 1024 * 1024;

    public static long SegmentSizeFor(long size) => Math.Clamp((size + 4095) / 4096, MinSegmentBytes, MaxSegmentBytes);

    static Segment[] Plan(long size, long segmentSize)
    {
        var count = (int)((size + segmentSize - 1) / segmentSize);
        return Enumerable.Range(0, count)
            .Select(i => new Segment { Start = i * segmentSize, End = Math.Min(size, (i + 1) * segmentSize) - 1 })
            .ToArray();
    }

    /// <summary>The saved Segments if they describe this same file and its partial file is there; else null (start over).</summary>
    static Segment[]? LoadControl(string ctrl, string part, string url, FileProbe probe)
    {
        try
        {
            // Last-Modified can be identical for two versions written in one second.
            if (probe.ETag is not { } tag || !tag.StartsWith('"')) return null;
            if (!File.Exists(ctrl) || !File.Exists(part)) return null;
            var c = JsonSerializer.Deserialize<Control>(File.ReadAllText(ctrl));
            if (c is null || c.Url != url || c.Size != probe.Size || c.ETag != probe.ETag || c.LastModified != probe.LastModified) return null;
            if ((c.Resource ?? ResourceId(new Uri(url))) != probe.Resource) return null;
            if (new FileInfo(part).Length != c.Size) return null;
            var size = c.Size;
            if (c.Version >= 2)
            {
                if (c.SegmentSize < 1 || c.Complete is null) return null;
                var plan = Plan(size, c.SegmentSize);
                var bits = Convert.FromBase64String(c.Complete);
                if (bits.Length != (plan.Length + 7) / 8) return null;
                for (int i = 0; i < plan.Length; i++)
                {
                    if ((bits[i / 8] & (1 << (i % 8))) != 0) plan[i].Done = plan[i].Length;
                    else if (c.Partial?.TryGetValue(i, out var d) == true) plan[i].Done = Math.Clamp(d, 0, plan[i].Length);
                }
                return plan;
            }
            // Version 1: a few big Segments, each with its bytes done from its start. Keep every byte already on disk.
            if (c.Segments is not { Count: > 0 } old || old.Any(s => s.Done < 0 || s.Done > s.Length)) return null;
            var converted = Plan(size, SegmentSizeFor(size));
            foreach (var seg in converted)
            {
                var owner = old.FirstOrDefault(o => o.Start <= seg.Start && seg.Start <= o.End);
                if (owner is not null) seg.Done = Math.Clamp(owner.Start + owner.Done - seg.Start, 0, seg.Length);
            }
            return converted;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Like <see cref="SaveControl"/>, but a failed write (e.g. the file briefly held by an antivirus on
    /// Windows) only loses the latest progress, not the download; the next save tries again.
    /// </summary>
    static void TrySaveControl(string ctrl, Func<Control> snapshot)
    {
        try { SaveControl(ctrl, snapshot()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* next save */ }
    }

    static void SaveControl(string ctrl, Control c)
    {
        var tmp = ctrl + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(c));
        File.Move(tmp, ctrl, overwrite: true);
    }

    static Control Snapshot(FileRequest request, FileProbe probe, Segment[] segments, long segmentSize, Lock gate)
    {
        var bits = new byte[(segments.Length + 7) / 8];
        var partial = new Dictionary<int, long>();
        lock (gate)
        {
            for (int i = 0; i < segments.Length; i++)
            {
                if (segments[i].Complete) bits[i / 8] |= (byte)(1 << (i % 8));
                else if (segments[i].Done > 0) partial[i] = segments[i].Done;
            }
        }
        return new Control
        {
            Version = 2, Url = request.Url, Resource = probe.Resource, Size = probe.Size!.Value, ETag = probe.ETag, LastModified = probe.LastModified,
            SegmentSize = segmentSize, Complete = Convert.ToBase64String(bits), Partial = partial,
        };
    }

    /// <summary>
    /// Range support + size: small Segments in one preallocated partial file, fetched in order from the Play Position by
    /// as many connections as <paramref name="control"/> says (read between Segments, so a change applies at once).
    /// Continues the saved Segments when the file is unchanged on the server.
    /// </summary>
    async Task RunSegmentedAsync(FileRequest request, FileProbe probe, string part, string ctrl, string extension,
        TrackContent content, Meter meter, TransferControl control, Action<FileTrack>? onTrack, CancellationToken ct)
    {
        var size = probe.Size!.Value;
        var segments = LoadControl(ctrl, part, request.Url, probe);
        var fresh = segments is null;
        // AllDebrid can stop honoring small ranges after the initial burst. Keep the
        // checkpoint machinery but stream one body, requesting a range only to resume.
        var continuous = IsAllDebrid(request.Url) || IsAllDebrid(request.Referrer);
        if (continuous)
        {
            // Older checkpoints may have gaps. Keep only the uninterrupted prefix.
            long prefix = 0;
            foreach (var saved in segments ?? [])
            {
                if (saved.Start != prefix) break;
                prefix += saved.Done;
            }
            segments = [new Segment { End = size - 1, Done = prefix }];
        }
        segments ??= Plan(size, SegmentSizeFor(size));
        control.CountSaved(segments.Count(s => s.Complete));
        var segmentSize = segments[0].Length;
        var gate = new Lock();
        var queue = new FetchQueue(segments.Length, i => segments[i].Complete);
        var key = meter.AddTrack(size, segments.Sum(s => s.Done));
        meter.Report(force: true);

        // Invalidate the old bitmap before truncating its file, even if the next save fails.
        if (fresh) File.Delete(ctrl);
        using var handle = OpenOrDiskError(() => File.OpenHandle(part, fresh ? FileMode.Create : FileMode.Open, FileAccess.ReadWrite,
            FileShare.Read | FileShare.Delete, FileOptions.Asynchronous));
        if (fresh)
        {
            try { RandomAccess.SetLength(handle, size); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw DiskError(e); }
        }
        Control Save() => Snapshot(request, probe, segments, segmentSize, gate);
        TrySaveControl(ctrl, Save);

        int SegmentAt(long offset) => (int)Math.Clamp(offset / segmentSize, 0, segments.Length - 1);
        onTrack?.Invoke(new FileTrack(content, part, size, extension, queue,
            offset =>
            {
                if (offset < 0 || offset >= size) return 0;
                long end = offset; // first byte not on disk
                lock (gate)
                    for (int i = SegmentAt(offset); i < segments.Length; i++)
                    {
                        var s = segments[i];
                        var have = s.Start + s.Done;
                        if (have <= end) break;
                        end = have;
                        if (!s.Complete) break;
                    }
                return end - offset;
            },
            SegmentAt,
            () =>
            {
                lock (gate) return segments.Where(s => s.Done > 0).Select(s => (s.Start, s.Start + s.Done - 1)).ToList();
            }));

        try
        {
            await RunWorkersAsync(queue, () => control.ConnectionsFor(false), n => meter.SetConnections(key, n),
                async (index, stop) =>
                {
                    await FetchSegmentAsync(request, segments[index], probe, continuous, handle, gate, meter, key, queue, stop);
                    control.MarkRecovered();
                },
                () => TrySaveControl(ctrl, Save), ct);
        }
        finally
        {
            meter.Report(force: true); // a pause or failure shows exactly what is saved
        }

        try { RandomAccess.FlushToDisk(handle); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw DiskError(e); }
        meter.SetConnections(key, 0);
    }

    /// <summary>
    /// Runs connections over <paramref name="queue"/> until every index is done: each takes the next index, fetches it
    /// (<paramref name="fetch"/>), and goes on; an index stopped by a player's jump goes back to the queue. Keeps
    /// <paramref name="connections"/>() connections (checked every quarter second). The first failure stops the others
    /// and is thrown; <paramref name="save"/> runs every second and at the end.
    /// </summary>
    internal static async Task RunWorkersAsync(FetchQueue queue, Func<int> connections, Action<int> reportConnections,
        Func<int, CancellationToken, Task> fetch, Action save, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var workers = new List<Task>();
        var active = 0;
        var reported = 0;
        Exception? failure = null;
        var lastSave = Stopwatch.StartNew();

        async Task Worker()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    if (Volatile.Read(ref active) > Math.Max(1, connections())) return; // fewer connections asked for
                    if (!queue.TryTake(out var index, out var moved)) return;
                    using var both = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, moved);
                    try
                    {
                        await fetch(index, both.Token);
                        queue.Complete(index);
                    }
                    catch (OperationCanceledException) when (moved.IsCancellationRequested && !stop.IsCancellationRequested)
                    {
                        queue.Release(index); // a player jumped: this connection goes there
                    }
                    catch
                    {
                        stop.Cancel();
                        queue.Release(index);
                        throw;
                    }
                }
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        }

        try
        {
            while (true)
            {
                workers.RemoveAll(w =>
                {
                    if (!w.IsCompleted) return false;
                    failure = RetryPolicy.Prefer(failure, w.Exception?.InnerException);
                    return true;
                });
                if (failure is not null) { stop.Cancel(); break; }
                if (stop.IsCancellationRequested) break;
                if (queue.AllDone && workers.Count == 0) break;
                var asked = Math.Max(1, connections());
                queue.Window = 2 * asked; // in flight within this far ahead of a player's jump: keeps going
                var wanted = Math.Min(asked, queue.Remaining);
                while (!stop.IsCancellationRequested && Volatile.Read(ref active) < wanted && queue.HasWork)
                {
                    Interlocked.Increment(ref active);
                    workers.Add(Task.Run(Worker));
                }
                // While Segments wait, the count is what was asked for; at the end connections finish one by one
                // and the last count stays shown.
                var now = Volatile.Read(ref active);
                if (queue.HasWork || now > reported) { reportConnections(now); reported = now; }
                if (lastSave.Elapsed >= SaveInterval) { save(); lastSave.Restart(); }
                if (!queue.AllDone && workers.Count == 0 && !queue.HasWork)
                    throw new EngineException("The download stopped unexpectedly");
                await Task.WhenAny(Task.WhenAny(workers.Append(Task.Delay(Timeout.Infinite, stop.Token))), Task.Delay(250, CancellationToken.None));
            }
        }
        finally
        {
            stop.Cancel();
            try { await Task.WhenAll(workers); } catch { /* collected below */ }
            foreach (var w in workers)
                failure = RetryPolicy.Prefer(failure, w.Exception?.InnerException);
            save();
            reportConnections(0);
        }
        ct.ThrowIfCancellationRequested();
        if (failure is OperationCanceledException) throw new EngineException("The download stopped unexpectedly", failure);
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    async Task FetchSegmentAsync(FileRequest request, Segment segment, FileProbe probe, bool continuous, SafeFileHandle handle, Lock gate, Meter meter, int key,
        FetchQueue queue, CancellationToken ct)
    {
        var buffer = new byte[BufferSize];
        long from, to;
        lock (gate) (from, to) = (segment.Start + segment.Done, segment.End);
        if (from > to) return;
        using var transfer = await SendAsync(request, continuous && from == 0 ? null : (from, to), ct);
        var response = transfer.Response;
        EnsureSuccess(response);
        var headers = response.Content.Headers;
        if ((probe.ETag != null && (response.Headers.ETag?.ToString() != probe.ETag
            || ResourceId(response.RequestMessage!.RequestUri!) != probe.Resource))
            || (probe.LastModified != null && headers.LastModified?.ToString("R") != probe.LastModified))
            throw new EngineException("The file version changed during the download. Retry to check it again.");
        if (continuous && response.StatusCode == HttpStatusCode.OK)
        {
            // Never append a whole file (or an HTML error page) at a resume offset.
            if (headers.ContentLength != probe.Size || headers.ContentRange != null
                || headers.ContentType?.MediaType is "text/html" or "application/xhtml+xml" or "application/json")
                throw new EngineException("AllDebrid did not return the expected file");
            if (from > 0)
            {
                lock (gate) segment.Done = 0;
                meter.Add(key, -from);
            }
        }
        else if (response.StatusCode != HttpStatusCode.PartialContent || headers.ContentRange?.From != from
            || headers.ContentRange.Length != probe.Size || headers.ContentRange.To != to)
        {
            const string message = "The server did not send the part of the file that was asked for";
            throw new EngineException(message);
        }
        await using var body = await response.Content.ReadAsStreamAsync(ct);
        int n;
        while (true)
        {
            lock (gate) if (segment.Start + segment.Done > segment.End) break;
            n = await ReadAsync(body, buffer, transfer.Token, ct);
            if (n == 0) break;
            long offset, room;
            lock (gate) (offset, room) = (segment.Start + segment.Done, segment.End - (segment.Start + segment.Done) + 1);
            var take = (int)Math.Min(n, room);
            try { await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, take), offset, ct); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw DiskError(e); }
            lock (gate) segment.Done += take;
            meter.Add(key, take);
            queue.Changed.Signal();
        }
        lock (gate) if (segment.Start + segment.Done <= segment.End) throw new EngineException("The connection closed early", transient: true);
    }

    /// <summary>Classify IO failures as transient here, where the stream is known to be a network response.</summary>
    static async Task<int> ReadAsync(Stream body, byte[] buffer, CancellationToken transfer, CancellationToken ct)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(transfer);
        idle.CancelAfter(IdleTimeout);
        try
        {
            transfer.ThrowIfCancellationRequested();
            return await body.ReadAsync(buffer, idle.Token);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException && transfer.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
            throw new SiteHeldException();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new EngineException("The server stopped sending data", transient: true);
        }
        catch (IOException e) when (!ct.IsCancellationRequested)
        {
            throw new EngineException($"The connection broke: {e.Message}", e, transient: true);
        }
    }

    // One deadline across hops and body reads. Pause only the network timer
    // while waiting for admission, leaving caller cancellation in force.
    internal sealed class NetworkBudget(CancellationToken ct, TimeSpan timeout) : IDisposable
    {
        readonly Stopwatch elapsed = new();
        readonly CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(ct);
        public CancellationToken Token => source.Token;
        public void Pause()
        {
            elapsed.Stop();
            source.CancelAfter(Timeout.InfiniteTimeSpan);
        }
        public void Start()
        {
            var remaining = timeout - elapsed.Elapsed;
            if (remaining <= TimeSpan.Zero) throw new EngineException("The server did not answer in time", transient: true);
            source.CancelAfter(remaining);
            elapsed.Start();
        }
        public void Dispose() => source.Dispose();
    }

    /// <summary>
    /// GET <paramref name="request"/> (optionally a byte range), following redirects by hand: the Cookie
    /// header is only sent while the host is still the original one and the address hasn't dropped from https to http. Headers only; the body is streamed.
    /// </summary>
    async Task<Transfer> SendAsync(FileRequest request, (long From, long? To)? range, CancellationToken ct,
        NetworkBudget? budget = null)
    {
        var url = new Uri(request.Url);
        var originalHost = url.Host;
        var originalScheme = url.Scheme;
        for (int hop = 0; ; hop++)
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, url);
            if (range is { } r) message.Headers.Range = new RangeHeaderValue(r.From, r.To);
            if (!string.IsNullOrWhiteSpace(request.UserAgent)) message.Headers.TryAddWithoutValidation("User-Agent", request.UserAgent);
            if (!string.IsNullOrWhiteSpace(request.Referrer)) message.Headers.TryAddWithoutValidation("Referer", request.Referrer);
            // Same host only, and never from https down to http (the cookies may be Secure ones).
            if (!string.IsNullOrWhiteSpace(request.Cookies) && string.Equals(url.Host, originalHost, StringComparison.OrdinalIgnoreCase)
                && !(originalScheme == Uri.UriSchemeHttps && url.Scheme == Uri.UriSchemeHttp))
                message.Headers.TryAddWithoutValidation("Cookie", request.Cookies);
            foreach (var (name, value) in request.Headers ?? [])
                if (!ReservedHeaders.Contains(name) && !value.Any(char.IsControl))
                    message.Headers.TryAddWithoutValidation(name, value);
            message.Headers.AcceptEncoding.ParseAdd("identity");

            var transfer = await SendHopAsync(message, request.Url, ct, budget);
            var response = transfer.Response;
            if ((int)response.StatusCode is not (>= 300 and < 400) || response.Headers.Location is not { } location)
                return transfer;
            transfer.Dispose();
            if (hop == MaxRedirects) throw new EngineException("The server redirected too many times");
            url = location.IsAbsoluteUri ? location : new Uri(url, location);
            if (url.Scheme is not ("http" or "https")) throw new EngineException("The server redirected to a non-web address");
        }
    }

    sealed class Transfer(HttpResponseMessage response, SitePolicy.Permit? permit, CancellationToken ct) : IDisposable
    {
        public HttpResponseMessage Response => response;
        public CancellationToken Token => permit?.Token ?? ct;
        public void Dispose()
        {
            response.Dispose();
            permit?.Dispose();
        }
    }

    async Task<Transfer> SendHopAsync(HttpRequestMessage message, string initialUrl, CancellationToken ct, NetworkBudget? budget)
    {
        budget?.Pause();
        var permit = sites == null ? null : await sites.BeginHttpAsync(message.RequestUri!.AbsoluteUri, ct, initialUrl);
        HttpResponseMessage? response = null;
        try
        {
            using var answer = CancellationTokenSource.CreateLinkedTokenSource(permit?.Token ?? ct);
            budget?.Start();
            answer.CancelAfter(AnswerTimeout);
            try { response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, answer.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && permit?.Token.IsCancellationRequested == true)
            {
                throw new SiteHeldException();
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new EngineException("The server did not answer", transient: true);
            }
            var status = (int)response.StatusCode;
            permit?.ReportHeaders(status,
                response.Headers.TryGetValues("Retry-After", out var delays) ? delays.FirstOrDefault() : null,
                stop: status is >= 400 and < 600 && SitePolicy.IsStopInstruction(response.ReasonPhrase));
            return new Transfer(response, permit, ct);
        }
        catch
        {
            response?.Dispose();
            permit?.Dispose();
            throw;
        }
    }

    /// <summary>How long a server may take to start answering a request (then it is retried like a dropped connection).</summary>
    internal TimeSpan AnswerTimeout { get; set; } = IdleTimeout;

    /// <summary>Headers the engine sets itself (a stream's own list may name them too).</summary>
    static readonly HashSet<string> ReservedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Range", "Cookie", "Accept-Encoding", "Host", "Content-Length", "Connection", "Transfer-Encoding", "User-Agent", "Referer",
    };

    /// <summary>
    /// GET a small resource whole (or <paramref name="range"/> of it) into memory: a playlist, a key, a stream Fragment.
    /// Reports failure to the scheduler. <paramref name="received"/> counts bytes as
    /// they arrive (progress). More than <paramref name="maxBytes"/> fails.
    /// </summary>
    internal async Task<byte[]> GetBytesAsync(FileRequest request, (long From, long? To)? range, long maxBytes,
        Action<int>? received, CancellationToken ct) => (await GetWithUrlAsync(request, range, maxBytes, received, ct)).Bytes;

    /// <summary>
    /// <see cref="GetBytesAsync"/>, plus the address the bytes came from after redirects (relative addresses in a
    /// playlist are resolved against it, as players do).
    /// </summary>
    internal async Task<(byte[] Bytes, Uri Url)> GetWithUrlAsync(FileRequest request, (long From, long? To)? range, long maxBytes,
        Action<int>? received, CancellationToken ct, NetworkBudget? budget = null)
    {
        if (budget != null) ct = budget.Token;
        var buffer = new byte[BufferSize];
        var counted = 0L;
        try
        {
            using var transfer = await SendAsync(request, range, ct, budget);
            var response = transfer.Response;
            EnsureSuccess(response);
            if (range is { } r && response.StatusCode != HttpStatusCode.PartialContent)
                throw new EngineException("The server did not send the part of the stream that was asked for");
            var expected = response.Content.Headers.ContentLength;
            if (expected > maxBytes) throw new EngineException("A piece of the stream is unexpectedly large");
            using var memory = new MemoryStream(expected is > 0 ? (int)expected.Value : 0);
            await using var body = await response.Content.ReadAsStreamAsync(ct);
            int n;
            while ((n = await ReadAsync(body, buffer, transfer.Token, ct)) > 0)
            {
                if (memory.Length + n > maxBytes) throw new EngineException("A piece of the stream is unexpectedly large");
                memory.Write(buffer, 0, n);
                counted += n;
                received?.Invoke(n);
            }
            if (expected is { } e && memory.Length != e) throw new EngineException("The connection closed early", transient: true);
            return (memory.ToArray(), response.RequestMessage?.RequestUri ?? new Uri(request.Url));
        }
        catch (Exception error)
        {
            if (counted > 0) received?.Invoke((int)-counted);
            if (error is HttpRequestException h) throw new EngineException(NetworkMessage(h), h);
            throw;
        }
    }

    static void EnsureSuccess(HttpResponseMessage r)
    {
        if (r.IsSuccessStatusCode) return;
        var code = (int)r.StatusCode;
        var reason = string.IsNullOrWhiteSpace(r.ReasonPhrase) ? r.StatusCode.ToString() : r.ReasonPhrase;
        throw new EngineException($"The server answered {code} {reason}", statusCode: code);
    }

    static string NetworkMessage(HttpRequestException e) =>
        $"Could not reach the server: {e.InnerException?.Message ?? e.Message}";

}

/// <summary>
/// Counts the bytes of a Download's Tracks across their connections and reports progress (speed over the last few
/// seconds). Total: the sum of the Tracks' sizes once all are known (an estimate for streams).
/// </summary>
internal sealed class Meter(IProgress<DownloadProgress> progress)
{
    static readonly TimeSpan ReportInterval = TimeSpan.FromMilliseconds(250);
    readonly Lock gate = new();
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly Queue<(TimeSpan At, long Bytes)> samples = new();
    readonly List<(long? Total, long Done, int Connections)> tracks = [];
    TimeSpan lastReport = TimeSpan.FromDays(-1); // the first report goes out at once

    /// <summary>A Track of <paramref name="total"/> bytes (null: unknown) with <paramref name="done"/> already on disk.</summary>
    public int AddTrack(long? total, long done)
    {
        lock (gate)
        {
            tracks.Add((total, done, 0));
            samples.Clear(); // bytes already on disk are not speed
            return tracks.Count - 1;
        }
    }

    public void SetTotal(int key, long? total)
    {
        lock (gate) tracks[key] = tracks[key] with { Total = total };
    }

    /// <summary>Connections now working on a Track; a new count shows at once.</summary>
    public void SetConnections(int key, int n)
    {
        lock (gate)
        {
            if (tracks[key].Connections == n) return;
            tracks[key] = tracks[key] with { Connections = n };
            if (n > 0) Report(force: true);
        }
    }

    public long Done { get { lock (gate) return tracks.Sum(t => t.Done); } }

    public void Add(int key, long n)
    {
        lock (gate) tracks[key] = tracks[key] with { Done = tracks[key].Done + n };
        Report(force: false);
    }

    public void Report(bool force)
    {
        lock (gate)
        {
            var now = clock.Elapsed;
            if (!force && now - lastReport < ReportInterval) return;
            lastReport = now;
            var done = tracks.Sum(t => t.Done);
            long? total = tracks.Count > 0 && tracks.All(t => t.Total is not null) ? tracks.Sum(t => t.Total!.Value) : null;
            samples.Enqueue((now, done));
            while (samples.Count > 1 && now - samples.Peek().At > TimeSpan.FromSeconds(3)) samples.Dequeue();
            var (firstAt, firstBytes) = samples.Peek();
            double? speed = now - firstAt > TimeSpan.FromMilliseconds(100)
                ? Math.Max(0, done - firstBytes) / (now - firstAt).TotalSeconds
                : null;
            double? percent = total is > 0 ? Math.Min(100, done * 100.0 / total.Value) : total == 0 ? 100 : null;
            var connections = tracks.Sum(t => t.Connections);
            // inside the lock: reports from several connections arrive in order
            progress.Report(new DownloadProgress(percent, done, total, speed, connections > 0 ? connections : null));
        }
    }
}
