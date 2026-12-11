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
