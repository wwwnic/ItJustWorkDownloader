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
        var argv = YtDlpFake.Calls(url).Single();
        Assert.Equal("18", argv[Array.IndexOf(argv, "-f") + 1]);
        Assert.Equal("3", argv[Array.IndexOf(argv, "--concurrent-fragments") + 1]); // stream pieces fetched at once
    }

    [Fact]
    public async Task Media_url_only_download_fetches_the_media_url()
    {
        // Popup sends only mediaUrl when List Formats fell back to it.
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var media = YtDlpFake.UniqueUrl("media.m3u8");
        YtDlpFake.Register(media, new FakeScenario
        {
            Download = new FakeDownload { Ext = "mp4", TotalBytes = 1000, ProgressSteps = 1, StepDelayMs = 1 },
        });

        var response = await client.PostAsJsonAsync("/api/downloads", new { mediaUrl = media, formatId = "best", title = "From media" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<JsonObject>())!;

        var done = await WaitUntilSettled(client, Id(created));

        Assert.Equal("Done", (string)done["state"]!);
        Assert.Null(done["pageUrl"]);
        Assert.Equal(media, (string)done["mediaUrl"]!);
        Assert.Single(YtDlpFake.Calls(media));
    }

    [Fact]
    public async Task Progress_shows_while_downloading()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario
        {
            // 4 steps of 1000 bytes; Hang never sends the last one → 3000 of 4000.
            Download = new FakeDownload { TotalBytes = 4000, ProgressSteps = 4, StepDelayMs = 1, End = FakeEnd.Hang },
        });

        var id = Id(await Create(client, url));

        var d = await Poll(client, id, x => (long)x["downloadedBytes"]! == 3000);
        Assert.Equal("Downloading", (string)d["state"]!);
        Assert.Equal(75.0, (double)d["progressPercent"]!);
        Assert.Equal(4000, (long)d["totalBytes"]!);
        Assert.Equal(500000.5, (double)d["speedBytesPerSecond"]!);
    }

    [Fact]
    public async Task Merged_formats_count_bytes_across_streams()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario
        {
            // "video+audio": two 1000-byte streams, 2 steps each; Hang skips the very last step.
            Download = new FakeDownload { TotalBytes = 2000, Streams = 2, ProgressSteps = 2, StepDelayMs = 1, End = FakeEnd.Hang },
        });

        var id = Id(await Create(client, url, formatId: "137+140"));

        var d = await Poll(client, id, x => (long)x["downloadedBytes"]! == 1500);
        Assert.Equal(2000, (long)d["totalBytes"]!);
        Assert.Equal(75.0, (double)d["progressPercent"]!);
    }

    [Fact]
    public async Task Merged_formats_reach_done()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario
        {
            Download = new FakeDownload { TotalBytes = 2000, Streams = 2, ProgressSteps = 2, StepDelayMs = 1 },
        });

        var d = await WaitUntilSettled(client, Id(await Create(client, url, "Merged", formatId: "137+140")));

        Assert.Equal("Done", (string)d["state"]!);
        Assert.Equal(2000, new FileInfo((string)d["filePath"]!).Length);
    }

    [Fact]
    public async Task Unknown_total_uses_the_estimate()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario
        {
            Download = new FakeDownload { TotalBytes = 2000, TotalKnown = false, ProgressSteps = 2, StepDelayMs = 1, End = FakeEnd.Hang },
        });

        var id = Id(await Create(client, url));

        var d = await Poll(client, id, x => (long)x["downloadedBytes"]! == 1000);
        Assert.Equal(2000, (long)d["totalBytes"]!);
        Assert.Equal(50.0, (double)d["progressPercent"]!);
    }

    [Fact]
    public async Task Ytdlp_failure_makes_the_download_failed_with_its_error()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario
        {
            Download = new FakeDownload
            {
                StepDelayMs = 1, End = FakeEnd.Failure,
                Failure = new FakeFailure
                {
                    Stderr = "Deprecated Feature: Support for Python version 3.10 has been deprecated.\n" +
                             "ERROR: [youtube] abc: HTTP Error 403: Forbidden",
                    ExitCode = 1,
                },
            },
        });

        var d = await WaitUntilSettled(client, Id(await Create(client, url)));

        Assert.Equal("Failed", (string)d["state"]!);
        Assert.Equal("[youtube] abc: HTTP Error 403: Forbidden", (string)d["errorMessage"]!);
        Assert.Null(d["filePath"]);
    }

    [Fact]
    public async Task List_returns_all_downloads_newest_first()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var ids = new List<long>();
        foreach (var title in new[] { "First", "Second", "Third" })
        {
            var url = YtDlpFake.UniqueUrl();
            YtDlpFake.Register(url, new FakeScenario { Download = new FakeDownload { StepDelayMs = 1 } });
            ids.Add(Id(await Create(client, url, title)));
        }

        var list = await List(client);

        Assert.Equal(["Third", "Second", "First"], list.Select(x => (string)x!["title"]!));
        Assert.Equal(ids.AsEnumerable().Reverse(), list.Select(x => (long)x!["id"]!));
    }

    [Fact]
    public async Task Download_list_survives_app_restart()
    {
        var root = Path.Combine(Path.GetTempPath(), "dm-tests", Guid.NewGuid().ToString("N"));
        long id;
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario { Download = new FakeDownload { TotalBytes = 1234, StepDelayMs = 1 } });

        try
        {
            using (var first = new AppFactory(rootDir: root))
            {
                using var client = first.CreateAuthedClient();
                id = Id(await Create(client, url, "Keep me", formatLabel: "720p"));
                await WaitUntilSettled(client, id);
            }

            using var second = new AppFactory(writeSettings: false, rootDir: root);
            using var client2 = second.CreateAuthedClient();

            var d = (await List(client2)).Single()!.AsObject();

            Assert.Equal(id, Id(d));
            Assert.Equal("Done", (string)d["state"]!);
            Assert.Equal("Keep me", (string)d["title"]!);
            Assert.Equal("720p", (string)d["formatLabel"]!);
            Assert.Equal(url, (string)d["pageUrl"]!);
            Assert.Equal(1234, (long)d["totalBytes"]!);
            Assert.EndsWith("Keep me.mp4", (string)d["filePath"]!);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Theory]
    [InlineData("a/b\\c:d*e?f\"g<h>i|j", "a_b_c_d_e_f_g_h_i_j")]
    [InlineData("  Trailing dots...  ", "Trailing dots")]
    [InlineData("tab\there", "tab_here")]
    [InlineData("CON", "_CON")]
    [InlineData("", "video")]
    [InlineData("Héllo wörld ✓", "Héllo wörld ✓")]
    [InlineData("100% sure %(title)s", "100% sure %(title)s")]
    public async Task File_name_is_the_sanitised_title(string title, string expectedName)
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario { Download = new FakeDownload { Ext = "webm", StepDelayMs = 1 } });

        var d = await WaitUntilSettled(client, Id(await Create(client, url, title)));

        Assert.Equal("Done", (string)d["state"]!);
        Assert.Equal(Path.Combine(app.DownloadFolder, expectedName + ".webm"), (string)d["filePath"]!);
        Assert.True(File.Exists((string)d["filePath"]!));
    }

    [Fact]
    public async Task Name_clash_gets_a_numeric_suffix_and_never_overwrites()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        _ = app.Services; // started → download folder exists
        var existing = Path.Combine(app.DownloadFolder, "Clash.mkv");
        File.WriteAllText(existing, "keep me");

        var paths = new List<string>();
        for (int i = 0; i < 2; i++)
        {
            var url = YtDlpFake.UniqueUrl();
            YtDlpFake.Register(url, new FakeScenario { Download = new FakeDownload { StepDelayMs = 1 } });
            var d = await WaitUntilSettled(client, Id(await Create(client, url, "Clash")));
            paths.Add((string)d["filePath"]!);
        }

        Assert.Equal(Path.Combine(app.DownloadFolder, "Clash (1).mp4"), paths[0]);
        Assert.Equal(Path.Combine(app.DownloadFolder, "Clash (2).mp4"), paths[1]);
        Assert.Equal("keep me", File.ReadAllText(existing));
    }

    [Fact]
    public async Task Simultaneous_downloads_with_the_same_title_get_different_files()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var urls = new[] { YtDlpFake.UniqueUrl(), YtDlpFake.UniqueUrl() };
        foreach (var url in urls)
            YtDlpFake.Register(url, new FakeScenario { Download = new FakeDownload { ProgressSteps = 5, StepDelayMs = 50 } });

        // Both created before either file exists.
        var ids = new List<long>();
        foreach (var url in urls) ids.Add(Id(await Create(client, url, "Same")));
        var paths = new List<string>();
        foreach (var id in ids) paths.Add((string)(await WaitUntilSettled(client, id))["filePath"]!);

        Assert.Equal(
            [Path.Combine(app.DownloadFolder, "Same.mp4"), Path.Combine(app.DownloadFolder, "Same (1).mp4")],
            paths);
    }

    [Fact]
    public async Task Create_without_url_or_format_is_400()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var noUrl = await client.PostAsJsonAsync("/api/downloads", new { formatId = "18", title = "x" });
        var noFormat = await client.PostAsJsonAsync("/api/downloads", new { pageUrl = YtDlpFake.UniqueUrl(), title = "x" });

        Assert.Equal(HttpStatusCode.BadRequest, noUrl.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noFormat.StatusCode);
        Assert.Equal("bad_request", (string)(await noUrl.Content.ReadFromJsonAsync<JsonObject>())!["error"]!);
    }

    [Fact]
    public async Task Downloads_endpoints_need_the_token()
    {
        using var app = new AppFactory();
        using var client = app.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/downloads")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/api/downloads", new { pageUrl = "https://x.test", formatId = "18" })).StatusCode);
    }

    static async Task<JsonObject> Poll(HttpClient client, long id, Func<JsonObject, bool> until)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            var d = (await List(client)).Single(x => (long)x!["id"]! == id)!.AsObject();
            if (until(d)) return d;
            if (DateTime.UtcNow > deadline) Assert.Fail($"Download {id} never matched: {d.ToJsonString()}");
            await Task.Delay(50);
        }
    }
}
