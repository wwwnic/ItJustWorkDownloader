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
    [Fact]
    public void Duration_is_kept_but_estimated_and_merged_sizes_are_not_exact()
    {
        var info = YouTubeLikeInfo();
        info["duration"] = 42.5;
        var list = DownloadManager.App.Engine.FormatParser.Parse(info.ToJsonString());
        Assert.All(list.Formats, f => Assert.Equal(42.5, f.DurationSeconds));
        Assert.False(list.Formats[0].SizeIsExact);
        Assert.False(list.Formats[1].SizeIsExact);
        Assert.True(list.Formats[2].SizeIsExact);
    }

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

    // HLS master playlist: each variant carries video + audio together, no separate audio stream.
    static JsonObject CombinedHlsInfo() => new()
    {
        ["title"] = "Live clip",
        ["formats"] = new JsonArray(
            Fmt("hls-800", "mp4", vcodec: "avc1.4d401e", acodec: "mp4a.40.2", height: 360, protocol: "m3u8_native"),
            Fmt("hls-2500", "mp4", vcodec: "avc1.64001f", acodec: "mp4a.40.2", height: 720, protocol: "m3u8_native")),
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

    [Fact]
    public async Task Video_only_formats_get_best_audio_merged_and_sizes_add_up()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario { Info = YouTubeLikeInfo() });

        var list = (await (await ListFormats(client, url)).Content.ReadFromJsonAsync<FormatListDto>())!;

        Assert.Equal(
            [
                new FormatDto("395+251", "240p (mp4)", 223778 + 252182),
                new FormatDto("160+251", "144p (mp4)", 195278 + 252182),
                new FormatDto("251", "Audio only (webm)", 252182),
            ],
            list.Formats);
    }

    [Fact]
    public async Task Direct_file_lists_its_single_format_then_audio_only()
    {
        // No audio-only stream in a plain .mp4: the audio-only Format extracts the sound from the file.
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl("file.mp4");
        YtDlpFake.Register(url, new FakeScenario { Info = DirectFileInfo() });

        var list = (await (await ListFormats(client, url)).Content.ReadFromJsonAsync<FormatListDto>())!;

        Assert.Equal("Big_Buck_Bunny_360_10s_1MB", list.Title);
        Assert.Equal(["Original (mp4)", "Audio only"], list.Formats.Select(f => f.Label));
        Assert.Equal("mp4", list.Formats[0].Id);
    }

    [Fact]
    public async Task Combined_streams_without_separate_audio_still_offer_audio_only()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl("master.m3u8");
        YtDlpFake.Register(url, new FakeScenario { Info = CombinedHlsInfo() });

        var list = (await (await ListFormats(client, url)).Content.ReadFromJsonAsync<FormatListDto>())!;

        Assert.Equal(["720p (mp4)", "360p (mp4)", "Audio only"], list.Formats.Select(f => f.Label));
    }

    [Fact]
    public async Task Audio_only_from_a_file_without_separate_audio_downloads_just_the_sound()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl("file.mp4");
        YtDlpFake.Register(url, new FakeScenario
        {
            Info = DirectFileInfo(),
            Download = new FakeDownload { Ext = "m4a", StepDelayMs = 1 }, // yt-dlp's extracted audio file
        });
        var audioOnly = (await (await ListFormats(client, url)).Content.ReadFromJsonAsync<FormatListDto>())!.Formats[^1];

        var created = await client.PostAsJsonAsync("/api/downloads",
            new { pageUrl = url, formatId = audioOnly.Id, formatLabel = audioOnly.Label, title = "Sound" });
        var id = (long)(await created.Content.ReadFromJsonAsync<JsonObject>())!["id"]!;
        var done = await WaitForDone(client, id);

        Assert.EndsWith("Sound.m4a", (string)done["filePath"]!);
        var argv = YtDlpFake.Calls(url).Last();
        Assert.True(argv.Contains("-x") || argv.Contains("--extract-audio"), string.Join(" ", argv));
        Assert.DoesNotContain(audioOnly.Id, argv);
    }

    static async Task<JsonObject> WaitForDone(HttpClient client, long id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            var d = (await client.GetFromJsonAsync<JsonArray>("/api/downloads"))!.Single(x => (long)x!["id"]! == id)!.AsObject();
            if ((string)d["state"]! == "Done") return d;
            if (DateTime.UtcNow > deadline || (string)d["state"]! == "Failed") Assert.Fail($"Download never Done: {d.ToJsonString()}");
            await Task.Delay(30);
        }
    }

    [Fact]
    public async Task Page_url_failing_falls_back_to_media_url()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var page = YtDlpFake.UniqueUrl("page"); // no scenario → yt-dlp "Unsupported URL"
        var media = YtDlpFake.UniqueUrl("media.m3u8");
        YtDlpFake.Register(media, new FakeScenario { Info = YouTubeLikeInfo("From media") });

        var response = await ListFormats(client, page, media);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("From media", (await response.Content.ReadFromJsonAsync<FormatListDto>())!.Title);
        Assert.Single(YtDlpFake.Calls(page));
    }

    [Fact]
    public async Task Says_which_url_yielded_the_formats()
    {
        // Create Download must get the URL that worked, so the popup echoes it back.
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var page = YtDlpFake.UniqueUrl("page");
        var media = YtDlpFake.UniqueUrl("media.m3u8");
        var goodPage = YtDlpFake.UniqueUrl("good-page").Replace("fake.test", "other-site.test"); // another site: no verdict yet
        YtDlpFake.Register(media, new FakeScenario { Info = YouTubeLikeInfo() });
        YtDlpFake.Register(goodPage, new FakeScenario { Info = YouTubeLikeInfo() });

        var fallback = JsonDocument.Parse(await (await ListFormats(client, page, " " + media + " ")).Content.ReadAsStringAsync()).RootElement;
        var direct = JsonDocument.Parse(await (await ListFormats(client, goodPage, media)).Content.ReadAsStringAsync()).RootElement;

        Assert.Equal("media", fallback.GetProperty("source").GetString());
        Assert.Equal(media, fallback.GetProperty("sourceUrl").GetString());
        Assert.Equal("page", direct.GetProperty("source").GetString());
        Assert.Equal(goodPage, direct.GetProperty("sourceUrl").GetString());
    }

    [Fact]
    public async Task Page_url_working_does_not_try_media_url()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var page = YtDlpFake.UniqueUrl("page");
        var media = YtDlpFake.UniqueUrl("media.mp4");
        YtDlpFake.Register(page, new FakeScenario { Info = YouTubeLikeInfo("From page") });
        YtDlpFake.Register(media, new FakeScenario { Info = DirectFileInfo("From media") });

        var response = await ListFormats(client, page, media);

        Assert.Equal("From page", (await response.Content.ReadFromJsonAsync<FormatListDto>())!.Title);
        Assert.Empty(YtDlpFake.Calls(media));
    }

    [Fact]
    public async Task Page_url_with_no_formats_falls_back_to_media_url()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var page = YtDlpFake.UniqueUrl("page");
        var media = YtDlpFake.UniqueUrl("media.mp4");
        YtDlpFake.Register(page, new FakeScenario { Info = new JsonObject { ["title"] = "Empty", ["formats"] = new JsonArray() } });
        YtDlpFake.Register(media, new FakeScenario { Info = DirectFileInfo("From media") });

        var response = await ListFormats(client, page, media);

        Assert.Equal("From media", (await response.Content.ReadFromJsonAsync<FormatListDto>())!.Title);
    }

    [Fact]
    public async Task Both_urls_failing_is_not_supported()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var page = YtDlpFake.UniqueUrl("page");
        var media = YtDlpFake.UniqueUrl("media.mp4");
        YtDlpFake.Register(media, new FakeScenario { InfoFailure = new() { Stderr = "ERROR: [generic] media: 403 Forbidden", ExitCode = 1 } });

        var response = await ListFormats(client, page, media);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("not_supported", body.GetProperty("error").GetString());
        Assert.Contains("403 Forbidden", body.GetProperty("message").GetString());
        // Page with real extractors only, media, then the page with the generic extractor as a last try.
        Assert.Equal(2, YtDlpFake.Calls(page).Count);
        Assert.Contains("-generic", string.Join(" ", YtDlpFake.Calls(page)[0]));
        Assert.DoesNotContain("--use-extractors", YtDlpFake.Calls(page)[1]);
        Assert.Single(YtDlpFake.Calls(media));
    }

    [Fact]
    public async Task No_url_is_400()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var response = await ListFormats(client, null, " ");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Without_token_is_401_and_yt_dlp_is_not_run()
    {
        using var app = new AppFactory();
        using var client = app.CreateClient();
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario { Info = YouTubeLikeInfo() });

        var response = await ListFormats(client, url);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(YtDlpFake.Calls(url));
    }
}
