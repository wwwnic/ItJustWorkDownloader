using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using DownloadManager.App.Http;
using Microsoft.Extensions.DependencyInjection;
using DownloadManager.Tests.Support;
using FakeYtDlp;

namespace DownloadManager.Tests;

/// <summary>Page only where it helps (ticket fast-formats 02): Site Verdicts decide whether yt-dlp tries the page.</summary>
public class SiteVerdictTests
{
    sealed record ListDto(string Title, string SourceUrl, string Source, string Reader);

    static JsonObject Info(string title) => new()
    {
        ["title"] = title,
        ["formats"] = new JsonArray(new JsonObject { ["format_id"] = "22", ["ext"] = "mp4", ["vcodec"] = "avc1", ["acodec"] = "mp4a", ["height"] = 720 }),
    };

    static string Page(string site) => $"https://{site}/watch/{Guid.NewGuid():N}";

    static async Task<ListDto> List(HttpClient client, object body) =>
        (await (await client.PostAsJsonAsync("/api/formats", body)).Content.ReadFromJsonAsync<ListDto>())!;

    static string Hls(FileServer server) => server.Serve($"/{Guid.NewGuid():N}/index.m3u8", new ServedFile
    {
        Content = Encoding.UTF8.GetBytes("#EXTM3U\n#EXTINF:4,\na.ts\n#EXT-X-ENDLIST\n"),
        ContentType = "application/vnd.apple.mpegurl",
    });

    static bool NoGeneric(string[] args) => string.Join(' ', args).Contains("--use-extractors default,-generic");

    [Fact]
    public async Task Unknown_site_without_a_real_extractor_answers_with_the_media_url_and_is_not_tried_again()
    {
        await using var server = new FileServer();
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var page1 = Page("small-site.test");
        YtDlpFake.Register(page1, new FakeScenario { Info = Info("generic would find it"), GenericOnly = true });

        var first = await List(client, new { pageUrl = page1, mediaUrl = Hls(server), kind = "hls" });

        Assert.Equal(("media", "app"), (first.Source, first.Reader));
        Assert.True(NoGeneric(Assert.Single(YtDlpFake.Calls(page1)))); // no page download, no generic scan

        var page2 = Page("small-site.test");
        var second = await List(client, new { pageUrl = page2, mediaUrl = Hls(server), kind = "hls" });

        Assert.Equal(("media", "app"), (second.Source, second.Reader));
        Assert.Empty(YtDlpFake.Calls(page2)); // the site's verdict: media
    }

    [Fact]
    public async Task Unknown_site_with_a_real_extractor_answers_with_the_page_and_tries_it_first_next_time()
    {
        await using var server = new FileServer();
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var page1 = Page("big-site.test");
        YtDlpFake.Register(page1, new FakeScenario { Info = Info("From the page") });

        var first = await List(client, new { pageUrl = page1, mediaUrl = Hls(server), kind = "hls" });

        Assert.Equal(("page", "yt-dlp", "From the page"), (first.Source, first.Reader, first.Title));

        var page2 = Page("big-site.test");
        YtDlpFake.Register(page2, new FakeScenario { Info = Info("Again") });
        var media = YtDlpFake.UniqueUrl("media");
        var second = await List(client, new { pageUrl = page2, mediaUrl = media });

        Assert.Equal(("page", "Again"), (second.Source, second.Title));
        Assert.False(NoGeneric(Assert.Single(YtDlpFake.Calls(page2)))); // verdict page: tried as before
        Assert.Empty(YtDlpFake.Calls(media));
    }

    [Fact]
    public async Task Page_site_whose_page_fails_falls_back_to_the_media_url()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        app.Services.GetRequiredService<SiteVerdicts>().Set("big-site.test", SiteVerdict.Page);
        var page = Page("big-site.test");
        var media = YtDlpFake.UniqueUrl("media");
        YtDlpFake.Register(media, new FakeScenario { Info = Info("From media") });

        var r = await List(client, new { pageUrl = page, mediaUrl = media });

        Assert.Equal(("media", "yt-dlp", "From media"), (r.Source, r.Reader, r.Title));
        Assert.Single(YtDlpFake.Calls(page));
    }

    [Fact]
    public async Task Media_site_lists_the_media_url_with_yt_dlp_when_not_quick_and_skips_the_page()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        app.Services.GetRequiredService<SiteVerdicts>().Set("host-site.test", SiteVerdict.Media);
        var page = Page("host-site.test");
        var media = YtDlpFake.UniqueUrl("media");
        YtDlpFake.Register(page, new FakeScenario { Info = Info("page") });
        YtDlpFake.Register(media, new FakeScenario { Info = Info("From media") });

        var r = await List(client, new { pageUrl = page, mediaUrl = media, kind = "dash" });

        Assert.Equal(("media", "yt-dlp"), (r.Source, r.Reader));
        Assert.Empty(YtDlpFake.Calls(page));
    }

    [Fact]
    public async Task Page_alone_is_listed_with_every_extractor()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var page = Page("any-site.test");
        YtDlpFake.Register(page, new FakeScenario { Info = Info("Plain video on a page"), GenericOnly = true });

        var r = await List(client, new { pageUrl = page });

        Assert.Equal(("page", "yt-dlp"), (r.Source, r.Reader));
        Assert.False(NoGeneric(Assert.Single(YtDlpFake.Calls(page))));
    }

    [Fact]
    public async Task A_tab_showing_a_playlist_itself_is_read_by_the_App()
    {
        await using var server = new FileServer();
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = Hls(server);

        var r = await List(client, new { pageUrl = url });

        Assert.Equal(("page", "app", url), (r.Source, r.Reader, r.SourceUrl));
        Assert.Empty(YtDlpFake.Calls(url));
    }

    [Fact]
    public async Task At_most_three_yt_dlp_listings_run_at_once()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var urls = Enumerable.Range(0, 6).Select(_ => YtDlpFake.UniqueUrl("slow")).ToList();
        foreach (var u in urls) YtDlpFake.Register(u, new FakeScenario { Info = Info("slow"), InfoDelayMs = 1500 });

        var clock = Stopwatch.StartNew();
        await Task.WhenAll(urls.Select(u => client.PostAsJsonAsync("/api/formats", new { pageUrl = u })));

        Assert.True(clock.Elapsed >= TimeSpan.FromSeconds(2.9), $"6 listings of 1.5 s took {clock.Elapsed}: more than 3 ran at once");
    }

    sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void Verdicts_last_a_day_and_the_oldest_make_room()
    {
        var clock = new ManualClock();
        var v = new SiteVerdicts(clock);
        v.Set("a.test", SiteVerdict.Media);
        clock.Now += TimeSpan.FromHours(23);
        Assert.Equal(SiteVerdict.Media, v.Get("A.TEST"));
        clock.Now += TimeSpan.FromHours(2);
        Assert.Equal(SiteVerdict.Unknown, v.Get("a.test"));

        for (int i = 0; i < SiteVerdicts.MaxHosts; i++) { v.Set($"h{i}.test", SiteVerdict.Page); clock.Now += TimeSpan.FromSeconds(1); }
        v.Set("new.test", SiteVerdict.Media);
        Assert.Equal(SiteVerdict.Unknown, v.Get("h0.test"));
        Assert.Equal(SiteVerdict.Page, v.Get("h1.test"));
        Assert.Equal(SiteVerdict.Media, v.Get("new.test"));
    }
}
