using System.Net;
using System.Net.Http.Json;
using System.Text;
using DownloadManager.Tests.Support;
using FakeYtDlp;

namespace DownloadManager.Tests;

/// <summary>Quick Formats (ticket fast-formats 01): List Formats of plain files and HLS playlists without yt-dlp.</summary>
public class QuickFormatsTests
{
    sealed record FormatDto(string Id, string Label, long? ApproxSizeBytes, bool SizeIsExact, double? DurationSeconds);
    sealed record ListDto(string Title, List<FormatDto> Formats, string SourceUrl, string Source, string Reader);

    static ServedFile Text(string body, string type = "application/vnd.apple.mpegurl") =>
        new() { Content = Encoding.UTF8.GetBytes(body), ContentType = type };

    const string Master = """
        #EXTM3U
        #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="aud",NAME="English",DEFAULT=YES,URI="a/index.m3u8"
        #EXT-X-STREAM-INF:BANDWIDTH=800000,RESOLUTION=640x360,CODECS="avc1.4d401e,mp4a.40.2",AUDIO="aud"
        v360/index.m3u8
        #EXT-X-STREAM-INF:BANDWIDTH=2400000,AVERAGE-BANDWIDTH=2000000,RESOLUTION=1280x720,CODECS="avc1.64001f,mp4a.40.2",AUDIO="aud"
        v720/index.m3u8
        #EXT-X-STREAM-INF:BANDWIDTH=1500000,RESOLUTION=1280x720,CODECS="avc1.64001f,mp4a.40.2",AUDIO="aud"
        v720b/index.m3u8
        #EXT-X-I-FRAME-STREAM-INF:BANDWIDTH=100000,RESOLUTION=1280x720,URI="iframes.m3u8"
        """;

    static string Media(int pieces, double seconds = 4, bool live = false)
    {
        var sb = new StringBuilder("#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:4\n");
        for (int i = 0; i < pieces; i++) sb.Append($"#EXTINF:{seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)},\ns{i}.ts\n");
        if (!live) sb.Append("#EXT-X-ENDLIST\n");
        return sb.ToString();
    }

    static async Task<(HttpStatusCode Status, ListDto? Body)> List(HttpClient client, object body)
    {
        var r = await client.PostAsJsonAsync("/api/formats", body);
        return (r.StatusCode, r.StatusCode == HttpStatusCode.OK ? await r.Content.ReadFromJsonAsync<ListDto>() : null);
    }

    [Fact]
    public async Task Master_playlist_lists_one_format_per_height_best_first_with_sizes_and_audio()
    {
        await using var server = new FileServer();
        var master = server.Serve("/s/master.m3u8", Text(Master));
        server.Serve("/s/v720/index.m3u8", Text(Media(15))); // 60 s
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var (status, list) = await List(client, new { mediaUrl = master, kind = "hls" });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("app", list!.Reader);
        Assert.Equal("media", list.Source);
        Assert.Equal(master, list.SourceUrl);
        Assert.Equal("master", list.Title);
        Assert.Equal(["720p (mp4)", "360p (mp4)", "Audio only"], list.Formats.Select(f => f.Label));
        Assert.Equal(["bv*[height=720]+ba/b[height=720]", "bv*[height=360]+ba/b[height=360]", "ba"], list.Formats.Select(f => f.Id));
        Assert.Equal(60, list.Formats[0].DurationSeconds);
        Assert.False(list.Formats[0].SizeIsExact);
        Assert.Equal(2_000_000L * 60 / 8, list.Formats[0].ApproxSizeBytes); // average bandwidth × duration
        Assert.Equal(800_000L * 60 / 8, list.Formats[1].ApproxSizeBytes);
        Assert.Null(list.Formats[2].ApproxSizeBytes);
        Assert.Empty(server.Requests("/s/v360/index.m3u8")); // only the best variant is read
    }

    [Fact]
    public async Task Master_with_sound_inside_each_quality_offers_extracted_audio()
    {
        await using var server = new FileServer();
        var master = server.Serve("/s/m.m3u8", Text("""
            #EXTM3U
            #EXT-X-STREAM-INF:BANDWIDTH=900000,RESOLUTION=854x480,CODECS="avc1.4d401e,mp4a.40.2"
            480.m3u8
            """));
        server.Serve("/s/480.m3u8", Text(Media(2)));
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var (_, list) = await List(client, new { mediaUrl = master }); // no kind: the extension says enough

        Assert.Equal("app", list!.Reader);
        Assert.Equal(["480p (mp4)", "Audio only"], list.Formats.Select(f => f.Label));
        Assert.Equal("dm:extract-audio", list.Formats[1].Id);
    }

    [Fact]
    public async Task Media_playlist_is_one_original_format()
    {
        await using var server = new FileServer();
        var url = server.Serve("/hls/index.m3u8", Text(Media(3)));
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var (_, list) = await List(client, new { mediaUrl = url, kind = "hls" });

        Assert.Equal("app", list!.Reader);
        Assert.Equal("index", list.Title);
        Assert.Equal(12, list.Formats[0].DurationSeconds);
        Assert.Equal([("bv*+ba/b", "Original (mp4)"), ("dm:extract-audio", "Audio only")], list.Formats.Select(f => (f.Id, f.Label)));
    }

