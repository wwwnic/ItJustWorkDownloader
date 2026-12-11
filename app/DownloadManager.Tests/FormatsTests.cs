using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using DownloadManager.Tests.Support;
using FakeYtDlp;

namespace DownloadManager.Tests;

/// <summary>List Formats through the HTTP API (Seam A), yt-dlp faked (Seam B).</summary>
public class FormatsTests
{
    // Trimmed from real yt-dlp 2026.10.21 -J output for a YouTube video (worst → best order, as yt-dlp prints).
    static JsonObject YouTubeLikeInfo(string title = "Me at the zoo") => new()
    {
        ["title"] = title,
        ["formats"] = new JsonArray(
            Fmt("233", "mp4", vcodec: "none", acodec: null, note: "Default, low", protocol: "m3u8_native"),
            Fmt("139", "m4a", vcodec: "none", acodec: "mp4a.40.5", size: 117526, approx: 117524, note: "low"),
            Fmt("140", "m4a", vcodec: "none", acodec: "mp4a.40.2", size: 309288, approx: 309287, note: "medium"),
            Fmt("251", "webm", vcodec: "none", acodec: "opus", size: 252182, approx: 252180, note: "medium"),
            Fmt("269", "mp4", vcodec: "avc1.4D400B", acodec: "none", height: 144, protocol: "m3u8_native"),
            Fmt("160", "mp4", vcodec: "avc1.4D400B", acodec: "none", height: 144, size: 195278, note: "144p"),
            Fmt("229", "mp4", vcodec: "avc1.4D400C", acodec: "none", height: 240, protocol: "m3u8_native"),
            Fmt("395", "mp4", vcodec: "av01.0.00M.08", acodec: "none", height: 240, approx: 223778, note: "240p")),
    };

    // Real yt-dlp -J for a direct .mp4 (generic extractor): no codecs, no height, no size.
    static JsonObject DirectFileInfo(string title = "Big_Buck_Bunny_360_10s_1MB") => new()
    {
        ["title"] = title,
        ["formats"] = new JsonArray(new JsonObject { ["format_id"] = "mp4", ["ext"] = "mp4", ["protocol"] = "https" }),
    };

    static JsonObject Fmt(string id, string ext, string? vcodec, string? acodec, int? height = null,
        long? size = null, long? approx = null, string? note = null, string protocol = "https")
    {
        var o = new JsonObject { ["format_id"] = id, ["ext"] = ext, ["protocol"] = protocol };
        if (vcodec is not null) o["vcodec"] = vcodec;
        if (acodec is not null) o["acodec"] = acodec;
        if (height is not null) { o["height"] = height; o["width"] = height * 4 / 3; }
        o["filesize"] = size;
        o["filesize_approx"] = approx;
        if (note is not null) o["format_note"] = note;
        return o;
    }

    sealed record FormatDto(string Id, string Label, long? ApproxSizeBytes);
    sealed record FormatListDto(string Title, List<FormatDto> Formats);

    static async Task<HttpResponseMessage> ListFormats(HttpClient client, string? pageUrl, string? mediaUrl = null) =>
        await client.PostAsJsonAsync("/api/formats", new { pageUrl, mediaUrl });

    [Fact]
    public async Task Lists_title_and_formats_best_first_with_audio_only_last()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario { Info = YouTubeLikeInfo() });

        var response = await ListFormats(client, url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var list = (await response.Content.ReadFromJsonAsync<FormatListDto>())!;
        Assert.Equal("Me at the zoo", list.Title);
        Assert.Equal(["240p (mp4)", "144p (mp4)", "Audio only (webm)"], list.Formats.Select(f => f.Label));
    }
}
