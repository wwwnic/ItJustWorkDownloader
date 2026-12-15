using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DownloadManager.App.Downloads;
using DownloadManager.Tests.Support;
using FakeYtDlp;

namespace DownloadManager.Tests;

/// <summary>Max 3 Downloading at once; extra Downloads wait and start in the order added (ticket 05).</summary>
public class MaxDownloadingTests
{
    const int Max = DownloadScheduler.MaxDownloading;

    static readonly FakeScenario Hang = new()
    {
        Download = new FakeDownload { ProgressSteps = 1, StepDelayMs = 1, End = FakeEnd.Hang },
    };

    /// <summary>Takes a slot for about a second, then ends with <paramref name="end"/>.</summary>
    static FakeScenario Slow(FakeEnd end) => new()
    {
        Download = new FakeDownload { ProgressSteps = 10, StepDelayMs = 100, End = end },
    };

    static async Task<(string Url, long Id, string State)> Create(HttpClient client, FakeScenario scenario)
    {
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, scenario);
        var response = await client.PostAsJsonAsync("/api/downloads", new { pageUrl = url, formatId = "18", title = "t" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var d = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        return (url, (long)d["id"]!, (string)d["state"]!);
    }

    static async Task<string> State(HttpClient client, long id) =>
        (string)(await client.GetFromJsonAsync<JsonArray>("/api/downloads"))!
            .Single(x => (long)x!["id"]! == id)!["state"]!;

    static async Task WaitForState(HttpClient client, long id, string state)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        string now;
        while ((now = await State(client, id)) != state)
        {
            if (DateTime.UtcNow > deadline) Assert.Fail($"Download {id} is {now}, expected {state}");
            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task Changing_limit_fills_slots_and_lowering_it_keeps_active_transfers()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        async Task Limit(int maxDownloads) =>
            (await client.PutAsJsonAsync("/api/settings", new { maxDownloads })).EnsureSuccessStatusCode();
        await Limit(1);
        var first = await Create(client, Hang);
        var second = await Create(client, Hang);
        Assert.Equal("Waiting", second.State);
        await Limit(2);
        await WaitForState(client, second.Id, "Downloading");
        await Limit(1);
        var third = await Create(client, Hang);
        Assert.Equal("Waiting", third.State);
        Assert.Equal("Downloading", await State(client, first.Id));
        Assert.Equal("Downloading", await State(client, second.Id));
        await client.PostAsync($"/api/downloads/{first.Id}/pause", null);
        Assert.Equal("Waiting", await State(client, third.Id));
        await client.PostAsync($"/api/downloads/{second.Id}/pause", null);
        await WaitForState(client, third.Id, "Downloading");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/settings", new { maxDownloads = 0 })).StatusCode);
        Assert.Equal(1, (int)(await client.GetFromJsonAsync<JsonObject>("/api/settings"))!["maxDownloads"]!);
    }

    [Fact]
    public void Max_is_three()
    {
        Assert.Equal(3, Max);
    }

    [Fact]
    public async Task Download_created_while_three_are_downloading_is_waiting()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var busy = new List<(string Url, long Id, string State)>();
        for (int i = 0; i < Max; i++) busy.Add(await Create(client, Hang));

        var extra = await Create(client, Hang);

        Assert.All(busy, b => Assert.Equal("Downloading", b.State));
        Assert.Equal("Waiting", extra.State);
        await Task.Delay(300);
        Assert.Equal("Waiting", await State(client, extra.Id));
        Assert.Empty(YtDlpFake.Calls(extra.Url)); // yt-dlp never started for it
    }

    [Theory]
    [InlineData(FakeEnd.Success)]
    [InlineData(FakeEnd.Failure)]
    public async Task Oldest_waiting_starts_when_a_slot_frees(FakeEnd end)
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var freesUp = await Create(client, Slow(end));
        for (int i = 1; i < Max; i++) await Create(client, Hang);
        var first = await Create(client, Hang);
        var second = await Create(client, Hang);
        var third = await Create(client, Hang);
        Assert.Equal(["Waiting", "Waiting", "Waiting"], new[] { first.State, second.State, third.State });

        await WaitForState(client, freesUp.Id, end == FakeEnd.Success ? "Done" : "Failed");
        await WaitForState(client, first.Id, "Downloading");

        await Task.Delay(300);
        Assert.Equal("Waiting", await State(client, second.Id));
        Assert.Equal("Waiting", await State(client, third.Id));
        for (int i = 0; i < 100 && YtDlpFake.Calls(first.Url).Count == 0; i++) await Task.Delay(30); // asked where its streams are first
        Assert.Single(YtDlpFake.Calls(first.Url));
        Assert.Empty(YtDlpFake.Calls(second.Url));
        Assert.Empty(YtDlpFake.Calls(third.Url));
    }
}
