using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DownloadManager.Tests.Support;
using FakeYtDlp;

namespace DownloadManager.Tests;

/// <summary>Create Download → Engine run → Done/Failed, List Downloads, persistence (ticket 02).</summary>
public class DownloadTests
{
    static async Task<JsonObject> Create(HttpClient client, string pageUrl, string title = "My Video", string formatId = "18",
        string? formatLabel = null)
    {
        var response = await client.PostAsJsonAsync("/api/downloads",
            new { pageUrl, formatId, formatLabel, title });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    static async Task<JsonArray> List(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonArray>("/api/downloads"))!;

    /// <summary>Polls List Downloads until the Download leaves Waiting/Downloading.</summary>
    static async Task<JsonObject> WaitUntilSettled(HttpClient client, long id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            var d = (await List(client)).Single(x => (long)x!["id"]! == id)!.AsObject();
            var state = (string)d["state"]!;
            if (state is not ("Waiting" or "Downloading")) return d;
            if (DateTime.UtcNow > deadline) Assert.Fail($"Download {id} still {state}");
            await Task.Delay(50);
        }
    }

    static long Id(JsonObject d) => (long)d["id"]!;

    [Fact]
    public async Task Created_download_reaches_done_with_file_in_download_folder()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario
        {
            Download = new FakeDownload { Ext = "mp4", TotalBytes = 4000, ProgressSteps = 4, StepDelayMs = 1 },
        });

        var created = await Create(client, url, title: "My Video", formatId: "18", formatLabel: "360p");

        Assert.Equal(url, (string)created["pageUrl"]!);
        Assert.Equal("My Video", (string)created["title"]!);
        Assert.Equal("18", (string)created["formatId"]!);
        Assert.Equal("360p", (string)created["formatLabel"]!);
        Assert.Contains((string)created["state"]!, new[] { "Waiting", "Downloading" });

        var done = await WaitUntilSettled(client, Id(created));

        Assert.Equal("Done", (string)done["state"]!);
        var expected = Path.Combine(app.DownloadFolder, "My Video.mp4");
        Assert.Equal(expected, (string)done["filePath"]!);
        Assert.Equal(4000, new FileInfo(expected).Length);
        Assert.Equal(100.0, (double)done["progressPercent"]!);
        Assert.Equal(4000, (long)done["downloadedBytes"]!);
        Assert.Equal(4000, (long)done["totalBytes"]!);
        Assert.Null(done["speedBytesPerSecond"]);
        Assert.Equal("18", YtDlpFake.Calls(url).Single()[Array.IndexOf(YtDlpFake.Calls(url).Single(), "-f") + 1]);
    }
}
