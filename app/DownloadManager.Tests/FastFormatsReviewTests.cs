using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using DownloadManager.App.Downloads;
using DownloadManager.Tests.Support;
using FakeYtDlp;

namespace DownloadManager.Tests;

/// <summary>Fixes from the code review of fast formats (Quick Formats, Site Verdicts).</summary>
public class FastFormatsReviewTests
{
    sealed record ListDto(string Title, string SourceUrl, string Source, string Reader);

    static JsonObject Info(string title) => new()
    {
        ["title"] = title,
        ["formats"] = new JsonArray(new JsonObject { ["format_id"] = "22", ["ext"] = "mp4", ["vcodec"] = "avc1", ["acodec"] = "mp4a", ["height"] = 720 }),
    };

    static string Page(string site) => $"https://{site}/watch/{Guid.NewGuid():N}";

    static string Playlist(FileServer server, string text, long? bytesPerSecond = null) => server.Serve($"/{Guid.NewGuid():N}/index.m3u8",
        new ServedFile { Content = Encoding.UTF8.GetBytes(text), ContentType = "application/vnd.apple.mpegurl", BytesPerSecond = bytesPerSecond });

    const string Media = "#EXTM3U\n#EXTINF:4,\na.ts\n#EXT-X-ENDLIST\n";

    [Fact]
    public async Task Page_answering_while_the_quick_read_is_still_going_gives_the_page_formats()
    {
        await using var server = new FileServer();
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var page = Page("fast-extractor.test");
        YtDlpFake.Register(page, new FakeScenario { Info = Info("From the page") });
        // ~4 s to read the playlist: the page answers first and the quick read is cancelled.
        var slow = Playlist(server, Media + new string('#', 4000) + "\n", bytesPerSecond: 1000);

        var r = await client.PostAsJsonAsync("/api/formats", new { pageUrl = page, mediaUrl = slow, kind = "hls" });

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var list = (await r.Content.ReadFromJsonAsync<ListDto>())!;
        Assert.Equal(("page", "From the page"), (list.Source, list.Title));
    }

    [Fact]
    public async Task Cookies_stay_with_the_master_playlist_host()
    {
        await using var server = new FileServer();
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var variantPath = $"/{Guid.NewGuid():N}/720.m3u8";
        server.Serve(variantPath, new ServedFile { Content = Encoding.UTF8.GetBytes(Media), ContentType = "application/vnd.apple.mpegurl" });
        var otherHost = server.BaseUrl.Replace("127.0.0.1", "localhost") + variantPath;
        var master = Playlist(server, $"#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=2000000,RESOLUTION=1280x720\n{otherHost}\n");

        var r = await client.PostAsJsonAsync("/api/formats", new { mediaUrl = master, kind = "hls", cookies = "session=secret" });

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("app", (await r.Content.ReadFromJsonAsync<ListDto>())!.Reader);
        Assert.Equal("session=secret", Assert.Single(server.Requests(new Uri(master).AbsolutePath)).Cookie);
        Assert.All(server.Requests(variantPath), q => Assert.Null(q.Cookie));
        Assert.NotEmpty(server.Requests(variantPath));
    }

    [Fact]
    public async Task A_real_extractor_failing_does_not_mark_the_site_as_media()
    {
        await using var server = new FileServer();
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var privateVideo = Page("supported-site.test");
        YtDlpFake.Register(privateVideo, new FakeScenario
        {
            HasExtractor = true,
            InfoFailure = new FakeFailure { Stderr = "ERROR: [site] abc: This video is private" },
        });

        var first = await client.PostAsJsonAsync("/api/formats", new { pageUrl = privateVideo, mediaUrl = Playlist(server, Media), kind = "hls" });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode); // the media URL still answers

        var next = Page("supported-site.test");
        YtDlpFake.Register(next, new FakeScenario { Info = Info("Public video") });
        var list = (await (await client.PostAsJsonAsync("/api/formats", new { pageUrl = next, mediaUrl = Playlist(server, Media), kind = "hls" }))
            .Content.ReadFromJsonAsync<ListDto>())!;

        Assert.Equal(("page", "Public video"), (list.Source, list.Title)); // still tried first: verdict not "media"
    }

    [Fact]
    public async Task Page_verdict_site_with_both_failing_shows_the_media_error()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var good = Page("page-site.test");
        YtDlpFake.Register(good, new FakeScenario { Info = Info("ok") });
        await client.PostAsJsonAsync("/api/formats", new { pageUrl = good, mediaUrl = YtDlpFake.UniqueUrl("m") }); // verdict: page

        var bad = Page("page-site.test");
        var media = YtDlpFake.UniqueUrl("media");
        YtDlpFake.Register(bad, new FakeScenario { HasExtractor = true, InfoFailure = new FakeFailure { Stderr = "ERROR: page says no" } });
        YtDlpFake.Register(media, new FakeScenario { InfoFailure = new FakeFailure { Stderr = "ERROR: HTTP Error 403: Forbidden" } });

        var r = await client.PostAsJsonAsync("/api/formats", new { pageUrl = bad, mediaUrl = media });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode);
        Assert.Contains("403", (string)(await r.Content.ReadFromJsonAsync<JsonObject>())!["message"]!);
    }

    [Fact]
    public void Files_of_a_download_with_a_format_selector_include_yt_dlp_partials_named_after_the_chosen_format()
    {
        var folder = Path.Combine(Path.GetTempPath(), "dm-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var names = new[] { "Clip.fhls-2128.mp4.part", "Clip.faud-English.mp4.part-Frag3", "Clip.temp.mp4", "Clip.mp4.ytdl", "Clip.zip" };
            foreach (var f in names) File.WriteAllText(Path.Combine(folder, f), "x");

            var files = FileNames.FilesOf(Path.Combine(folder, "Clip"), "bv*[height=720]+ba/b[height=720]", null, [], [Path.Combine(folder, "Clip.zip")]);

            Assert.Equal(names[..4].Select(n => Path.Combine(folder, n)).Order(), files.Order());
            // A concrete id keeps the narrow match.
            Assert.DoesNotContain(Path.Combine(folder, "Clip.fhls-2128.mp4.part"), FileNames.FilesOf(Path.Combine(folder, "Clip"), "18", null, []));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
