using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DownloadManager.App.Downloads;
using DownloadManager.App.Engine;
using DownloadManager.Tests.Support;
using FakeYtDlp;
using Microsoft.Extensions.DependencyInjection;

namespace DownloadManager.Tests;

/// <summary>
/// Videos from hosting-site players: the player's headers reach yt-dlp (host-players 01), MPEG-TS / FLV results
/// are remuxed into MP4 or MKV (host-players 02).
/// </summary>
public class HostPlayerTests
{
    const string Referrer = "https://player.example/e/abc123";
    const string Origin = "https://player.example";
    const string UserAgent = "Mozilla/5.0 (Windows NT 10.0) Chrome/160.0.0.0";
    const string Cookies = "session=xyz; lang=fr";

    static readonly object Headers = new { referrer = Referrer, origin = Origin, userAgent = UserAgent, cookies = Cookies };

    static FakeScenario Info() => new()
    {
        Info = JsonNode.Parse("""{"title":"index","formats":[{"format_id":"0","ext":"mp4","height":720}]}""")!.AsObject(),
    };

    static FakeScenario Success(string ext = "mp4", string? contentFrom = null) => new()
    {
        Download = new FakeDownload { Ext = ext, TotalBytes = 1000, ProgressSteps = 2, StepDelayMs = 1, ContentFrom = contentFrom },
    };

    static FakeScenario Hang() => new()
    {
        Download = new FakeDownload { TotalBytes = 1000, ProgressSteps = 4, StepDelayMs = 1, End = FakeEnd.Hang },
    };

    static string? Flag(string[] argv, string flag)
    {
        var i = Array.IndexOf(argv, flag);
        return i >= 0 && i + 1 < argv.Length ? argv[i + 1] : null;
    }

    static void AssertPlayerHeaders(string[] argv)
    {
        Assert.Equal(Referrer, Flag(argv, "--referer"));
        Assert.Equal(UserAgent, Flag(argv, "--user-agent"));
        Assert.Equal("Origin:" + Origin, Flag(argv, "--add-headers"));
        var cookieFile = Flag(argv, "--cookies");
        Assert.NotNull(cookieFile);
        Assert.False(File.Exists(cookieFile), "cookie file left behind");
        Assert.DoesNotContain(argv, a => a.Contains("session=xyz")); // never on the command line
        Assert.Equal(argv.Length - 1, Array.IndexOf(argv, "--") + 1); // URL still last, after --
    }

    static void AssertNoHeaders(string[] argv)
    {
        foreach (var flag in new[] { "--referer", "--user-agent", "--add-headers", "--cookies" })
            Assert.DoesNotContain(flag, argv);
    }

    static async Task<JsonObject> Create(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/downloads", body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    static object MediaBody(string media, string title = "Player video") =>
        new { mediaUrl = media, formatId = "0", title, referrer = Referrer, origin = Origin, userAgent = UserAgent, cookies = Cookies };

    static async Task<JsonObject> Get(HttpClient client, long id) =>
        (await client.GetFromJsonAsync<JsonArray>("/api/downloads"))!.Single(x => (long)x!["id"]! == id)!.AsObject();

    static async Task<JsonObject> WaitFor(HttpClient client, long id, Func<JsonObject, bool> until, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var d = await Get(client, id);
            if (until(d)) return d;
            if (DateTime.UtcNow > deadline) Assert.Fail($"Download {id} never {what}: {d.ToJsonString()}");
            await Task.Delay(30);
        }
    }

    static Task<JsonObject> WaitForState(HttpClient client, long id, string state) =>
        WaitFor(client, id, d => (string)d["state"]! == state, "became " + state);

    static long Id(JsonObject d) => (long)d["id"]!;

    // ---- 01: headers ----

    [Fact]
    public async Task List_formats_tries_the_page_bare_then_the_media_url_with_the_player_headers()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var page = YtDlpFake.UniqueUrl("page"); // no scenario: unsupported, like a page embedding a hosting site's player
        // DASH goes straight to the scripted tool, with no real network probe of the example host.
        var media = "https://cdn.example/dash/" + Guid.NewGuid().ToString("N") + "/manifest.mpd";
        YtDlpFake.Register(media, Info());

