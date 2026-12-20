using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DownloadManager.App.Downloads;
using DownloadManager.App.Settings;

namespace DownloadManager.App.Playback;

// Each launch gets a private VLC instance. Only the latest launch for a download may write progress.
internal sealed class PlaybackTracker(DownloadStore store, AppSettings settings, IHostApplicationLifetime lifetime,
    ILogger<PlaybackTracker> log)
{
    readonly Lock gate = new();
    readonly Dictionary<long, CancellationTokenSource> sessions = [];

    internal bool Mark(long id, DateTimeOffset? stamp, DateTimeOffset? expected = null)
    {
        lock (gate)
        {
            if (!store.SetWatched(id, stamp, expected)) return false;
            sessions.GetValueOrDefault(id)?.Cancel();
            return true;
        }
    }

    internal DateTimeOffset? Launch(IPlayerLauncher player, string exe, Download row, string source,
        string? slave, string? title, bool restart)
    {
        lock (gate)
        {
            var id = row.Id;
            var current = store.Get(id) ?? throw new InvalidOperationException("Download removed.");
            if (!settings.TrackPlayback)
            {
                using var launched = player.Open(exe, source, slave, title, restart ? ["--qt-continue=0"] : []);
                sessions.GetValueOrDefault(id)?.Cancel();
                var now = DateTimeOffset.UtcNow;
                return settings.MarkWatchedOnPlay && store.SetWatched(id, now) ? now : null;
            }

            // Replaying a watched video preserves its mark. Start over explicitly resets it.
            if (current.WatchedAt != null && !restart)
            {
                using var replay = player.Open(exe, source, slave, title, ["--qt-continue=0"]);
                sessions.GetValueOrDefault(id)?.Cancel();
                return null;
            }
            var start = restart ? 0 : Math.Max(0, current.ResumeSeconds - settings.ResumeRewindSeconds);
            var channel = new VlcChannel();
            var process = player.Open(exe, source, slave, title, channel.Options(start));
            sessions.GetValueOrDefault(id)?.Cancel();
            if (restart) store.SetWatched(id, null);
            if (process is null) return null;
            var session = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
            sessions[id] = session;
            _ = MonitorAsync(id, source, process, channel, session);
            return null;
        }
    }

    internal bool Sample(long id, int seconds, int length)
    {
        if (seconds < 0 || length < 0) return false;
        if (length > 0 && seconds >= length * 0.95)
        {
            if (settings.MarkWatchedOnPlay) store.SetWatched(id, DateTimeOffset.UtcNow);
            else store.SavePosition(id, 0, 0);
            return true;
        }
        store.SavePosition(id, seconds, seconds == 0 ? 0 : length);
        return false;
    }

    async Task MonitorAsync(long id, string source, Process process, VlcChannel channel, CancellationTokenSource session)
    {
        var token = session.Token;
        try
        {
            using var client = channel.Client();
            int? item = null;
            const int pollMs = 5000;
            int delayMs = pollMs;
            int failures = 0;
            var completed = false;
            (int, int)? last = null;
            while (!token.IsCancellationRequested && !process.HasExited && settings.TrackPlayback)
            {
                await Task.Delay(item == null ? 500 : delayMs, token);
                delayMs = pollMs;
                if (process.HasExited) break;
                try
                {
                    var status = await client.GetFromJsonAsync<JsonElement>("status.json", token);
                    if (status.GetProperty("state").GetString() is not ("playing" or "paused"))
                    {
                        if (item != null || ++failures >= 60) break;
                        continue;
                    }
                    var playing = status.GetProperty("currentplid").GetInt32();
                    if (item == null)
                    {
                        var playlist = await client.GetFromJsonAsync<JsonElement>("playlist.json", token);
                        if (!VlcChannel.Matches(playlist, playing, source)) break;
                        item = playing;
                    }
                    if (playing != item) break;
                    failures = 0;
                    var seconds = status.GetProperty("time").GetInt32();
                    var length = status.GetProperty("length").GetInt32();
                    if (last == (seconds, length)) continue;
                    // A short clip can finish between polls. Check once inside its last 5%.
                    var remaining = length - seconds;
                    if (remaining is > 0 and <= 5 && seconds < length * 0.95 && status.GetProperty("state").GetString() == "playing")
                        delayMs = Math.Max(500, remaining * 1000 - 1000);
                    // A seek back after the credits belongs to this session. Manual changes cancel it.
                    lock (gate)
                    {
                        if (token.IsCancellationRequested || !settings.TrackPlayback) break;
                        if (completed)
                        {
                            if (seconds <= 0 || length <= 0 || seconds >= length * 0.95) continue;
                            store.SetWatched(id, null);
                        }
                        completed = Sample(id, seconds, length);
                        last = (seconds, length);
                    }
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
                {
                    if (++failures >= 20) break;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) { log.LogWarning("Playback tracking stopped for {Id}: {Reason}", id, e.GetType().Name); }
        finally
        {
            lock (gate)
                if (sessions.GetValueOrDefault(id) == session) sessions.Remove(id);
            session.Dispose();
            process.Dispose(); // VLC continues independently.
        }
    }
}

internal sealed class VlcChannel
{
    readonly string password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    readonly int port;

    public VlcChannel()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        port = ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public string[] Options(int start) =>
        ["--no-one-instance", "--qt-continue=0", "--extraintf=http", "--http-host=127.0.0.1",
         $"--http-port={port}", $"--http-password={password}", $"--start-time={start}"];

    public HttpClient Client()
    {
        var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}/requests/"),
            Timeout = TimeSpan.FromSeconds(2)
        };
        client.DefaultRequestHeaders.Authorization = new("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes(":" + password)));
        return client;
    }

    internal static bool Matches(JsonElement node, int id, string source)
    {
        if (node.TryGetProperty("children", out var children))
            return children.EnumerateArray().Any(child => Matches(child, id, source));
        if (!node.TryGetProperty("id", out var key) || key.ToString() != id.ToString()
            || !node.TryGetProperty("uri", out var address) || !Uri.TryCreate(address.GetString(), UriKind.Absolute, out var uri))
            return false;
        if (!uri.IsFile) return uri.AbsoluteUri == new Uri(source).AbsoluteUri;
        return string.Equals(uri.LocalPath, source, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }
}
