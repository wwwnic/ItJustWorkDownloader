using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DownloadManager.Tests.Support;
using FakeYtDlp;

namespace DownloadManager.Tests;

/// <summary>which-video: List Formats carries the video's length and picture, so the popup can show them per row.</summary>
public class WhichVideoTests
{
    sealed record ListDto(string Title, double? DurationSeconds, string? Thumbnail, string Reader);

    static async Task<ListDto> List(HttpClient client, object body)
    {
        var r = await client.PostAsJsonAsync("/api/formats", body);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (await r.Content.ReadFromJsonAsync<ListDto>())!;
    }

    static JsonObject Info(JsonNode? duration, JsonNode? thumbnail) => new()
    {
        ["title"] = "Clip",
        ["duration"] = duration,
        ["thumbnail"] = thumbnail,
        ["formats"] = new JsonArray(new JsonObject { ["format_id"] = "mp4", ["ext"] = "mp4", ["height"] = 720 }),
    };

    [Fact]
    public async Task Yt_dlp_length_and_picture_are_passed_on()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario { Info = Info(204.5, "https://i.example.test/vi/abc/hq.jpg") });

        var list = await List(client, new { pageUrl = url });

        Assert.Equal(204.5, list.DurationSeconds);
        Assert.Equal("https://i.example.test/vi/abc/hq.jpg", list.Thumbnail);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///etc/passwd")]
    [InlineData("data:image/png;base64,AAAA")]
    [InlineData("not an address")]
    public async Task Only_a_web_address_is_a_picture(string thumbnail)
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario { Info = Info(-1, thumbnail) });

        var list = await List(client, new { pageUrl = url });

        Assert.Null(list.Thumbnail);
        Assert.Null(list.DurationSeconds); // a negative length is no length
    }

    [Fact]
    public async Task Unknown_length_and_picture_are_null_in_the_answer()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario { Info = Info(null, null) });

        var r = await client.PostAsJsonAsync("/api/formats", new { pageUrl = url });
        var body = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal(JsonValueKind.Null, body.GetProperty("durationSeconds").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("thumbnail").ValueKind);
    }

    static ServedFile Text(string body) => new() { Content = Encoding.UTF8.GetBytes(body), ContentType = "application/vnd.apple.mpegurl" };

    static string Media(int pieces, double seconds) =>
        "#EXTM3U\n#EXT-X-TARGETDURATION:6\n"
        + string.Concat(Enumerable.Range(0, pieces).Select(i => $"#EXTINF:{seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)},\ns{i}.ts\n"))
        + "#EXT-X-ENDLIST\n";

    [Fact]
    public async Task Hls_master_length_is_its_best_quality_pieces()
    {
        await using var server = new FileServer();
        var master = server.Serve("/w/master.m3u8", Text("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=900000,RESOLUTION=1280x720\n720.m3u8\n"));
        server.Serve("/w/720.m3u8", Text(Media(10, 5.5)));
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var list = await List(client, new { mediaUrl = master, kind = "hls" });

        Assert.Equal("app", list.Reader);
        Assert.Equal(55, list.DurationSeconds!.Value, 3);
        Assert.Null(list.Thumbnail);
    }

    [Fact]
    public async Task Hls_media_playlist_length_is_its_pieces()
    {
        await using var server = new FileServer();
        var url = server.Serve("/w/index.m3u8", Text(Media(3, 4)));
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var list = await List(client, new { mediaUrl = url, kind = "hls" });

        Assert.Equal("app", list.Reader);
        Assert.Equal(12, list.DurationSeconds);
    }

    [Fact]
    public async Task A_plain_file_read_by_the_App_has_no_length()
    {
        await using var server = new FileServer();
        var url = server.Serve("/w/clip.mp4", new ServedFile { Content = FileServer.RandomBytes(5000), ContentType = "video/mp4" });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var list = await List(client, new { mediaUrl = url, kind = "mp4" });

        Assert.Equal("app", list.Reader);
        Assert.Null(list.DurationSeconds);
    }
}
