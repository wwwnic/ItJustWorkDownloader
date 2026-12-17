using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DownloadManager.App.Downloads;
using DownloadManager.Tests.Support;
using FakeYtDlp;
using Microsoft.Extensions.DependencyInjection;
using static DownloadManager.Tests.FileDownloadTests;

namespace DownloadManager.Tests;

/// <summary>
/// The App fetching streams itself (watch-while-downloading 03): yt-dlp only says where the streams are; HLS, DASH
/// and plain picture + sound files are fetched in order with the Stream connections, then joined with ffmpeg.
/// Needs a real ffmpeg (skipped without one: the App requires one anyway).
/// </summary>
public class StreamTests
{
    const string Ua = "StreamTest/1.0";
    const string SiteReferer = "https://site.test/watch";

    static string? FindOnPath(string name)
    {
        var exe = OperatingSystem.IsWindows() ? name + ".exe" : name;
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(dir => Path.Combine(dir, exe)).FirstOrDefault(File.Exists);
    }

    static readonly string? Ffmpeg = FindOnPath("ffmpeg");

    /// <summary>8 s test video (h264 + aac) cut every second, made once per test run.</summary>
    static readonly Lazy<string> Media = new(() =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "dm-tests", "stream-media-" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        string P(string rel) => Path.Combine(dir, rel);
        Run("-f", "lavfi", "-i", "testsrc=size=160x120:rate=10", "-f", "lavfi", "-i", "sine=f=440", "-t", "8",
            "-c:v", "libx264", "-g", "10", "-c:a", "aac", "-f", "mp4", P("src.mp4"));
        foreach (var sub in new[] { "ts", "fm", "vts", "ats" }) Directory.CreateDirectory(P(sub));
        Run("-i", P("src.mp4"), "-c", "copy", "-f", "hls", "-hls_time", "1", "-hls_playlist_type", "vod",
            "-hls_segment_filename", P("ts/s%03d.ts"), P("ts/index.m3u8"));
        Run("-i", P("src.mp4"), "-c", "copy", "-f", "hls", "-hls_time", "1", "-hls_playlist_type", "vod", "-hls_segment_type", "fmp4",
            "-hls_fmp4_init_filename", "init.mp4", "-hls_segment_filename", P("fm/s%03d.m4s"), P("fm/index.m3u8"));
        Run("-i", P("src.mp4"), "-an", "-c", "copy", "-f", "hls", "-hls_time", "1", "-hls_playlist_type", "vod",
            "-hls_segment_filename", P("vts/s%03d.ts"), P("vts/index.m3u8"));
        Run("-i", P("src.mp4"), "-vn", "-c", "copy", "-f", "hls", "-hls_time", "1", "-hls_playlist_type", "vod",
            "-hls_segment_filename", P("ats/s%03d.ts"), P("ats/index.m3u8"));
        // HLS TS with a third, data stream (as ID3 / timed metadata in many real streams)
        Directory.CreateDirectory(P("tsd"));
        File.WriteAllBytes(P("data.bin"), RandomNumberGenerator.GetBytes(4000));
        Run("-i", P("src.mp4"), "-f", "data", "-i", P("data.bin"), "-map", "0", "-map", "1", "-c", "copy", "-f", "hls",
            "-hls_time", "1", "-hls_playlist_type", "vod", "-hls_segment_filename", P("tsd/s%03d.ts"), P("tsd/index.m3u8"));
        Run("-i", P("src.mp4"), "-an", "-c", "copy", "-f", "mp4", P("v.mp4"));
        Run("-i", P("src.mp4"), "-vn", "-c", "copy", "-f", "mp4", P("a.m4a"));
        return dir;

        void Run(params string[] args)
        {
            var psi = new ProcessStartInfo(Ffmpeg!) { RedirectStandardError = true };
            foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-y" }.Concat(args)) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0) throw new InvalidOperationException("ffmpeg failed: " + err);
        }
    });

    /// <summary>Every file of a media folder served under <paramref name="prefix"/>; returns the folder's URL.</summary>
    static string ServeDir(FileServer server, string prefix, string dir, long? bytesPerSecond = null,
        Func<string, byte[], byte[]>? transform = null)
    {
        foreach (var f in Directory.GetFiles(dir))
        {
            var name = Path.GetFileName(f);
            var content = File.ReadAllBytes(f);
            server.Serve($"{prefix}/{name}", new ServedFile
            {
                Content = transform?.Invoke(name, content) ?? content,
                BytesPerSecond = name.EndsWith(".m3u8") ? null : bytesPerSecond,
            });
        }
        return $"{server.BaseUrl}{prefix}/";
    }

    static JsonObject Headers() => new() { ["User-Agent"] = Ua, ["Referer"] = SiteReferer, ["Accept"] = "*/*" };

    static JsonObject HlsFormat(string url, string id = "hls-1", string vcodec = "avc1.64000c", string acodec = "mp4a.40.2") => new()
    {
        ["format_id"] = id, ["protocol"] = "m3u8_native", ["url"] = url, ["ext"] = "mp4",
        ["vcodec"] = vcodec, ["acodec"] = acodec, ["http_headers"] = Headers(),
    };

    static JsonObject PlainFormat(string url, string id, string ext, string vcodec, string acodec, long size) => new()
    {
        ["format_id"] = id, ["protocol"] = "https", ["url"] = url, ["ext"] = ext,
        ["vcodec"] = vcodec, ["acodec"] = acodec, ["filesize"] = size, ["http_headers"] = Headers(),
    };

    static JsonObject Split(JsonObject video, JsonObject audio) => new()
    {
        ["id"] = "x", ["title"] = "t", ["duration"] = 8.0, ["_type"] = "video",
        ["requested_formats"] = new JsonArray(video, audio),
    };

    /// <summary>A Stream Download of <paramref name="resolved"/>; the yt-dlp download itself would fail.</summary>
    static async Task<(string Url, long Id)> Create(HttpClient client, JsonObject resolved, string title)
    {
        var url = YtDlpFake.UniqueUrl("stream");
        YtDlpFake.Register(url, new FakeScenario { Resolved = resolved });
        var response = await client.PostAsJsonAsync("/api/downloads", new { mediaUrl = url, formatId = "best", title });
        response.EnsureSuccessStatusCode();
        return (url, Id((await response.Content.ReadFromJsonAsync<JsonObject>())!));
    }

    static (double Duration, string Streams) Probe(string file)
    {
        var ffprobe = Path.Combine(Path.GetDirectoryName(Ffmpeg)!, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
        var psi = new ProcessStartInfo(ffprobe) { RedirectStandardOutput = true };
        foreach (var a in new[] { "-v", "error", "-show_entries", "format=duration:stream=codec_type", "-of", "csv=p=0", file })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var lines = p.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        p.WaitForExit();
        var duration = lines.Select(l => double.TryParse(l, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : -1).Max();
        return (duration, string.Join(",", lines.Where(l => l is "video" or "audio").Order()));
    }

    static string AllStreams(string file)
    {
        var ffprobe = Path.Combine(Path.GetDirectoryName(Ffmpeg)!, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
        var psi = new ProcessStartInfo(ffprobe) { RedirectStandardOutput = true };
        foreach (var a in new[] { "-v", "error", "-show_entries", "stream=codec_type", "-of", "csv=p=0", file }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var types = p.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        p.WaitForExit();
        return string.Join(",", types.Order());
    }

    static void AssertPlays(string file)
    {
        var (duration, streams) = Probe(file);
        Assert.Equal("audio,video", streams);
        Assert.InRange(duration, 7.5, 8.6);
    }

    /// <summary>An App whose finished streams' work files go as soon as no player reads them (<paramref name="keep"/>).</summary>
    static AppFactory NewApp(int streamConnections = 3, TimeSpan? keep = null)
    {
        var app = new AppFactory(s => { s["FfmpegPath"] = Ffmpeg; s["StreamConnections"] = streamConnections; });
        app.Services.GetRequiredService<DownloadScheduler>().PlaybackKeep = keep ?? TimeSpan.Zero;
        return app;
    }

    static async Task WaitGone(string dir)
    {
        for (int i = 0; i < 100 && Directory.Exists(dir); i++) await Task.Delay(50);
        Assert.False(Directory.Exists(dir), dir + " is still there");
    }

    [Fact]
    public async Task Hls_stream_is_fetched_by_the_app_and_joined_into_an_mp4()
    {
        if (Ffmpeg is null) return;
        await using var server = new FileServer();
        var baseUrl = ServeDir(server, "/ts", Path.Combine(Media.Value, "ts"));
        using var app = NewApp();
        using var client = app.CreateAuthedClient();

        var (url, id) = await Create(client, HlsFormat(baseUrl + "index.m3u8"), "Hls video");
        var done = await WaitFor(client, id, d => State(d) is "Done" or "Failed", "settled");

        Assert.True(State(done) == "Done", done.ToJsonString());
        var file = (string)done["filePath"]!;
        Assert.Equal(Path.Combine(app.DownloadFolder, "Hls video.mp4"), file);
        AssertPlays(file);
        await WaitGone(Path.Combine(app.DownloadFolder, "Hls video.parts"));
        Assert.Equal(["Hls video.mp4"], Directory.GetFileSystemEntries(app.DownloadFolder).Select(Path.GetFileName));
        Assert.Empty(YtDlpFake.Calls(url)); // yt-dlp never downloaded it
        var resolve = Assert.Single(YtDlpFake.ResolveCalls(url));
        Assert.Equal("best", resolve[Array.IndexOf(resolve, "-f") + 1]);
        for (int i = 0; i < 8; i++)
        {
            var seen = Assert.Single(server.Requests($"/ts/s{i:D3}.ts"));
            Assert.Equal(Ua, seen.UserAgent); // the stream's own headers (yt-dlp's)
            Assert.Equal(SiteReferer, seen.Referer);
            Assert.Null(seen.Cookie);
        }
    }

    [Fact]
    public async Task Fmp4_hls_with_an_init_segment_is_joined()
    {
        if (Ffmpeg is null) return;
        await using var server = new FileServer();
        var baseUrl = ServeDir(server, "/fm", Path.Combine(Media.Value, "fm"));
        using var app = NewApp();
        using var client = app.CreateAuthedClient();

        var (_, id) = await Create(client, HlsFormat(baseUrl + "index.m3u8"), "Fmp4");
        var done = await WaitFor(client, id, d => State(d) is "Done" or "Failed", "settled");

        Assert.True(State(done) == "Done", done.ToJsonString());
        AssertPlays((string)done["filePath"]!);
        Assert.Single(server.Requests("/fm/init.mp4"));
    }

    [Fact]
    public async Task Aes128_encrypted_hls_is_decrypted_with_the_media_sequence_as_iv()
    {
        if (Ffmpeg is null) return;
        var key = RandomNumberGenerator.GetBytes(16);
        const int firstSequence = 41;
        var dir = Path.Combine(Media.Value, "ts");
        var playlist = new StringBuilder("#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:1\n")
            .Append($"#EXT-X-MEDIA-SEQUENCE:{firstSequence}\n#EXT-X-PLAYLIST-TYPE:VOD\n#EXT-X-KEY:METHOD=AES-128,URI=\"/keys/k1\"\n");
        await using var server = new FileServer();
        for (int i = 0; i < 8; i++)
        {
            var iv = new byte[16];
            var seq = firstSequence + i;
            for (int b = 15; b >= 12; b--) { iv[b] = (byte)(seq & 0xFF); seq >>= 8; }
            using var aes = Aes.Create();
            aes.Key = key;
            var encrypted = aes.EncryptCbc(File.ReadAllBytes(Path.Combine(dir, $"s{i:D3}.ts")), iv, PaddingMode.PKCS7);
            server.Serve($"/enc/s{i}.ts", new ServedFile { Content = encrypted });
            playlist.Append($"#EXTINF:1.000000,\ns{i}.ts\n");
        }
        playlist.Append("#EXT-X-ENDLIST\n");
        server.Serve("/keys/k1", new ServedFile { Content = key });
        var url = server.Serve("/enc/index.m3u8", new ServedFile { Content = Encoding.UTF8.GetBytes(playlist.ToString()) });
        using var app = NewApp();
        using var client = app.CreateAuthedClient();

        var (_, id) = await Create(client, HlsFormat(url), "Encrypted");
        var done = await WaitFor(client, id, d => State(d) is "Done" or "Failed", "settled");

        Assert.True(State(done) == "Done", done.ToJsonString());
        AssertPlays((string)done["filePath"]!);
        Assert.Single(server.Requests("/keys/k1"));
    }

    [Fact]
    public async Task Dash_fragments_listed_by_yt_dlp_are_joined()
    {
        if (Ffmpeg is null) return;
        await using var server = new FileServer();
        var baseUrl = ServeDir(server, "/dash", Path.Combine(Media.Value, "fm"));
        var fragments = new JsonArray(new JsonObject { ["path"] = "init.mp4" });
        for (int i = 0; i < 8; i++) fragments.Add(new JsonObject { ["path"] = $"s{i:D3}.m4s", ["duration"] = 1.0 });
        var format = new JsonObject
        {
            ["format_id"] = "dash-1", ["protocol"] = "http_dash_segments", ["url"] = baseUrl + "manifest.mpd",
            ["fragment_base_url"] = baseUrl, ["fragments"] = fragments, ["ext"] = "mp4",
            ["vcodec"] = "avc1.64000c", ["acodec"] = "mp4a.40.2", ["http_headers"] = Headers(),
        };
        using var app = NewApp();
        using var client = app.CreateAuthedClient();

        var (_, id) = await Create(client, format, "Dash");
        var done = await WaitFor(client, id, d => State(d) is "Done" or "Failed", "settled");

        Assert.True(State(done) == "Done", done.ToJsonString());
        AssertPlays((string)done["filePath"]!);
    }

    [Fact]
    public async Task Separate_picture_and_sound_files_are_fetched_side_by_side_and_merged()
    {
        if (Ffmpeg is null) return;
        await using var server = new FileServer();
        var video = File.ReadAllBytes(Path.Combine(Media.Value, "v.mp4"));
        var audio = File.ReadAllBytes(Path.Combine(Media.Value, "a.m4a"));
        var videoUrl = server.Serve("/v.mp4", new ServedFile { Content = video, BytesPerSecond = 200_000 });
        var audioUrl = server.Serve("/a.m4a", new ServedFile { Content = audio, BytesPerSecond = 200_000 });
        using var app = NewApp();
        using var client = app.CreateAuthedClient();

        var (_, id) = await Create(client, Split(
            PlainFormat(videoUrl, "137", "mp4", "avc1.64000c", "none", video.Length),
            PlainFormat(audioUrl, "140", "m4a", "none", "mp4a.40.2", audio.Length)), "Split");
        var downloading = await WaitFor(client, id, d => State(d) is "Downloading" && (bool?)d["playable"] == true, "playable");
        var done = await WaitFor(client, id, d => State(d) is "Done" or "Failed", "settled");

        Assert.True(State(done) == "Done", done.ToJsonString());
        AssertPlays((string)done["filePath"]!);
        Assert.Equal(new FileInfo((string)done["filePath"]!).Length, (long)done["totalBytes"]!);
        Assert.NotEmpty(server.Requests("/v.mp4"));
        Assert.All(server.Requests("/a.m4a"), r => Assert.Equal(Ua, r.UserAgent));
        await WaitGone(Path.Combine(app.DownloadFolder, "Split.parts"));
        Assert.Contains("/t0.mp4", (string)downloading["playUrl"]!); // picture track, with the sound beside it
    }

    [Fact]
    public async Task Separate_hls_picture_and_sound_are_merged()
    {
        if (Ffmpeg is null) return;
        await using var server = new FileServer();
        var v = ServeDir(server, "/vts", Path.Combine(Media.Value, "vts"));
        var a = ServeDir(server, "/ats", Path.Combine(Media.Value, "ats"));
        using var app = NewApp(streamConnections: 4);
        using var client = app.CreateAuthedClient();

        var (_, id) = await Create(client, Split(HlsFormat(v + "index.m3u8", "v", acodec: "none"),
            HlsFormat(a + "index.m3u8", "a", vcodec: "none")), "Split hls");
        var done = await WaitFor(client, id, d => State(d) is "Done" or "Failed", "settled");

        Assert.True(State(done) == "Done", done.ToJsonString());
        AssertPlays((string)done["filePath"]!);
    }

    [Fact]
    public async Task Hls_with_a_data_stream_becomes_an_mp4_with_only_picture_and_sound()
    {
        if (Ffmpeg is null) return;
        await using var server = new FileServer();
        var baseUrl = ServeDir(server, "/tsd", Path.Combine(Media.Value, "tsd"));
        using var app = NewApp();
        using var client = app.CreateAuthedClient();

        var (_, id) = await Create(client, HlsFormat(baseUrl + "index.m3u8"), "With data");
        var done = await WaitFor(client, id, d => State(d) is "Done" or "Failed", "settled");

        Assert.True(State(done) == "Done", done.ToJsonString());
        Assert.Equal(Path.Combine(app.DownloadFolder, "With data.mp4"), (string)done["filePath"]!);
        Assert.Equal("audio,video", AllStreams((string)done["filePath"]!));
        AssertPlays((string)done["filePath"]!);
    }

    [Fact]
    public async Task A_playlist_behind_a_redirect_finds_its_fragments_where_it_landed()
    {
        if (Ffmpeg is null) return;
        await using var server = new FileServer();
        var real = ServeDir(server, "/cdn/v1", Path.Combine(Media.Value, "ts"));
        var moved = server.Serve("/watch/index.m3u8", new ServedFile { RedirectTo = real + "index.m3u8" });
        using var app = NewApp();
        using var client = app.CreateAuthedClient();

        var (url, id) = await Create(client, HlsFormat(moved), "Moved");
        var done = await WaitFor(client, id, d => State(d) is "Done" or "Failed", "settled");

        Assert.True(State(done) == "Done", done.ToJsonString());
        AssertPlays((string)done["filePath"]!);
        Assert.Empty(YtDlpFake.Calls(url)); // the App fetched it itself
        Assert.Single(server.Requests("/cdn/v1/s000.ts"));
    }

    [Fact]
    public async Task Removing_a_finished_stream_but_keeping_its_file_removes_its_work_files()
    {
        if (Ffmpeg is null) return;
        await using var server = new FileServer();
        var baseUrl = ServeDir(server, "/kept", Path.Combine(Media.Value, "ts"));
        using var app = NewApp(keep: TimeSpan.FromHours(1)); // a player could still want them: they would stay
        using var client = app.CreateAuthedClient();
        var (_, id) = await Create(client, HlsFormat(baseUrl + "index.m3u8"), "Kept");
        var done = await WaitFor(client, id, d => State(d) is "Done" or "Failed", "settled");
        Assert.True(Directory.Exists(Path.Combine(app.DownloadFolder, "Kept.parts")));

        Assert.True((await client.DeleteAsync($"/api/downloads/{id}?deleteFile=false")).IsSuccessStatusCode);

        Assert.False(Directory.Exists(Path.Combine(app.DownloadFolder, "Kept.parts")));
        AssertPlays((string)done["filePath"]!);
    }

    [Theory]
    [InlineData("rtmp")]       // a protocol only yt-dlp speaks
    [InlineData("m3u8_404")]   // the playlist can't be fetched by the App
    [InlineData("no_resolve")] // yt-dlp can't say where the streams are
    [InlineData("data_key")]   // an AES key given as a data: address
    [InlineData("empty_range")] // a zero-length byte range
    [InlineData("segment_500")] // the first Fragment never comes: never playable on the App's link meanwhile
    public async Task Only_an_unsupported_stream_falls_back_to_yt_dlp(string kind)
    {
        await using var server = new FileServer();
        var odd = kind switch
        {
            "data_key" => "#EXT-X-KEY:METHOD=AES-128,URI=\"data:text/plain;base64,AAAAAAAAAAAAAAAAAAAAAA==\"\n#EXTINF:1,\ns.ts\n",
            "empty_range" => "#EXT-X-BYTERANGE:0@0\n#EXTINF:1,\ns.ts\n",
            _ => "#EXTINF:1,\ns.ts\n#EXTINF:1,\ns.ts\n",
        };
        var oddUrl = server.Serve($"/odd-{kind}/index.m3u8", new ServedFile
        {
            Content = Encoding.UTF8.GetBytes($"#EXTM3U\n#EXT-X-TARGETDURATION:1\n#EXT-X-PLAYLIST-TYPE:VOD\n{odd}#EXT-X-ENDLIST\n"),
        });
        server.Serve($"/odd-{kind}/s.ts", new ServedFile { Content = new byte[1000], Status = 500 });
        var url = YtDlpFake.UniqueUrl("fallback");
        YtDlpFake.Register(url, new FakeScenario
        {
            Resolved = kind switch
            {
                "rtmp" => new JsonObject { ["format_id"] = "r", ["protocol"] = "rtmp", ["url"] = "rtmp://x/y", ["ext"] = "flv", ["vcodec"] = "h264", ["acodec"] = "aac" },
                "m3u8_404" => HlsFormat(server.BaseUrl + "/missing.m3u8"),
                "no_resolve" => null,
                _ => HlsFormat(oddUrl),
            },
            Download = new FakeDownload { Ext = "mp4", TotalBytes = 1000, ProgressSteps = 2, StepDelayMs = 1 },
        });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var response = await client.PostAsJsonAsync("/api/downloads", new { mediaUrl = url, formatId = "best", title = "Fallback" });
        var id = Id((await response.Content.ReadFromJsonAsync<JsonObject>())!);

        if (kind is "m3u8_404" or "segment_500")
        {
            var failed = await WaitFor(client, id, d => State(d) == "Failed" || d["retryAt"] != null, "failed or waiting to retry");
            if (kind == "m3u8_404") Assert.Contains("404", (string?)failed["errorMessage"]);
            else
            {
                Assert.Equal("Retry 1 of 3", (string?)failed["waitReason"]);
                Assert.Single(server.Requests($"/odd-{kind}/s.ts"));
            }
            Assert.Empty(YtDlpFake.Calls(url));
            return;
        }
        var done = await WaitFor(client, id, d =>
        {
            // A player started on the App's own link now would lose it when yt-dlp takes over.
            Assert.DoesNotContain("index.m3u8", (string?)d["playUrl"] ?? "");
            return State(d) is "Done" or "Failed";
        }, "settled");

        Assert.True(State(done) == "Done", done.ToJsonString());
        Assert.Single(YtDlpFake.Calls(url)); // the yt-dlp download
        Assert.Single(YtDlpFake.ResolveCalls(url));
        Assert.False(Directory.Exists(Path.Combine(app.DownloadFolder, "Fallback.parts")));
    }

    [Fact]
    public async Task Paused_stream_resumes_without_fetching_its_fragments_again()
    {
        if (Ffmpeg is null) return;
        await using var server = new FileServer();
        var baseUrl = ServeDir(server, "/slow", Path.Combine(Media.Value, "ts"), bytesPerSecond: 20_000);
        using var app = NewApp(streamConnections: 1);
        using var client = app.CreateAuthedClient();
        var (_, id) = await Create(client, HlsFormat(baseUrl + "index.m3u8"), "Resumed");
        var parts = Path.Combine(app.DownloadFolder, "Resumed.parts", "t0");

        await WaitFor(client, id, _ => Directory.Exists(parts) && Directory.GetFiles(parts, "*.ts").Length >= 3, "3 fragments on disk");
        Assert.True((await client.PostAsync($"/api/downloads/{id}/pause", null)).IsSuccessStatusCode);
        await WaitFor(client, id, d => State(d) == "Paused", "paused");
        var kept = Directory.GetFiles(parts, "*.ts").Select(Path.GetFileName).Order().ToList();
        Assert.True((await client.PostAsync($"/api/downloads/{id}/resume", null)).IsSuccessStatusCode);
        var done = await WaitFor(client, id, d => State(d) is "Done" or "Failed", "settled", seconds: 60);

        Assert.True(State(done) == "Done", done.ToJsonString());
        AssertPlays((string)done["filePath"]!);
        foreach (var name in kept)
            Assert.Single(server.Requests($"/slow/s{int.Parse(name![..5]):D3}.ts"));
    }

    [Fact]
    public async Task Stream_uses_the_stream_connections_and_deleting_it_removes_its_work_files()
    {
        if (Ffmpeg is null) return;
        await using var server = new FileServer();
        var baseUrl = ServeDir(server, "/many", Path.Combine(Media.Value, "ts"), bytesPerSecond: 5_000);
        using var app = NewApp(streamConnections: 4);
        using var client = app.CreateAuthedClient();
        var (_, id) = await Create(client, HlsFormat(baseUrl + "index.m3u8"), "Deleted");

        await WaitFor(client, id, d => (int?)d["connections"] == 4, "4 connections");
        var inFlight = Enumerable.Range(0, 8).Sum(i => server.InFlight($"/many/s{i:D3}.ts"));
        Assert.InRange(inFlight, 1, 4);
        var response = await client.DeleteAsync($"/api/downloads/{id}?deleteFile=true");
        Assert.True(response.IsSuccessStatusCode);

        Assert.False(Directory.Exists(Path.Combine(app.DownloadFolder, "Deleted.parts")));
        Assert.Empty(Directory.GetFileSystemEntries(app.DownloadFolder));
    }
}
