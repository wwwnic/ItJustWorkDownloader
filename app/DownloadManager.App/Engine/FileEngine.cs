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
public sealed class FileEngine : IFileEngine, IDisposable
{
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(15);
    const int MaxRedirects = 10;
    /// <summary>Most Segments (connections) per File Download.</summary>
    public const int MaxSegments = 8;
    /// <summary>Smallest Segment: smaller files get fewer Segments.</summary>
    public const long MinSegmentBytes = 1024 * 1024;
    /// <summary>Retries of one Segment (network error, 5xx, dropped connection) before the File Download fails.</summary>
    const int SegmentRetries = 3;
    static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(30);
    static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(1);
    const int BufferSize = 64 * 1024;
    static readonly TimeSpan ReportInterval = TimeSpan.FromMilliseconds(250);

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

    public async Task<FileProbe> ProbeAsync(FileRequest request, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(ProbeTimeout);
        try
        {
            using var response = await SendAsync(request, (0, 0), cts.Token);
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                // Empty file (no byte 0 to ask for): ask for the whole thing.
                using var whole = await SendAsync(request, null, cts.Token);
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
            throw new EngineException("The server did not answer in time");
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
        FileNameOf(r.Content.Headers.ContentDisposition));

    static string? FileNameOf(ContentDispositionHeaderValue? cd)
    {
        var name = cd?.FileNameStar ?? cd?.FileName;
        name = name?.Trim().Trim('"').Trim();
        return string.IsNullOrEmpty(name) ? null : Path.GetFileName(name.Replace('\\', '/'));
    }

    public async Task<DownloadOutcome> DownloadAsync(FileRequest request, string targetPath,
        IProgress<DownloadProgress> progress, CancellationToken ct = default)
    {
        var part = PartPath(targetPath);
        var ctrl = ControlPath(targetPath);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(targetPath))!);
        var probe = await ProbeAsync(request, ct);
        try
        {
            if (probe is { AcceptsRanges: true, Size: > 0 })
                await RunSegmentedAsync(request, probe, part, ctrl, progress, ct);
            else
            {
                File.Delete(ctrl);
                await RunSingleAsync(request, part, progress, ct);
            }
        }
        catch (HttpRequestException e)
        {
            throw new EngineException(NetworkMessage(e), e);
        }
        catch (IOException e) when (!ct.IsCancellationRequested)
        {
            throw new EngineException($"The connection broke: {e.Message}", e);
        }
        try { File.Move(part, targetPath); }
        catch (IOException e) when (File.Exists(targetPath))
        {
            throw new EngineException($"A file named {Path.GetFileName(targetPath)} is already in the download folder", e);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw DiskError(e);
        }
        TryDelete(ctrl);
        return new DownloadOutcome(targetPath);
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
    async Task RunSingleAsync(FileRequest request, string part, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        using var response = await SendAsync(request, null, ct);
        EnsureSuccess(response);
        var total = response.Content.Headers.ContentLength;
        var meter = new Meter(total, 1, progress);
        meter.Report(force: true);
        await using (var body = await response.Content.ReadAsStreamAsync(ct))
        await using (var file = OpenOrDiskError(() => new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.Read, BufferSize, useAsync: true)))
        {
            var buffer = new byte[BufferSize];
            int n;
            while ((n = await ReadAsync(body, buffer, ct)) > 0)
            {
                try { await file.WriteAsync(buffer.AsMemory(0, n), ct); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw DiskError(e); }
                meter.Add(n);
            }
        }
        if (total is { } t && meter.Done != t)
            throw new EngineException($"The connection closed early ({meter.Done} of {t} bytes)");
        meter.Report(force: true);
    }

    static T OpenOrDiskError<T>(Func<T> open)
    {
        try { return open(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw DiskError(e); }
    }

    // ---- Segments ----

    /// <summary>One byte range [Start, End] and how many of its bytes are on disk. Mutated under the run's lock.</summary>
    sealed class Segment
    {
        public long Start { get; set; }
        public long End { get; set; }
        public long Done { get; set; }
        public long Length => End - Start + 1;
    }

    /// <summary>What a later run needs to continue: which file (size + validators) and each Segment's progress.</summary>
    sealed class Control
    {
        public string Url { get; set; } = "";
        public long Size { get; set; }
        public string? ETag { get; set; }
        public string? LastModified { get; set; }
        public List<Segment> Segments { get; set; } = [];
    }

    static List<Segment> Plan(long size)
    {
        var count = (int)Math.Clamp((size + MinSegmentBytes - 1) / MinSegmentBytes, 1, MaxSegments);
        var length = size / count;
        return Enumerable.Range(0, count)
            .Select(i => new Segment { Start = i * length, End = i == count - 1 ? size - 1 : (i + 1) * length - 1 })
            .ToList();
    }

    /// <summary>The saved Control if it describes this same file and its partial file is there; else null (start over).</summary>
    static Control? LoadControl(string ctrl, string part, FileProbe probe)
    {
        try
        {
            if (!File.Exists(ctrl) || !File.Exists(part)) return null;
            var c = JsonSerializer.Deserialize<Control>(File.ReadAllText(ctrl));
            if (c is null || c.Size != probe.Size || c.ETag != probe.ETag || c.LastModified != probe.LastModified) return null;
            if (new FileInfo(part).Length != c.Size || c.Segments.Count == 0) return null;
            if (c.Segments.Any(s => s.Done < 0 || s.Done > s.Length)) return null;
            return c;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Like <see cref="SaveControl"/>, but a failed write (e.g. the file briefly held by an antivirus on
    /// Windows) only loses the latest progress, not the download; the next save tries again.
    /// </summary>
    static void TrySaveControl(string ctrl, Control c, Lock gate)
    {
        try { SaveControl(ctrl, c, gate); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* next save */ }
    }

    static void SaveControl(string ctrl, Control c, Lock gate)
    {
        string json;
        lock (gate) json = JsonSerializer.Serialize(c);
        var tmp = ctrl + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, ctrl, overwrite: true);
    }

    /// <summary>
    /// Range support + size: one connection per unfinished Segment, each writing at its own offset of the
    /// preallocated partial file. Continues the saved Segments when the file is unchanged on the server.
    /// </summary>
    async Task RunSegmentedAsync(FileRequest request, FileProbe probe, string part, string ctrl,
        IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        var size = probe.Size!.Value;
        var control = LoadControl(ctrl, part, probe);
        var fresh = control is null;
        control ??= new Control
        {
            Url = request.Url, Size = size, ETag = probe.ETag, LastModified = probe.LastModified, Segments = Plan(size),
        };
        var gate = new Lock();
        var unfinished = control.Segments.Count(s => s.Done < s.Length);
        var meter = new Meter(size, Math.Max(1, unfinished), progress, control.Segments.Sum(s => s.Done));
        meter.Report(force: true);

        using (var handle = OpenOrDiskError(() => File.OpenHandle(part, fresh ? FileMode.Create : FileMode.Open, FileAccess.ReadWrite,
                   FileShare.Read, FileOptions.Asynchronous)))
        {
            if (fresh)
            {
                try { RandomAccess.SetLength(handle, size); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw DiskError(e); }
            }
            TrySaveControl(ctrl, control, gate);

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var workers = control.Segments.Where(s => s.Done < s.Length)
                .Select(s => Task.Run(async () =>
                {
                    try { await FetchSegmentAsync(request, s, handle, gate, meter, stop.Token); }
                    catch
                    {
                        stop.Cancel(); // one Segment failed: stop the others now, not when their turn to be awaited comes
                        throw;
                    }
                })).ToList();
            var saver = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        await Task.Delay(SaveInterval, stop.Token);
                        TrySaveControl(ctrl, control, gate);
                    }
                }
                catch (OperationCanceledException) { }
            });

            Exception? failure = null;
            foreach (var w in workers)
            {
                try { await w; }
                catch (Exception e)
                {
                    // First real failure wins; our own cancel of the others is not one.
                    if (failure is null || (failure is OperationCanceledException && e is not OperationCanceledException))
                        failure = e;
                    stop.Cancel();
                }
            }
            stop.Cancel();
            await saver;
            TrySaveControl(ctrl, control, gate);
            meter.Report(force: true); // the Download's bytes match what is saved, also when paused or failed
            if (failure is not null)
            {
                ct.ThrowIfCancellationRequested();
                if (failure is OperationCanceledException) throw new EngineException("The download stopped unexpectedly", failure);
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }
            try { RandomAccess.FlushToDisk(handle); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw DiskError(e); }
        }
        meter.Report(force: true);
    }

    /// <summary>Fetches the rest of one Segment, retrying network errors, 5xx and dropped connections a few times.</summary>
    async Task FetchSegmentAsync(FileRequest request, Segment segment, SafeFileHandle handle, Lock gate, Meter meter,
        CancellationToken ct)
    {
        var buffer = new byte[BufferSize];
        var failures = 0;
        while (true)
        {
            long from, to;
            lock (gate) (from, to) = (segment.Start + segment.Done, segment.End);
            if (from > to) return;
            try
            {
                using var response = await SendAsync(request, (from, to), ct);
                if ((int)response.StatusCode >= 500) throw new TransientException($"The server answered {(int)response.StatusCode} {response.ReasonPhrase}");
                EnsureSuccess(response);
                if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange?.From != from)
                    throw new EngineException("The server did not send the part of the file that was asked for");
                await using var body = await response.Content.ReadAsStreamAsync(ct);
                int n;
                while (true)
                {
                    lock (gate) if (segment.Start + segment.Done > segment.End) break;
                    n = await ReadAsync(body, buffer, ct);
                    if (n == 0) break;
                    long offset, room;
                    lock (gate) (offset, room) = (segment.Start + segment.Done, segment.End - (segment.Start + segment.Done) + 1);
                    var take = (int)Math.Min(n, room);
                    try { await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, take), offset, ct); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw DiskError(e); }
                    lock (gate) segment.Done += take;
                    meter.Add(take);
                    failures = 0;
                }
                lock (gate) if (segment.Start + segment.Done <= segment.End) throw new TransientException("The connection closed early");
                return;
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is TransientException or HttpRequestException or IOException)
            {
                if (++failures > SegmentRetries)
                    throw new EngineException(e is HttpRequestException h ? NetworkMessage(h) : e.Message, e);
                await Task.Delay(TimeSpan.FromMilliseconds(250 * (1 << failures)), ct);
            }
        }
    }

    /// <summary>A Segment error worth retrying.</summary>
    sealed class TransientException(string message) : Exception(message);

    /// <summary>Read that fails (IOException) when the server sends nothing for <see cref="IdleTimeout"/>.</summary>
    static async Task<int> ReadAsync(Stream body, byte[] buffer, CancellationToken ct)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idle.CancelAfter(IdleTimeout);
        try { return await body.ReadAsync(buffer, idle.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException("The server stopped sending data");
        }
    }

    /// <summary>
    /// GET <paramref name="request"/> (optionally a byte range), following redirects by hand: the Cookie
    /// header is only sent while the host is still the original one and the address hasn't dropped from https to http. Headers only; the body is streamed.
    /// </summary>
    async Task<HttpResponseMessage> SendAsync(FileRequest request, (long From, long? To)? range, CancellationToken ct)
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
            message.Headers.AcceptEncoding.ParseAdd("identity");

            var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            {
                response.Dispose();
                if (hop == MaxRedirects) throw new EngineException("The server redirected too many times");
                url = location.IsAbsoluteUri ? location : new Uri(url, location);
                if (url.Scheme is not ("http" or "https")) throw new EngineException("The server redirected to a non-web address");
                continue;
            }
            return response;
        }
    }

    static void EnsureSuccess(HttpResponseMessage r)
    {
        if (r.IsSuccessStatusCode) return;
        var code = (int)r.StatusCode;
        var reason = string.IsNullOrWhiteSpace(r.ReasonPhrase) ? r.StatusCode.ToString() : r.ReasonPhrase;
        throw new EngineException($"The server answered {code} {reason}");
    }

    static string NetworkMessage(HttpRequestException e) =>
        $"Could not reach the server: {e.InnerException?.Message ?? e.Message}";

    /// <summary>Counts bytes across connections and reports progress (with speed over the last few seconds).</summary>
    sealed class Meter(long? total, int connections, IProgress<DownloadProgress> progress, long alreadyDone = 0)
    {
        readonly Lock gate = new();
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly Queue<(TimeSpan At, long Bytes)> samples = new();
        TimeSpan lastReport = TimeSpan.MinValue;
        long done = alreadyDone;

        public long Done { get { lock (gate) return done; } }

        public void Add(long n)
        {
            lock (gate) done += n;
            Report(force: false);
        }

        public void Report(bool force)
        {
            DownloadProgress p;
            lock (gate)
            {
                var now = clock.Elapsed;
                if (!force && now - lastReport < ReportInterval) return;
                lastReport = now;
                samples.Enqueue((now, done));
                while (samples.Count > 1 && now - samples.Peek().At > TimeSpan.FromSeconds(3)) samples.Dequeue();
                var (firstAt, firstBytes) = samples.Peek();
                double? speed = now - firstAt > TimeSpan.FromMilliseconds(100)
                    ? (done - firstBytes) / (now - firstAt).TotalSeconds
                    : null;
                double? percent = total is > 0 ? Math.Min(100, done * 100.0 / total.Value) : total == 0 ? 100 : null;
                p = new DownloadProgress(percent, done, total, speed, connections);
                progress.Report(p); // inside the lock: reports from several Segments arrive in order
            }
        }
    }
}
