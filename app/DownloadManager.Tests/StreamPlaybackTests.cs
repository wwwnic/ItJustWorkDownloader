using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DownloadManager.App.Downloads;
using DownloadManager.Tests.Support;
using FakeYtDlp;
using Microsoft.Extensions.DependencyInjection;
using static DownloadManager.Tests.FileDownloadTests;

namespace DownloadManager.Tests;

/// <summary>Watching a stream while the App fetches it (watch-while-downloading 04): local HLS for VLC.</summary>
public class StreamPlaybackTests
{
    static string? FindOnPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(dir => Path.Combine(dir, OperatingSystem.IsWindows() ? name + ".exe" : name)).FirstOrDefault(File.Exists);

    static readonly string? Ffmpeg = FindOnPath("ffmpeg");

    /// <summary>The same media as <see cref="StreamTests"/> (8 one-second pieces), made with ffmpeg once.</summary>
    static readonly Lazy<string> Media = new(() =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "dm-tests", "stream-play-media-" + Environment.ProcessId);
        foreach (var sub in new[] { "ts", "fm", "vts", "ats" }) Directory.CreateDirectory(Path.Combine(dir, sub));
        void Run(params string[] args)
        {
            var psi = new System.Diagnostics.ProcessStartInfo(Ffmpeg!) { RedirectStandardError = true };
            foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-y" }.Concat(args)) psi.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(psi)!;
            p.StandardError.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0) throw new InvalidOperationException("ffmpeg failed");
        }
        var src = Path.Combine(dir, "src.mp4");
        Run("-f", "lavfi", "-i", "testsrc=size=160x120:rate=10", "-f", "lavfi", "-i", "sine=f=440", "-t", "8",
            "-c:v", "libx264", "-g", "10", "-c:a", "aac", "-f", "mp4", src);
        // "/" before index.m3u8: ffmpeg looks for it to put init.mp4 beside the playlist (with only "\" it goes to the current folder).
        string[] Hls(string sub, params string[] extra) =>
            ["-i", src, .. extra, "-f", "hls", "-hls_time", "1", "-hls_playlist_type", "vod",
             "-hls_segment_filename", Path.Combine(dir, sub, sub == "fm" ? "s%03d.m4s" : "s%03d.ts"), $"{dir}/{sub}/index.m3u8"];
        Run(Hls("ts", "-c", "copy"));
        Run(Hls("fm", "-c", "copy", "-hls_segment_type", "fmp4", "-hls_fmp4_init_filename", "init.mp4"));
        Run(Hls("vts", "-an", "-c", "copy"));
        Run(Hls("ats", "-vn", "-c", "copy"));
        Run("-i", src, "-an", "-c", "copy", "-f", "mp4", Path.Combine(dir, "v.mp4"));
        return dir;
    });

    static string ServeDir(FileServer server, string prefix, string sub, long? bytesPerSecond = null)
    {
        foreach (var f in Directory.GetFiles(Path.Combine(Media.Value, sub)))
        {
            var name = Path.GetFileName(f);
            server.Serve($"{prefix}/{name}", new ServedFile
            {
                Content = File.ReadAllBytes(f),
                BytesPerSecond = name.EndsWith(".m3u8") ? null : bytesPerSecond,
            });
        }
        return $"{server.BaseUrl}{prefix}/index.m3u8";
    }

    static JsonObject Hls(string url, string vcodec = "avc1", string acodec = "mp4a") => new()
    {
        ["format_id"] = "h", ["protocol"] = "m3u8_native", ["url"] = url, ["ext"] = "mp4", ["vcodec"] = vcodec, ["acodec"] = acodec,
    };

    static (AppFactory App, HttpClient Client) NewApp(int connections = 1, TimeSpan? keep = null)
    {
        var app = new AppFactory(s => { s["FfmpegPath"] = Ffmpeg; s["StreamConnections"] = connections; });
        app.Services.GetRequiredService<DownloadScheduler>().PlaybackKeep = keep ?? TimeSpan.FromMinutes(5);
        return (app, app.CreateAuthedClient());
    }

    static async Task<long> Create(HttpClient client, JsonObject resolved, string title)
    {
        var url = YtDlpFake.UniqueUrl("watch");
        YtDlpFake.Register(url, new FakeScenario { Resolved = resolved });
        var response = await client.PostAsJsonAsync("/api/downloads", new { mediaUrl = url, formatId = "best", title });
        response.EnsureSuccessStatusCode();
        return Id((await response.Content.ReadFromJsonAsync<JsonObject>())!);
    }

    static async Task<string> Text(HttpClient player, string url)
    {
        using var r = await player.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("application/vnd.apple.mpegurl", r.Content.Headers.ContentType?.MediaType);
        return await r.Content.ReadAsStringAsync();
    }

    static string Sibling(string url, string name) => url[..(url.LastIndexOf('/') + 1)] + name;

    [Fact]
    public async Task Hls_stream_plays_while_downloading_and_a_jump_moves_the_connections()
    {
        if (Ffmpeg is null) return;
        await using var server = new FileServer();
        var source = ServeDir(server, "/w", "ts", bytesPerSecond: 6_000);
        var (app, client) = NewApp();
        using var _ = app;
        using var __ = client;
        var id = await Create(client, Hls(source), "Watch me");

        var playing = await WaitFor(client, id, d => (bool?)d["playable"] == true, "playable");
        var index = (string)playing["playUrl"]!;
        Assert.EndsWith("/index.m3u8", index);
        using var player = app.CreateClient();
        var playlist = await Text(player, index);
        Assert.Contains("#EXT-X-PLAYLIST-TYPE:VOD", playlist);
        Assert.Contains("#EXT-X-ENDLIST", playlist);
        Assert.Equal(8, playlist.Split('\n').Count(l => l.StartsWith("#EXTINF:")));
        Assert.Contains("t0/0.ts", playlist);

        // The player jumps to the last second: that Fragment comes next, not the ones in between.
        var started = Enumerable.Range(0, 8).Where(i => server.Requests($"/w/s{i:D3}.ts").Count > 0).ToList();
        var last = await player.GetByteArrayAsync(Sibling(index, "t0/7.ts"));
        Assert.Equal(File.ReadAllBytes(Path.Combine(Media.Value, "ts", "s007.ts")), last);
        var fetchedBeforeLast = Enumerable.Range(0, 7).Count(i => server.Requests($"/w/s{i:D3}.ts").Count > 0);
        Assert.InRange(fetchedBeforeLast, started.Count(i => i < 7), started.Count(i => i < 7) + 1);

        var done = await WaitFor(client, id, d => State(d) is "Done" or "Failed", "settled", seconds: 60);
        Assert.Equal("Done", State(done));
        // A player still on the stream link reads to the end after it finished.
        Assert.Equal(File.ReadAllBytes(Path.Combine(Media.Value, "ts", "s003.ts")), await player.GetByteArrayAsync(Sibling(index, "t0/3.ts")));
        Assert.EndsWith("/file/Watch%20me.mp4", (string)done["playUrl"]!);
    }

    [Fact]
    public async Task Separate_hls_sound_is_an_audio_rendition_of_the_master_playlist()
    {
        if (Ffmpeg is null) return;
        await using var server = new FileServer();
        var v = ServeDir(server, "/v", "vts", bytesPerSecond: 20_000);
        var a = ServeDir(server, "/a", "ats", bytesPerSecond: 20_000);
        var (app, client) = NewApp(connections: 2);
        using var _ = app;
        using var __ = client;
        var id = await Create(client, new JsonObject
        {
            ["requested_formats"] = new JsonArray(Hls(v, acodec: "none"), Hls(a, vcodec: "none")),
        }, "Two tracks");

        var index = (string)(await WaitFor(client, id, d => (bool?)d["playable"] == true, "playable"))["playUrl"]!;
        using var player = app.CreateClient();
        var master = await Text(player, index);
        Assert.Contains("#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"sound\",NAME=\"Sound\",DEFAULT=YES,AUTOSELECT=YES,URI=\"t1.m3u8\"", master);
        Assert.Contains("AUDIO=\"sound\"", master);
        Assert.Contains("\nt0.m3u8", master);
        Assert.Contains("t1/0.ts", await Text(player, Sibling(index, "t1.m3u8")));
        Assert.Equal(File.ReadAllBytes(Path.Combine(Media.Value, "ats", "s002.ts")), await player.GetByteArrayAsync(Sibling(index, "t1/2.ts")));
        Assert.Equal(File.ReadAllBytes(Path.Combine(Media.Value, "vts", "s002.ts")), await player.GetByteArrayAsync(Sibling(index, "t0/2.ts")));
    }

    [Fact]
    public async Task Fmp4_stream_lists_its_init_segment()
    {
        if (Ffmpeg is null) return;
        await using var server = new FileServer();
        var source = ServeDir(server, "/f", "fm", bytesPerSecond: 20_000);
        var (app, client) = NewApp();
        using var _ = app;
        using var __ = client;
        var id = await Create(client, Hls(source), "Fmp4 watch");

        var index = (string)(await WaitFor(client, id, d => (bool?)d["playable"] == true, "playable"))["playUrl"]!;
        using var player = app.CreateClient();
        var playlist = await Text(player, index);
        Assert.Contains("#EXT-X-VERSION:7", playlist);
        Assert.Contains("#EXT-X-MAP:URI=\"t0/init.mp4\"", playlist);
        Assert.Contains("t0/0.m4s", playlist);
        Assert.Equal(File.ReadAllBytes(Path.Combine(Media.Value, "fm", "init.mp4")), await player.GetByteArrayAsync(Sibling(index, "t0/init.mp4")));
        Assert.Equal(File.ReadAllBytes(Path.Combine(Media.Value, "fm", "s001.m4s")), await player.GetByteArrayAsync(Sibling(index, "t0/1.m4s")));
    }

    [Fact]
    public async Task A_paused_stream_answers_missing_fragments_at_once_and_keeps_what_is_on_disk()
    {
        if (Ffmpeg is null) return;
        await using var server = new FileServer();
        var source = ServeDir(server, "/p", "ts", bytesPerSecond: 4_000);
        var (app, client) = NewApp();
        using var _ = app;
        using var __ = client;
        var id = await Create(client, Hls(source), "Paused watch");
        var index = (string)(await WaitFor(client, id, d => (bool?)d["playable"] == true, "playable"))["playUrl"]!;
        await WaitFor(client, id, d => d["buffered"] is JsonArray { Count: > 0 } b && (double)b[0]![1]! > 0, "first Fragment on disk");

        Assert.True((await client.PostAsync($"/api/downloads/{id}/pause", null)).IsSuccessStatusCode);
        await WaitFor(client, id, d => State(d) == "Paused", "paused");
        using var player = app.CreateClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync(Sibling(index, "t0/6.ts"), cts.Token)).StatusCode);
        Assert.Equal(File.ReadAllBytes(Path.Combine(Media.Value, "ts", "s000.ts")), await player.GetByteArrayAsync(Sibling(index, "t0/0.ts")));
    }

    [Fact]
    public async Task Picture_file_with_hls_sound_opens_in_vlc_with_the_sound_beside_it()
    {
        if (Ffmpeg is null) return;
        await using var server = new FileServer();
        var video = File.ReadAllBytes(Path.Combine(Media.Value, "v.mp4"));
        var videoUrl = server.Serve("/pv.mp4", new ServedFile { Content = video, BytesPerSecond = 20_000 });
        var a = ServeDir(server, "/pa", "ats", bytesPerSecond: 20_000);
        var (app, client) = NewApp(connections: 2);
        using var _ = app;
        using var __ = client;
        var id = await Create(client, new JsonObject
        {
            ["requested_formats"] = new JsonArray(
                new JsonObject { ["format_id"] = "v", ["protocol"] = "https", ["url"] = videoUrl, ["ext"] = "mp4", ["vcodec"] = "avc1", ["acodec"] = "none" },
                Hls(a, vcodec: "none")),
        }, "Mixed");
        await WaitFor(client, id, d => (bool?)d["playable"] == true, "playable");

        var response = await client.PostAsync($"/api/downloads/{id}/play", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var opened = Assert.Single(app.Player.Opened);
        Assert.EndsWith("/t0.mp4", opened.Url);
        Assert.EndsWith("/t1.m3u8", opened.Slave);
    }

    [Fact]
    public async Task A_finished_streams_work_files_go_once_no_player_reads_them()
    {
        if (Ffmpeg is null) return;
        await using var server = new FileServer();
        var source = ServeDir(server, "/k", "ts");
        var (app, client) = NewApp(keep: TimeSpan.FromSeconds(2));
        using var _ = app;
        using var __ = client;
        var id = await Create(client, Hls(source), "Kept");
        var parts = Path.Combine(app.DownloadFolder, "Kept.parts");

        var done = await WaitFor(client, id, d => State(d) is "Done" or "Failed", "settled");
        Assert.Equal("Done", State(done));
        Assert.True(Directory.Exists(parts)); // a player may still read the stream

        for (int i = 0; i < 100 && Directory.Exists(parts); i++) await Task.Delay(50);
        Assert.False(Directory.Exists(parts));
    }

    [Fact]
    public async Task A_finished_streams_work_files_stay_while_a_player_request_is_open()
    {
        if (Ffmpeg is null) return;
        await using var server = new FileServer();
        var source = ServeDir(server, "/open", "ts");
        var (app, client) = NewApp(keep: TimeSpan.FromMilliseconds(300));
        using var _ = app;
        using var __ = client;
        var scheduler = app.Services.GetRequiredService<DownloadScheduler>();
        var id = await Create(client, Hls(source), "Open");
        var parts = Path.Combine(app.DownloadFolder, "Open.parts");
        var reading = scheduler.OpenPlayback(id); // e.g. VLC reading a plain track over one long request

        var done = await WaitFor(client, id, d => State(d) is "Done" or "Failed", "settled");
        Assert.Equal("Done", State(done));
        await Task.Delay(1500);
        Assert.True(Directory.Exists(parts)); // well past the keep time, but still open

        reading.Dispose();
        for (int i = 0; i < 100 && Directory.Exists(parts); i++) await Task.Delay(50);
        Assert.False(Directory.Exists(parts));
    }

    [Fact]
    public void A_paused_player_has_hours_before_a_finished_streams_work_files_go()
    {
        using var app = new AppFactory();
        Assert.True(app.Services.GetRequiredService<DownloadScheduler>().PlaybackKeep >= TimeSpan.FromHours(1));
    }

    [Fact]
    public async Task Work_files_of_finished_streams_are_removed_at_app_start()
    {
        if (Ffmpeg is null) return;
        await using var server = new FileServer();
        var source = ServeDir(server, "/s", "ts");
        var root = Path.Combine(Path.GetTempPath(), "dm-tests", Guid.NewGuid().ToString("N"));
        try
        {
            string parts;
            using (var app = new AppFactory(s => { s["FfmpegPath"] = Ffmpeg; }, rootDir: root))
            {
                app.Services.GetRequiredService<DownloadScheduler>().PlaybackKeep = TimeSpan.FromHours(1);
                using var client = app.CreateAuthedClient();
                var id = await Create(client, Hls(source), "Restarted");
                Assert.Equal("Done", State(await WaitFor(client, id, d => State(d) is "Done" or "Failed", "settled")));
                parts = Path.Combine(app.DownloadFolder, "Restarted.parts");
                Assert.True(Directory.Exists(parts));
            }
            Assert.True(Directory.Exists(parts)); // an App stop leaves them

            using var again = new AppFactory(writeSettings: false, rootDir: root);
            _ = again.Services;
            Assert.False(Directory.Exists(parts));
            Assert.True(File.Exists(Path.Combine(again.DownloadFolder, "Restarted.mp4")));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}
