using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;

namespace DownloadManager.App.Engine;

/// <summary>
/// HTTP-backed File Engine. Follows redirects itself so cookies only go to the host they belong to.
/// Asks for no compression (byte ranges must address the file's own bytes).
/// </summary>
public sealed class FileEngine : IFileEngine, IDisposable
{
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(15);
    const int MaxRedirects = 10;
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
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(targetPath))!);
        try
        {
            await RunSingleAsync(request, part, progress, ct);
        }
        catch (HttpRequestException e)
        {
            throw new EngineException(NetworkMessage(e), e);
        }
        catch (IOException e) when (!ct.IsCancellationRequested)
        {
            throw new EngineException($"The connection broke: {e.Message}", e);
        }
        File.Move(part, targetPath);
        return new DownloadOutcome(targetPath);
    }

    /// <summary>Partial file of a File Download.</summary>
    public static string PartPath(string targetPath) => targetPath + ".part";

    /// <summary>Every file a File Download may leave beside its target (for delete).</summary>
    public static IReadOnlyList<string> WorkFiles(string targetPath) => [PartPath(targetPath)];

    /// <summary>One connection, from the start (no range support, unknown size, or a resume we can't trust).</summary>
    async Task RunSingleAsync(FileRequest request, string part, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        using var response = await SendAsync(request, null, ct);
        EnsureSuccess(response);
        var total = response.Content.Headers.ContentLength;
        var meter = new Meter(total, 1, progress);
        meter.Report(force: true);
        await using (var body = await response.Content.ReadAsStreamAsync(ct))
        await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.Read, BufferSize, useAsync: true))
        {
            var buffer = new byte[BufferSize];
            int n;
            while ((n = await body.ReadAsync(buffer, ct)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, n), ct);
                meter.Add(n);
            }
        }
        if (total is { } t && meter.Done != t)
            throw new EngineException($"The connection closed early ({meter.Done} of {t} bytes)");
        meter.Report(force: true);
    }

    /// <summary>
    /// GET <paramref name="request"/> (optionally a byte range), following redirects by hand: the Cookie
    /// header is only sent while the host is still the original one. Headers only; the body is streamed.
    /// </summary>
    async Task<HttpResponseMessage> SendAsync(FileRequest request, (long From, long? To)? range, CancellationToken ct)
    {
        var url = new Uri(request.Url);
        var originalHost = url.Host;
        for (int hop = 0; ; hop++)
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, url);
            if (range is { } r) message.Headers.Range = new RangeHeaderValue(r.From, r.To);
            if (!string.IsNullOrWhiteSpace(request.UserAgent)) message.Headers.TryAddWithoutValidation("User-Agent", request.UserAgent);
            if (!string.IsNullOrWhiteSpace(request.Referrer)) message.Headers.TryAddWithoutValidation("Referer", request.Referrer);
            if (!string.IsNullOrWhiteSpace(request.Cookies) && string.Equals(url.Host, originalHost, StringComparison.OrdinalIgnoreCase))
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
            }
            progress.Report(p);
        }
    }
}