        var response = await client.PostAsJsonAsync("/api/formats",
            new { pageUrl = page, mediaUrl = media, referrer = Referrer, origin = Origin, userAgent = UserAgent, cookies = Cookies });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("media", (string)(await response.Content.ReadFromJsonAsync<JsonObject>())!["source"]!);
        AssertNoHeaders(YtDlpFake.Calls(page).Single());
        AssertPlayerHeaders(YtDlpFake.Calls(media).Single());
        var cookieFile = YtDlpFake.CookieFiles(media);
        Assert.Contains("cdn.example\tFALSE\t/\tTRUE\t0\tsession\txyz", cookieFile); // scoped to the media host, Secure on https
        Assert.Contains("cdn.example\tFALSE\t/\tTRUE\t0\tlang\tfr", cookieFile);
    }

    [Fact]
    public async Task List_formats_without_headers_runs_yt_dlp_as_before()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var media = YtDlpFake.UniqueUrl("media.m3u8");
        YtDlpFake.Register(media, Info());

        var response = await client.PostAsJsonAsync("/api/formats", new { mediaUrl = media });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertNoHeaders(YtDlpFake.Calls(media).Single());
    }

    [Fact]
    public async Task Download_from_the_media_url_uses_the_player_headers_and_forgets_the_cookies_when_done()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var media = YtDlpFake.UniqueUrl("media.m3u8");
        YtDlpFake.Register(media, Success());

        var created = await Create(client, MediaBody(media));
        var done = await WaitForState(client, Id(created), "Done");

        AssertPlayerHeaders(YtDlpFake.Calls(media).Single());
        Assert.Contains("\tsession\txyz", YtDlpFake.CookieFiles(media));
        Assert.Null(done["cookies"]); // never in the API
        var stored = app.Services.GetRequiredService<DownloadStore>().Get(Id(created))!;
        Assert.Null(stored.Cookies);
        Assert.Equal(Referrer, stored.Referrer);
        Assert.Equal(Origin, stored.Origin);
    }

    [Fact]
    public async Task Download_from_the_page_url_ignores_player_headers()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var page = YtDlpFake.UniqueUrl("page");
        YtDlpFake.Register(page, Success());

        var created = await Create(client, new { pageUrl = page, formatId = "18", title = "Page video", referrer = Referrer, cookies = Cookies });
        await WaitForState(client, Id(created), "Done");

        AssertNoHeaders(YtDlpFake.Calls(page).Single());
        Assert.Null(app.Services.GetRequiredService<DownloadStore>().Get(Id(created))!.Referrer);
    }

    [Fact]
    public async Task Player_headers_survive_pause_and_an_app_restart()
    {
        var root = Path.Combine(Path.GetTempPath(), "dm-tests", Guid.NewGuid().ToString("N"));
        var media = YtDlpFake.UniqueUrl("media.m3u8");
        YtDlpFake.Register(media, Hang());
        try
        {
            long id;
            using (var first = new AppFactory(rootDir: root))
            using (var client = first.CreateAuthedClient())
            {
                id = Id(await Create(client, MediaBody(media, "Paused player video")));
                await WaitFor(client, id, d => (string)d["state"]! == "Downloading" && (long)d["downloadedBytes"]! == 750, "hung");
                Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/downloads/{id}/pause", null)).StatusCode);
            }

            YtDlpFake.Register(media, Success());
            using var second = new AppFactory(writeSettings: false, rootDir: root);
            using var client2 = second.CreateAuthedClient();
            Assert.Equal(HttpStatusCode.OK, (await client2.PostAsync($"/api/downloads/{id}/resume", null)).StatusCode);
            await WaitForState(client2, id, "Done");

            var calls = YtDlpFake.Calls(media);
            Assert.Equal(2, calls.Count);
            Assert.All(calls, AssertPlayerHeaders);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    // ---- 02: playable container ----

    static string? FindOnPath(string name)
    {
        var exe = OperatingSystem.IsWindows() ? name + ".exe" : name;
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(dir => Path.Combine(dir, exe)).FirstOrDefault(File.Exists);
    }

    static string MakeTs(string ffmpeg, string dir)
    {
        var path = Path.Combine(dir, "sample.ts");
        var p = Process.Start(new ProcessStartInfo(ffmpeg)
        {
            ArgumentList =
            {
                "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", "testsrc=size=160x120:rate=10",
                "-f", "lavfi", "-i", "sine=f=440", "-t", "2", "-c:v", "libx264", "-c:a", "aac", "-f", "mpegts", path,
            },
            RedirectStandardError = true,
        })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        return path;
    }

    static string Probe(string ffmpegDir, string file)
    {
        var ffprobe = Path.Combine(ffmpegDir, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
        var p = Process.Start(new ProcessStartInfo(ffprobe)
        {
            ArgumentList = { "-v", "error", "-show_entries", "format=format_name:stream=codec_type", "-of", "csv=p=0", file },
            RedirectStandardOutput = true,
        })!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return output;
    }

    [Fact]
    public async Task Mpeg_ts_result_is_remuxed_into_a_playable_mp4()
    {
        var ffmpeg = FindOnPath("ffmpeg");
        if (ffmpeg is null) return; // needs a real ffmpeg (the App requires one anyway)

        using var app = new AppFactory(s => s["FfmpegPath"] = ffmpeg);
        using var client = app.CreateAuthedClient();
        var media = YtDlpFake.UniqueUrl("stream.ts");
        YtDlpFake.Register(media, Success("ts", MakeTs(ffmpeg, app.RootDir)));

        var done = await WaitForState(client, Id(await Create(client, MediaBody(media, "Remux me"))), "Done");

        var file = (string)done["filePath"]!;
        Assert.Equal(Path.Combine(app.DownloadFolder, "Remux me.mp4"), file);
        Assert.Equal(new FileInfo(file).Length, (long)done["totalBytes"]!);
        var probe = Probe(Path.GetDirectoryName(ffmpeg)!, file);
        Assert.Contains("mp4", probe);
        Assert.Contains("video", probe);
        Assert.Contains("audio", probe);
        Assert.Equal(["Remux me.mp4"], Directory.GetFiles(app.DownloadFolder).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Mpeg_ts_result_is_kept_when_ffmpeg_cannot_remux_it()
    {
        using var app = new AppFactory(); // dummy ffmpeg: can't run
        using var client = app.CreateAuthedClient();
        var media = YtDlpFake.UniqueUrl("stream.ts");
        YtDlpFake.Register(media, Success("ts"));

        var done = await WaitForState(client, Id(await Create(client, MediaBody(media, "Keep me"))), "Done");

        Assert.Equal(Path.Combine(app.DownloadFolder, "Keep me.ts"), (string)done["filePath"]!);
        Assert.Equal(["Keep me.ts"], Directory.GetFiles(app.DownloadFolder).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData("mp4")]
    [InlineData("mkv")]
    [InlineData("webm")]
    [InlineData("m4a")]
    public async Task Playable_results_are_left_untouched(string ext)
    {
        var ffmpeg = FindOnPath("ffmpeg");
        using var app = new AppFactory(s => { if (ffmpeg is not null) s["FfmpegPath"] = ffmpeg; });
        using var client = app.CreateAuthedClient();
        var media = YtDlpFake.UniqueUrl("media");
        YtDlpFake.Register(media, Success(ext));

        var done = await WaitForState(client, Id(await Create(client, MediaBody(media, "Untouched"))), "Done");

        Assert.Equal(Path.Combine(app.DownloadFolder, "Untouched." + ext), (string)done["filePath"]!);
        Assert.Equal(1000, new FileInfo((string)done["filePath"]!).Length);
    }
    // ---- code review fixes ----

    [Fact]
    public async Task Cookies_go_through_the_apps_own_folder_with_the_host_only_plugin()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var media = YtDlpFake.UniqueUrl("media.m3u8");
        YtDlpFake.Register(media, Success());

        await WaitForState(client, Id(await Create(client, MediaBody(media))), "Done");

        var argv = YtDlpFake.Calls(media).Single();
        var work = Path.Combine(app.RootDir, "yt-dlp");
        Assert.Equal(Path.Combine(work, "cookies"), Path.GetDirectoryName(Flag(argv, "--cookies")));
        var pluginDir = Flag(argv, "--plugin-dirs");
        Assert.Equal(Path.Combine(work, "plugins"), pluginDir);
        Assert.True(Array.IndexOf(argv, "--plugin-dirs") < Array.IndexOf(argv, "--"));
        var plugin = Path.Combine(pluginDir!, "itjustwork", "yt_dlp_plugins", "extractor", YtDlpEngine.PluginFileName);
        Assert.Equal(YtDlpEngine.PluginSource, File.ReadAllText(plugin));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(Path.Combine(work, "cookies")));
    }

    [Fact]
    public async Task No_cookies_means_no_plugin_flag()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var media = YtDlpFake.UniqueUrl("media.m3u8");
        YtDlpFake.Register(media, Success());

        await WaitForState(client, Id(await Create(client,
            new { mediaUrl = media, formatId = "0", title = "No cookies", referrer = Referrer })), "Done");

        var argv = YtDlpFake.Calls(media).Single();
        Assert.Equal(Referrer, Flag(argv, "--referer"));
        Assert.DoesNotContain("--plugin-dirs", argv);
        Assert.DoesNotContain("--cookies", argv);
    }

    [Fact]
    public async Task Leftover_cookie_files_are_deleted_at_start()
    {
        var root = Path.Combine(Path.GetTempPath(), "dm-tests", Guid.NewGuid().ToString("N"));
        var leftover = Path.Combine(root, "yt-dlp", "cookies", "cookies-left.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(leftover)!);
        File.WriteAllText(leftover, "secret");
        try
        {
            using var app = new AppFactory(rootDir: root);
            using var client = app.CreateAuthedClient();
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/health")).StatusCode);
            Assert.False(File.Exists(leftover));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public async Task Failed_video_forgets_its_player_cookies()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var media = YtDlpFake.UniqueUrl("media.m3u8");
        YtDlpFake.Register(media, new FakeScenario
        {
            Download = new FakeDownload { TotalBytes = 1000, ProgressSteps = 1, StepDelayMs = 1, End = FakeEnd.Failure, Failure = new FakeFailure { Stderr = "ERROR: HTTP Error 403: Forbidden" } },
        });

        var created = await Create(client, MediaBody(media));
        await WaitForState(client, Id(created), "Failed");

        var stored = app.Services.GetRequiredService<DownloadStore>().Get(Id(created))!;
        Assert.Null(stored.Cookies);
        Assert.Equal(Referrer, stored.Referrer); // the rest stays for a Retry
    }

    [Theory]
    [InlineData("https://player.example/e/1\r\nX-Evil: 1", Origin, UserAgent)]
    [InlineData(Referrer, "https://player.example\nX-Evil: 1", UserAgent)]
    [InlineData(Referrer, Origin, "Chrome/160\r\nX-Evil: 1")]
    public async Task Header_values_with_line_breaks_are_dropped(string referrer, string origin, string userAgent)
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var media = YtDlpFake.UniqueUrl("media.m3u8");
        YtDlpFake.Register(media, Success());

        await WaitForState(client, Id(await Create(client,
            new { mediaUrl = media, formatId = "0", title = "Breaks", referrer, origin, userAgent })), "Done");

        var argv = YtDlpFake.Calls(media).Single();
        Assert.DoesNotContain(argv, a => a.Contains('\n') || a.Contains('\r'));
        Assert.DoesNotContain(argv, a => a.Contains("X-Evil"));
    }

    [Theory]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("/relative/page", null)]
    [InlineData(null, "https://player.example/path")]
    [InlineData(null, "https://player.example/")]
    [InlineData(null, "file://player.example")]
    public async Task Referrer_and_origin_must_look_like_what_chrome_sends(string? referrer, string? origin)
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var media = YtDlpFake.UniqueUrl("media.m3u8");
        YtDlpFake.Register(media, Success());

        await WaitForState(client, Id(await Create(client,
            new { mediaUrl = media, formatId = "0", title = "Odd headers", referrer, origin })), "Done");

        AssertNoHeaders(YtDlpFake.Calls(media).Single());
    }

    [Fact]
    public async Task Pausing_during_the_remux_keeps_the_finished_file_and_ends_done()
    {
        if (OperatingSystem.IsWindows()) return; // the slow ffmpeg below is a shell script
        var root = Path.Combine(Path.GetTempPath(), "dm-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var started = Path.Combine(root, "remux-started");
        var slowFfmpeg = Path.Combine(root, "slow-ffmpeg");
        File.WriteAllText(slowFfmpeg, $"#!/bin/sh\ntouch '{started}'\nexec sleep 60\n");
        File.SetUnixFileMode(slowFfmpeg, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            using var app = new AppFactory(s => s["FfmpegPath"] = slowFfmpeg, rootDir: root);
            using var client = app.CreateAuthedClient();
            var media = YtDlpFake.UniqueUrl("stream.ts");
            YtDlpFake.Register(media, Success("ts"));

            var id = Id(await Create(client, MediaBody(media, "Remux paused")));
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!File.Exists(started) && DateTime.UtcNow < deadline) await Task.Delay(30);
            Assert.True(File.Exists(started), "remux never started");
            // The file is complete: the remux stops, the Download ends Done ("ended before it could be paused").
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/downloads/{id}/pause", null)).StatusCode);

            var done = await WaitForState(client, id, "Done");
            Assert.Equal(Path.Combine(app.DownloadFolder, "Remux paused.ts"), (string)done["filePath"]!);
            Assert.Equal(["Remux paused.ts"], Directory.GetFiles(app.DownloadFolder).Select(Path.GetFileName));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
