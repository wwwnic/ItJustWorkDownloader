using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace DownloadManager.Tests.Support;

/// <summary>
/// Seam C: a real local HTTP server serving scripted files to the App's File Engine (no internet).
/// Each <see cref="ServedFile"/> says how the server behaves (ranges, validators, speed, failures, required
/// cookie / referrer). Every request is recorded, with how many were in flight at once.
/// </summary>
public sealed class FileServer : IAsyncDisposable
{
    readonly WebApplication app;
    readonly Dictionary<string, ServedFile> files = new();
    readonly List<SeenRequest> seen = [];

    public string BaseUrl { get; }

    public FileServer()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(k => k.Listen(IPAddress.Loopback, 0));
        app = builder.Build();
        app.Run(Handle);
        app.StartAsync().GetAwaiter().GetResult();
        BaseUrl = app.Urls.First().TrimEnd('/');
    }

    /// <summary>Serves <paramref name="file"/> at <paramref name="path"/>; returns its URL.</summary>
    public string Serve(string path, ServedFile file)
    {
        lock (files) files[path] = file;
        return BaseUrl + path;
    }

    public static byte[] RandomBytes(int length, int seed = 1)
    {
        var b = new byte[length];
        new Random(seed).NextBytes(b);
        return b;
    }

    public IReadOnlyList<SeenRequest> Requests(string path)
    {
        lock (seen) return seen.Where(r => r.Path == path).ToList();
    }

    /// <summary>Most requests for <paramref name="path"/> (first-byte probes aside) that were sending bytes at the same time.</summary>
    public int MaxInFlight(string path)
    {
        lock (files) return files.TryGetValue(path, out var f) ? f.MaxInFlight : 0;
    }

    /// <summary>Requests for <paramref name="path"/> (first-byte probes aside) sending bytes right now.</summary>
    public int InFlight(string path)
    {
        lock (files) return files.TryGetValue(path, out var f) ? f.InFlightNow : 0;
    }

    async Task Handle(HttpContext ctx)
    {
        var path = ctx.Request.Path.ToUriComponent();
        ServedFile? file;
        lock (files) files.TryGetValue(path, out file);
        var req = new SeenRequest(path,
            ctx.Request.Headers.Range.ToString() is { Length: > 0 } r ? r : null,
            ctx.Request.Headers.Cookie.ToString() is { Length: > 0 } c ? c : null,
            ctx.Request.Headers.Referer.ToString() is { Length: > 0 } rf ? rf : null,
            ctx.Request.Headers.UserAgent.ToString() is { Length: > 0 } ua ? ua : null,
            ctx.Request.Headers.Origin.ToString() is { Length: > 0 } o ? o : null);
        lock (seen) seen.Add(req);

        if (file is null) { ctx.Response.StatusCode = 404; return; }
        if (file.RetryAfter is { } delay) ctx.Response.Headers.RetryAfter = delay;
        if (file.RedirectTo is { } target) { ctx.Response.StatusCode = 302; ctx.Response.Headers.Location = target; return; }
        if (file.Status is { } forced) { ctx.Response.StatusCode = forced; return; }
        if (file.RequireCookie is { } cookie && req.Cookie != cookie) { ctx.Response.StatusCode = 403; return; }
        if (file.RequireReferer is { } referer && req.Referer != referer) { ctx.Response.StatusCode = 403; return; }
        if (file.FailNext(req) is { } failStatus) { ctx.Response.StatusCode = failStatus; return; }
        if (file.FailRangesFrom is { } fr && req.Range is { } rr && rr != "bytes=0-0"
            && TryParseRange(rr, file.Content.Length, out var failFrom, out _) && failFrom >= fr.Offset)
        { ctx.Response.StatusCode = fr.Status; return; }

        var content = file.Content;
        long from = 0, to = content.Length - 1;
        var partial = false;
        if (file.AcceptRanges && req.Range is { } range && (!file.RangeOnlyForProbe || range == "bytes=0-0")
            && TryParseRange(range, content.Length, out var f, out var t))
        {
            if (f >= content.Length)
            {
                ctx.Response.StatusCode = 416;
                ctx.Response.Headers.ContentRange = $"bytes */{content.Length}";
                return;
            }
            (from, to, partial) = (f, t, true);
        }

        ctx.Response.StatusCode = partial ? 206 : 200;
        if (file.AcceptRanges) ctx.Response.Headers.AcceptRanges = "bytes";
        if (partial) ctx.Response.Headers.ContentRange = $"bytes {from}-{to}/{content.Length}";
        if (file.ETag is { } etag) ctx.Response.Headers.ETag = etag;
        if (file.LastModified is { } lm) ctx.Response.Headers.LastModified = lm.ToString("R");
        if (file.ContentDisposition is { } cd) ctx.Response.Headers.ContentDisposition = cd;
        ctx.Response.ContentType = file.ContentType;
        var length = to - from + 1;
        if (!file.HideLength) ctx.Response.ContentLength = length;

        var probe = req.Range == "bytes=0-0"; // the App's first-byte probe is not counted in MaxInFlight
        var killed = file.Enter(count: !probe);
        try
        {
            var sent = 0L;
            var chunk = file.BytesPerSecond is { } bps ? Math.Max(1024, bps / 20) : 64 * 1024;
            var cutAt = file.CutAfter(req);
            while (sent < length)
            {
                if (killed.IsCancellationRequested) { ctx.Abort(); return; }
                var n = (int)Math.Min(chunk, length - sent);
                if (cutAt is { } cut && sent + n > cut)
                {
                    await ctx.Response.Body.WriteAsync(content.AsMemory((int)(from + sent), (int)Math.Max(0, cut - sent)));
                    await ctx.Response.Body.FlushAsync();
                    // Let the client read them all first: on Windows, closing a loopback connection with bytes still on
                    // their way can lose them, and sometimes the client isn't even told (it then waits its 30 s idle
                    // timeout). 200 ms was measured to be too short, 2 s is reliable.
                    await Task.Delay(TimeSpan.FromSeconds(2));
                    ctx.Abort(); // connection drops mid-file
                    return;
                }
                await ctx.Response.Body.WriteAsync(content.AsMemory((int)(from + sent), n), ctx.RequestAborted);
                sent += n;
                if (file.BytesPerSecond is not null) await Task.Delay(50, ctx.RequestAborted);
            }
        }
        catch (OperationCanceledException) { /* client went away (pause) */ }
        catch (IOException) { }
        finally { file.Leave(count: !probe); }
    }

    static bool TryParseRange(string header, long length, out long from, out long to)
    {
        from = to = 0;
        if (!header.StartsWith("bytes=", StringComparison.Ordinal) || header.Contains(',')) return false;
        var parts = header["bytes=".Length..].Split('-');
        if (parts.Length != 2 || !long.TryParse(parts[0], out from)) return false;
        to = parts[1].Length == 0 ? length - 1 : long.Parse(parts[1]);
        to = Math.Min(to, length - 1);
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
    }
}

