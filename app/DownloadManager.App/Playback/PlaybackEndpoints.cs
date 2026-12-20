using System.Security.Cryptography;
using System.Text;
using DownloadManager.App.Downloads;
using DownloadManager.App.Engine;
using Microsoft.AspNetCore.StaticFiles;

namespace DownloadManager.App.Playback;

/// <summary>
/// The playback server: <c>GET /play/{key}/{id}/...</c> serves a Download to a player while it downloads (and after).
/// No token header (players can't send one): the key in the path is the secret. Reads wait for what isn't on disk yet
/// and move the Download's connections there.
/// </summary>
public static class PlaybackEndpoints
{
    /// <summary>How long a read waits for a just-started Download to know its Tracks.</summary>
    static readonly TimeSpan TrackWait = TimeSpan.FromSeconds(30);
    const int Chunk = 64 * 1024;
    static readonly FileExtensionContentTypeProvider Types = new();

    public static IServiceCollection AddPlayback(this IServiceCollection services)
    {
        services.AddSingleton<IPlayerLauncher, VlcLauncher>();
        services.AddSingleton<PlaybackTracker>();
        return services;
    }

    public static IEndpointRouteBuilder MapPlaybackEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapMethods("/play/{key}/{id:long}/{**rest}", ["GET", "HEAD"],
            (string key, long id, string? rest, HttpContext ctx, DownloadScheduler s) => ServeAsync(key, id, rest ?? "", ctx, s));

        app.MapPut("/api/downloads/{id:long}/watched", (long id, bool watched, DateTimeOffset? expected,
            DownloadScheduler s, PlaybackTracker tracker) =>
        {
            if (s.Get(id) is not { } d) return Results.NotFound(new { error = "not_found", message = $"No Download {id}" });
            if (watched && !d.CanPlay)
                return Results.Conflict(new { error = "not_playable", message = "Choose a playable download." });
            if (!tracker.Mark(id, watched ? DateTimeOffset.UtcNow : null, expected) && expected.HasValue)
                return Results.Conflict(new { error = "changed", message = "Watched status already changed. Undo skipped." });
            return Results.NoContent();
        });