    [Fact]
    public async Task Plain_file_is_probed_for_its_size()
    {
        await using var server = new FileServer();
        var url = server.Serve("/v/clip.webm", new ServedFile { Content = FileServer.RandomBytes(123_456), ContentType = "video/webm" });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var (_, list) = await List(client, new { mediaUrl = url, kind = "webm" });

        Assert.Equal("app", list!.Reader);
        Assert.Equal("clip", list.Title);
        Assert.Equal("Original (webm)", list.Formats[0].Label);
        Assert.Equal("bv*+ba/b", list.Formats[0].Id);
        Assert.Equal(123_456, list.Formats[0].ApproxSizeBytes);
        Assert.True(list.Formats[0].SizeIsExact);
        Assert.Equal("bytes=0-0", Assert.Single(server.Requests("/v/clip.webm")).Range); // one first-byte request
    }

    [Fact]
    public async Task Player_headers_are_sent_and_the_cookie_stays_on_the_media_host()
    {
        await using var server = new FileServer();
        var url = server.Serve("/p/master.m3u8", new ServedFile
        {
            Content = Encoding.UTF8.GetBytes(Master.Replace("v720/index.m3u8", "http://localhost:1/never.m3u8")),
            RequireReferer = "https://player.test/",
        });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var (status, list) = await List(client, new
        {
            mediaUrl = url, kind = "hls", referrer = "https://player.test/", origin = "https://player.test",
            userAgent = "TestBrowser/1", cookies = "k=v",
        });

        var seen = Assert.Single(server.Requests("/p/master.m3u8"));
        Assert.Equal(("https://player.test/", "https://player.test", "TestBrowser/1", "k=v"), (seen.Referer, seen.Origin, seen.UserAgent, seen.Cookie));
        // The best quality's playlist lives on another host (unreachable here): not quick, and yt-dlp (fake) has nothing.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Null(list);
    }

    [Fact]
    public async Task Without_the_players_referer_it_falls_back_to_yt_dlp()
    {
        await using var server = new FileServer();
        var url = server.Serve("/r/index.m3u8", new ServedFile { Content = Encoding.UTF8.GetBytes(Media(2)), RequireReferer = "https://player.test/" });
        YtDlpFake.Register(url, new FakeScenario { Info = new() { ["title"] = "from yt-dlp", ["formats"] = new System.Text.Json.Nodes.JsonArray(
            new System.Text.Json.Nodes.JsonObject { ["format_id"] = "0", ["ext"] = "mp4", ["protocol"] = "m3u8_native" }) } });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var (_, list) = await List(client, new { mediaUrl = url, kind = "hls" });

        Assert.Equal("yt-dlp", list!.Reader);
        Assert.Equal("from yt-dlp", list.Title);
    }

    public static TheoryData<string, string, ServedFile> NotQuick => new()
    {
        { "live playlist", "/x/live.m3u8", Text(Media(3, live: true)) },
        { "html page", "/x/page.mp4", Text("<html>nope</html>", "text/html") },
        { "server error", "/x/err.mp4", new ServedFile { Status = 500 } },
        { "not a playlist", "/x/bad.m3u8", Text("hello") },
        { "master without resolution", "/x/nores.m3u8", Text("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1000\na.m3u8\n") },
        { "other key method", "/x/drm.m3u8", Text("#EXTM3U\n#EXT-X-KEY:METHOD=SAMPLE-AES,URI=\"k\"\n#EXTINF:4,\na.ts\n#EXT-X-ENDLIST\n") },
    };

    [Theory]
    [MemberData(nameof(NotQuick))]
    public async Task What_the_App_cant_read_goes_to_yt_dlp(string why, string path, ServedFile file)
    {
        await using var server = new FileServer();
        var url = server.Serve(path, file);
        YtDlpFake.Register(url, new FakeScenario { Info = new() { ["title"] = why, ["formats"] = new System.Text.Json.Nodes.JsonArray(
            new System.Text.Json.Nodes.JsonObject { ["format_id"] = "x", ["ext"] = "mp4" }) } });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var (_, list) = await List(client, new { mediaUrl = url });

        Assert.Equal("yt-dlp", list!.Reader);
        Assert.Equal(why, list.Title);
        Assert.Single(YtDlpFake.Calls(url));
    }

    [Fact]
    public async Task Dash_goes_to_yt_dlp_without_a_request_from_the_App()
    {
        await using var server = new FileServer();
        var url = server.Serve("/d/manifest.mpd", Text("<MPD/>", "application/dash+xml"));
        YtDlpFake.Register(url, new FakeScenario { Info = new() { ["title"] = "dash", ["formats"] = new System.Text.Json.Nodes.JsonArray(
            new System.Text.Json.Nodes.JsonObject { ["format_id"] = "v", ["ext"] = "mp4", ["vcodec"] = "avc1", ["acodec"] = "none", ["height"] = 720 }) } });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var (_, list) = await List(client, new { mediaUrl = url, kind = "dash" });

        Assert.Equal("yt-dlp", list!.Reader);
        Assert.Empty(server.Requests("/d/manifest.mpd"));
    }
}