/// <summary>What the server saw for one request.</summary>
public sealed record SeenRequest(string Path, string? Range, string? Cookie, string? Referer, string? UserAgent, string? Origin = null);

/// <summary>One scripted file. Mutable between runs (e.g. change Content + ETag to simulate a new version).</summary>
public sealed class ServedFile
{
    public byte[] Content { get; set; } = [];
    public bool AcceptRanges { get; set; } = true;
    public string? ETag { get; set; }
    public DateTimeOffset? LastModified { get; set; }
    public string? ContentDisposition { get; set; }
    public string ContentType { get; set; } = "application/octet-stream";
    /// <summary>No Content-Length (chunked): size unknown.</summary>
    public bool HideLength { get; set; }
    /// <summary>Per-request throttle (bytes per second).</summary>
    public long? BytesPerSecond { get; set; }
    /// <summary>Every request answers this status.</summary>
    public int? Status { get; set; }
    public string? RetryAfter { get; set; }
    public string? RedirectTo { get; set; }
    public string? RequireCookie { get; set; }
    public string? RequireReferer { get; set; }
    /// <summary>Range requests other than the first-byte probe get the whole file (200): a server that lies about ranges.</summary>
    public bool RangeOnlyForProbe { get; set; }
    /// <summary>Answer this status to the next N body requests (not the first-byte probe): transient server errors.</summary>
    public (int Count, int Status)? FailBodyRequests { get; set; }
    /// <summary>Range requests starting at or after Offset answer Status (not the probe): one Segment that always fails.</summary>
    public (long Offset, int Status)? FailRangesFrom { get; set; }
    /// <summary>Drop the connection after this many bytes on the next N body requests.</summary>
    public (int Count, long AfterBytes)? CutBodyRequests { get; set; }

    readonly Lock gate = new();
    int inFlight;
    public int MaxInFlight { get { lock (gate) return maxInFlight; } }
    public int InFlightNow { get { lock (gate) return inFlight; } }
    int maxInFlight;

    CancellationTokenSource killer = new();

    /// <summary>Drops every connection sending this file right now (network cut).</summary>
    public void DropConnections()
    {
        lock (gate) { killer.Cancel(); killer = new(); }
    }

    internal CancellationToken Enter(bool count)
    {
        lock (gate)
        {
            if (count) maxInFlight = Math.Max(maxInFlight, ++inFlight);
            return killer.Token;
        }
    }
    internal void Leave(bool count) { if (count) lock (gate) inFlight--; }

    static bool IsProbe(SeenRequest r) => r.Range == "bytes=0-0";

    internal int? FailNext(SeenRequest r)
    {
        lock (gate)
        {
            if (IsProbe(r) || FailBodyRequests is not { Count: > 0 } f) return null;
            FailBodyRequests = (f.Count - 1, f.Status);
            return f.Status;
        }
    }

    internal long? CutAfter(SeenRequest r)
    {
        lock (gate)
        {
            if (IsProbe(r) || CutBodyRequests is not { Count: > 0 } c) return null;
            CutBodyRequests = (c.Count - 1, c.AfterBytes);
            return c.AfterBytes;
        }
    }
}
