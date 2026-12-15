using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DownloadManager.Tests.Support;
using FakeYtDlp;

namespace DownloadManager.Tests;

/// <summary>Create Download for a video already in the Download List → 409 unless force (ticket 08).</summary>
public class DuplicateTests
{
    static Task<HttpResponseMessage> Post(HttpClient client, object body) =>
        client.PostAsJsonAsync("/api/downloads", body);

    static async Task<JsonObject> Json(HttpResponseMessage r) =>
        (await r.Content.ReadFromJsonAsync<JsonObject>())!;

    static async Task<JsonObject> WaitFor(HttpClient client, long id, string state)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            var list = (await client.GetFromJsonAsync<JsonArray>("/api/downloads"))!;
            var d = list.Single(x => (long)x!["id"]! == id)!.AsObject();
            if ((string)d["state"]! == state) return d;
            if (DateTime.UtcNow > deadline) Assert.Fail($"Download {id} never {state}: {d.ToJsonString()}");
            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task Older_completed_video_can_match_by_final_size_title_and_resolution()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario { Download = new FakeDownload { StepDelayMs = 1 } });
        const string title = "An old clip";
        const string formatLabel = "720p (mp4)";
        var first = await Json(await Post(client, new { mediaUrl = url, title, formatLabel, formatId = "best" }));
        var saved = await WaitFor(client, (long)first["id"]!, "Done");
        var response = await Post(client, new
        {
            mediaUrl = YtDlpFake.UniqueUrl(), title, formatLabel, formatId = "best",
            sourceSizeBytes = (long)saved["totalBytes"]!, sizeIsExact = true
        });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.True((bool)(await Json(response))["previous"]!["possible"]!);
    }

    [Theory]
    [InlineData(600d, 602d, false)]
    [InlineData(null, null, true)]
    public async Task Changed_media_address_gives_an_optional_reminder(double? before, double? after, bool exact)
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var firstUrl = YtDlpFake.UniqueUrl();
        var secondUrl = YtDlpFake.UniqueUrl();
        foreach (var url in new[] { firstUrl, secondUrl })
            YtDlpFake.Register(url, new FakeScenario { Download = new FakeDownload { StepDelayMs = 1 } });

        object Body(string url, double? seconds, bool force = false) => new
        {
            mediaUrl = url, formatId = "best", formatLabel = "720p (mp4)", title = "The Long Walk",
            watchPageUrl = "https://catalog.example/watch/8", durationSeconds = seconds,
            sourceSizeBytes = exact ? 5000000 : (long?)null, sizeIsExact = exact, force
        };
        var first = await Json(await Post(client, Body(firstUrl, before)));
        var saved = await WaitFor(client, (long)first["id"]!, "Done");
        var reminder = await Post(client, Body(secondUrl, after));
        Assert.Equal(HttpStatusCode.Conflict, reminder.StatusCode);
        var body = await Json(reminder);
        Assert.True((bool)body["previous"]!["possible"]!);
        Assert.Equal((long)first["id"]!, (long)body["download"]!["id"]!);
        var forced = await Post(client, Body(secondUrl, after, true));
        Assert.Equal(HttpStatusCode.Created, forced.StatusCode);
        var second = await WaitFor(client, (long)(await Json(forced))["id"]!, "Done");
        File.Delete((string)saved["filePath"]!);
        File.Delete((string)second["filePath"]!);
        var third = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(third, new FakeScenario { Download = new FakeDownload { StepDelayMs = 1 } });
        Assert.Equal(HttpStatusCode.Created, (await Post(client, Body(third, after))).StatusCode);
    }

    [Theory]
    [InlineData(FakeEnd.Success, "Done")]
    [InlineData(FakeEnd.Failure, "Failed")]
    [InlineData(FakeEnd.Hang, "Downloading")]
    public async Task Same_page_url_without_force_is_409_with_the_existing_download(FakeEnd end, string state)
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario { Download = new FakeDownload { StepDelayMs = 1, End = end } });
        var first = await Json(await Post(client, new { pageUrl = url, formatId = "18", title = "Original" }));
        await WaitFor(client, (long)first["id"]!, state);

        var again = await Post(client, new { pageUrl = url, formatId = "22", title = "Again" });

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var body = await Json(again);
        Assert.Equal("duplicate", (string)body["error"]!);
        Assert.False(string.IsNullOrWhiteSpace((string)body["message"]!));
        var existing = body["download"]!.AsObject();
        Assert.Equal((long)first["id"]!, (long)existing["id"]!);
        Assert.Equal("Original", (string)existing["title"]!);
        Assert.Equal(state, (string)existing["state"]!);
        Assert.Single((await client.GetFromJsonAsync<JsonArray>("/api/downloads"))!);
    }

    [Fact]
    public async Task Same_page_url_with_force_creates_a_new_download()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario { Download = new FakeDownload { StepDelayMs = 1 } });
        var first = await Json(await Post(client, new { pageUrl = url, formatId = "18", title = "Twice" }));

        var forced = await Post(client, new { pageUrl = url, formatId = "18", title = "Twice", force = true });

        Assert.Equal(HttpStatusCode.Created, forced.StatusCode);
        var second = await Json(forced);
        Assert.NotEqual((long)first["id"]!, (long)second["id"]!);
        Assert.Equal(2, (await client.GetFromJsonAsync<JsonArray>("/api/downloads"))!.Count);
    }

    [Fact]
    public async Task Embedded_video_keeps_the_watch_page_but_downloads_and_matches_by_media()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var media = YtDlpFake.UniqueUrl();
        const string page = "https://catalog.example/watch?id=42#episode";
        YtDlpFake.Register(media, new FakeScenario { Download = new FakeDownload { StepDelayMs = 1 } });
        var first = await Json(await Post(client, new { mediaUrl = media, watchPageUrl = page, formatId = "best" }));
        var saved = await WaitFor(client, (long)first["id"]!, "Done");
        Assert.Equal(page, (string?)saved["watchPageUrl"]);
        Assert.Equal(media, (string?)saved["mediaUrl"]);
        Assert.Null(saved["pageUrl"]);
        var again = await Post(client, new { mediaUrl = media, formatId = "best" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Same_media_url_without_page_url_is_409()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var media = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(media, new FakeScenario { Download = new FakeDownload { StepDelayMs = 1 } });
        var first = await Json(await Post(client, new { mediaUrl = media, formatId = "best" }));

        var again = await Post(client, new { mediaUrl = media, formatId = "best" });

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal((long)first["id"]!, (long)(await Json(again))["download"]!["id"]!);
    }

    [Fact]
    public async Task Different_page_with_the_same_media_url_is_not_a_duplicate()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var media = "https://cdn.test/shared.m3u8";
        var pageA = YtDlpFake.UniqueUrl();
        var pageB = YtDlpFake.UniqueUrl();
        foreach (var p in new[] { pageA, pageB })
            YtDlpFake.Register(p, new FakeScenario { Download = new FakeDownload { StepDelayMs = 1 } });
        await Post(client, new { pageUrl = pageA, mediaUrl = media, formatId = "18" });

        var other = await Post(client, new { pageUrl = pageB, mediaUrl = media, formatId = "18" });

        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
    }

    [Fact]
    public async Task Url_is_compared_after_trimming_and_dropping_the_fragment()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario { Download = new FakeDownload { StepDelayMs = 1 } });
        await Post(client, new { pageUrl = url, formatId = "18" });

        var again = await Post(client, new { pageUrl = "  " + url + "#t=42 ", formatId = "18" });

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }
}