        // Play opens a finished file directly. Otherwise start/resume it and use its Playback Link.
        // 200 {playUrl}; VLC missing → 422 vlc_not_found (with playUrl); can't be played before it is done → 409.
        app.MapPost("/api/downloads/{id:long}/play", async (long id, HttpContext ctx, DownloadScheduler s,
            IPlayerLauncher player, PlaybackTracker tracker, bool restart = false) =>
        {
            if (s.Get(id) is not { } d) return Results.NotFound(new { error = "not_found", message = $"No Download {id}" });
            if (!d.CanPlay)
                return Results.Conflict(new { error = "not_playable", message = "This Download is not a video or audio file" });
            if (s.StartForPlay(id)?.State is DownloadState.Paused or DownloadState.Failed or DownloadState.Waiting)
                return Results.Conflict(new { error = "queue_full", message = "All download slots are busy. Pause a download or increase the limit in Settings to play now." });
            var ready = await WaitPlayableAsync(s, id, ctx.RequestAborted);
            if (ready?.PlayUrl is not { } path)
                return Results.Conflict(new
                {
                    error = "not_playable_yet",
                    message = "This video can be watched once it is downloaded (its site sends it in a way the App can't read while downloading)",
                });
            var origin = Origin(ctx);
            var url = origin + path;
            var finished = ready.State == DownloadState.Done;
            var slave = !finished && s.PlaybackOf(id) is { } p
                ? PlaybackLinks.SlavePath(s.PlayKey(id), id, p.Tracks) is { } sp ? origin + sp : null
                : null;
            var exe = player.Find();
            if (exe is null)
                return Results.UnprocessableEntity(new
                {
                    error = "vlc_not_found",
                    message = "VLC was not found. Install it, or set where it is in Settings. You can also copy the link into another player.",
                    playUrl = url,
                });
            DateTimeOffset? markedWatchedAt;
            try
            {
                markedWatchedAt = tracker.Launch(player, exe, ready, finished ? ready.FilePath! : url,
                    slave, finished ? null : ready.Title, restart);
            }
            catch (Exception e)
            {
                return Results.Json(new { error = "play_failed", message = $"Could not start VLC: {e.Message}", playUrl = url },
                    statusCode: StatusCodes.Status500InternalServerError);
            }
            // Return the exact mark this Play wrote, even if another tab has changed it since.
            return Results.Ok(new { playUrl = url, slaveUrl = slave, markedWatchedAt, download = s.Get(id) });
        });
        return app;
    }

    /// <summary>The App's own address for a player on this computer (always 127.0.0.1: the App listens only there).</summary>
    static string Origin(HttpContext ctx)
    {
        var port = ctx.Connection.LocalPort != 0 ? ctx.Connection.LocalPort : ctx.Request.Host.Port;
        return port is > 0 ? $"http://127.0.0.1:{port}" : "http://127.0.0.1";
    }

    /// <summary>Waits until the Download can be read (Tracks known, or Done); null when it stops or never gets there.</summary>
    static async Task<Download?> WaitPlayableAsync(DownloadScheduler s, long id, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + TrackWait;
        while (true)
        {
            var d = s.Get(id);
            if (d is null) return null;
            if (d.Playable) return d;
            if (d.State is not (DownloadState.Downloading or DownloadState.Waiting) || DateTime.UtcNow > deadline) return null;
            await Task.Delay(100, ct);
        }
    }

    static bool KeyMatches(DownloadScheduler s, string key, long id) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(key), Encoding.ASCII.GetBytes(s.PlayKey(id)));

    static async Task ServeAsync(string key, long id, string rest, HttpContext ctx, DownloadScheduler s)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        if (!KeyMatches(s, key, id) || s.Get(id) is null) { ctx.Response.StatusCode = 404; return; }
        using var reading = s.OpenPlayback(id); // a finished stream's work files stay while a player reads them

        if (rest == "file" || rest.StartsWith("file/", StringComparison.Ordinal))
        {
            await ServeMainFileAsync(id, ctx, s);
            return;
        }
        if (TrackFile(rest) is { } n)
        {
            await ServeTrackFileAsync(id, n, ctx, s);
            return;
        }
        if (await HlsServer.TryServeAsync(id, rest, ctx, s)) return;
        ctx.Response.StatusCode = 404;
    }

    /// <summary>"t1.m4a" → 1 (a plain-file Track); else null.</summary>
    static int? TrackFile(string rest)
    {
        if (rest.Length < 2 || rest[0] != 't' || rest.Contains('/')) return null;
        var dot = rest.IndexOf('.');
        if (dot < 2 || rest.EndsWith(".m3u8", StringComparison.Ordinal)) return null;
        return int.TryParse(rest.AsSpan(1, dot - 1), out var n) && n >= 0 ? n : null;
    }

    /// <summary>The whole Download as one file: the finished file when Done, else its one plain-file Track as it downloads.</summary>
    static async Task ServeMainFileAsync(long id, HttpContext ctx, DownloadScheduler s)
    {
        var deadline = DateTime.UtcNow + TrackWait;
        while (true)
        {
            if (s.PlaybackOf(id) is not { } p) { ctx.Response.StatusCode = 404; return; }
            var d = p.Download;
            if (d.State == DownloadState.Done)
            {
                if (d.FilePath is null || !File.Exists(d.FilePath)) { ctx.Response.StatusCode = 404; return; }
                await ServeFinishedAsync(d.FilePath, ctx);
                return;
            }
            if (p.Tracks is [FileTrack track])
            {
                await ServeLiveAsync(id, track, ctx, s);
                return;
            }
            if (p.Tracks.Count > 0 || d.State is not (DownloadState.Downloading or DownloadState.Waiting) || DateTime.UtcNow > deadline)
            {
                ctx.Response.StatusCode = StatusCodes.Status409Conflict; // not one plain file, or not running
                return;
            }
            await Task.Delay(100, ctx.RequestAborted);
        }
    }

    /// <summary>One plain-file Track of a video in two (picture, sound), while it downloads.</summary>
    static async Task ServeTrackFileAsync(long id, int n, HttpContext ctx, DownloadScheduler s)
    {
        if (s.PlaybackOf(id) is not { } p || n >= p.Tracks.Count || p.Tracks[n] is not FileTrack track)
        {
            ctx.Response.StatusCode = 404;
            return;
        }
        await ServeLiveAsync(id, track, ctx, s);
    }

    static Task ServeFinishedAsync(string path, HttpContext ctx)
    {
        var type = Types.TryGetContentType(path, out var t) ? t : "application/octet-stream";
        return Results.File(path, type, enableRangeProcessing: true).ExecuteAsync(ctx);
    }

    /// <summary>
    /// A file still being written: answers the whole size (ranges too), and sends the bytes as they arrive on disk.
    /// Each missing byte moves the Track's Play Position there first, so the connections fetch what is being watched.
    /// </summary>
    static async Task ServeLiveAsync(long id, FileTrack track, HttpContext ctx, DownloadScheduler s)
    {
        var size = track.Size;
        var (from, to, partial) = ParseRange(ctx.Request.Headers.Range.ToString(), size);
        ctx.Response.Headers.AcceptRanges = "bytes";
        ctx.Response.ContentType = Types.TryGetContentType("x" + track.Extension, out var t) ? t : "application/octet-stream";
        if (from < 0)
        {
            ctx.Response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
            ctx.Response.Headers.ContentRange = $"bytes */{size}";
            return;
        }
        ctx.Response.StatusCode = partial ? StatusCodes.Status206PartialContent : StatusCodes.Status200OK;
        if (partial) ctx.Response.Headers.ContentRange = $"bytes {from}-{to}/{size}";
        ctx.Response.ContentLength = to - from + 1;
        if (HttpMethods.IsHead(ctx.Request.Method) || size == 0) return;

        var ct = ctx.RequestAborted;
        await using var file = OpenShared(track.Path);
        if (file is null) { ctx.Abort(); return; }
        var buffer = new byte[Chunk];
        var pos = from;
        track.MoveTo(pos);
        while (pos <= to)
        {
            var available = track.Available(pos);
            if (available <= 0)
            {
                track.MoveTo(pos);
                // Stopped (paused, failed, deleted) while the player waits: end this answer, the player asks again.
                if (!StillServed(s, id, track)) { ctx.Abort(); return; }
                await track.Changed.WaitAsync(TimeSpan.FromSeconds(1), ct);
                continue;
            }
            var n = (int)Math.Min(Math.Min(available, Chunk), to - pos + 1);
            file.Position = pos;
            var read = await file.ReadAsync(buffer.AsMemory(0, n), ct);
            if (read <= 0) { ctx.Abort(); return; }
            await ctx.Response.Body.WriteAsync(buffer.AsMemory(0, read), ct);
            pos += read;
            track.MoveTo(pos); // the Play Position follows the player
        }
    }

    /// <summary>True while what a player waits for can still arrive: the Download runs with this Track, or it is Done.</summary>
    internal static bool StillServed(DownloadScheduler s, long id, PlaybackTrack track) =>
        s.PlaybackOf(id) is { } p
        && (p.Download.State == DownloadState.Done || (p.Download.State == DownloadState.Downloading && p.Tracks.Contains(track)));

    /// <summary>Opens a file that the engine keeps writing and later renames (all sharing allowed). Null if gone.</summary>
    internal static FileStream? OpenShared(string path)
    {
        foreach (var candidate in new[] { path, path.EndsWith(".part", StringComparison.Ordinal) ? path[..^5] : null })
        {
            if (candidate is null) continue;
            try
            {
                // No read buffer: bytes written after a read must be seen by the next one.
                return new FileStream(candidate, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 0, FileOptions.Asynchronous);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { /* renamed: try the final name */ }
        }
        return null;
    }

    /// <summary>One byte range of a Range header (bytes=a-b, a-, -n) within <paramref name="size"/>; (-1, -1, true) when it can't be met.</summary>
    public static (long From, long To, bool Partial) ParseRange(string header, long size)
    {
        if (string.IsNullOrWhiteSpace(header) || !header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) || header.Contains(','))
            return (0, size - 1, false);
        var spec = header[6..].Trim();
        var dash = spec.IndexOf('-');
        if (dash < 0) return (0, size - 1, false);
        var a = spec[..dash].Trim();
        var b = spec[(dash + 1)..].Trim();
        if (a.Length == 0)
        {
            if (!long.TryParse(b, out var suffix) || suffix <= 0 || size == 0) return (-1, -1, true);
            return (Math.Max(0, size - suffix), size - 1, true);
        }
        if (!long.TryParse(a, out var from) || from < 0) return (0, size - 1, false);
        if (from >= size) return (-1, -1, true);
        var to = b.Length == 0 ? size - 1 : long.TryParse(b, out var end) && end >= from ? Math.Min(end, size - 1) : -1;
        return to < 0 ? (0, size - 1, false) : (from, to, true);
    }
}
