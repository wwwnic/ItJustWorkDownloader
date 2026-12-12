using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DownloadManager.App.Downloads;
using DownloadManager.Tests.Support;
using FakeYtDlp;

namespace DownloadManager.Tests;

/// <summary>Pause / resume / retry and startup → Paused (ticket 06).</summary>
public class PauseResumeRetryTests
{
    const int Max = DownloadScheduler.MaxDownloading;

    /// <summary>Writes 750 of 1000 bytes into the .part, then hangs until killed.</summary>
    static FakeScenario Hang() => new()
    {
        Download = new FakeDownload { TotalBytes = 1000, ProgressSteps = 4, StepDelayMs = 1, End = FakeEnd.Hang },
    };

    static FakeScenario Success() => new()
    {
        Download = new FakeDownload { TotalBytes = 1000, ProgressSteps = 4, StepDelayMs = 1 },
    };

    static FakeScenario Failure() => new()
    {
        Download = new FakeDownload
        {
            TotalBytes = 1000, ProgressSteps = 2, StepDelayMs = 1, End = FakeEnd.Failure,
            Failure = new FakeFailure { Stderr = "ERROR: HTTP Error 503: Service Unavailable" },
        },
    };

    static async Task<(string Url, long Id)> Create(HttpClient client, FakeScenario scenario, string title = "t")
    {
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, scenario);
        var response = await client.PostAsJsonAsync("/api/downloads", new { pageUrl = url, formatId = "18", title });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (url, (long)(await response.Content.ReadFromJsonAsync<JsonObject>())!["id"]!);
    }

    static async Task<JsonObject> Get(HttpClient client, long id) =>
        (await client.GetFromJsonAsync<JsonArray>("/api/downloads"))!.Single(x => (long)x!["id"]! == id)!.AsObject();

    static async Task<string> State(HttpClient client, long id) => (string)(await Get(client, id))["state"]!;

    static async Task<JsonObject> WaitFor(HttpClient client, long id, Func<JsonObject, bool> until, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            var d = await Get(client, id);
            if (until(d)) return d;
            if (DateTime.UtcNow > deadline) Assert.Fail($"Download {id} never {what}: {d.ToJsonString()}");
            await Task.Delay(30);
        }
    }

    static Task<JsonObject> WaitForState(HttpClient client, long id, string state) =>
        WaitFor(client, id, d => (string)d["state"]! == state, "became " + state);

    /// <summary>Downloading with the hung fake's 750 bytes written.</summary>
    static Task<JsonObject> WaitUntilHung(HttpClient client, long id) =>
        WaitFor(client, id, d => (string)d["state"]! == "Downloading" && (long)d["downloadedBytes"]! == 750, "hung at 750 bytes");

    static Task<HttpResponseMessage> Act(HttpClient client, long id, string action) =>
        client.PostAsync($"/api/downloads/{id}/{action}", null);

    static async Task<JsonObject> ActOk(HttpClient client, long id, string action)
    {
        var response = await Act(client, id, action);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    [Fact]
    public async Task Pausing_a_downloading_download_stops_it_and_keeps_the_partial_file()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var (_, id) = await Create(client, Hang(), "Half");
        await WaitUntilHung(client, id);

        var paused = await ActOk(client, id, "pause");

        Assert.Equal("Paused", (string)paused["state"]!);
        Assert.Null(paused["speedBytesPerSecond"]);
        Assert.Equal("Paused", await State(client, id));
        var part = Assert.Single(Directory.GetFiles(app.DownloadFolder, "Half*.part"));
        Assert.Equal(750, new FileInfo(part).Length);
    }

    [Fact]
    public async Task Resuming_a_paused_download_continues_into_the_same_file()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var (url, id) = await Create(client, Hang(), "Resume me");
        await WaitUntilHung(client, id);
        await ActOk(client, id, "pause");
        YtDlpFake.Register(url, Success());

        var resumed = await ActOk(client, id, "resume");

        Assert.Contains((string)resumed["state"]!, new[] { "Waiting", "Downloading", "Done" });
        var done = await WaitForState(client, id, "Done");
        Assert.EndsWith("Resume me.mp4", (string)done["filePath"]!);
        Assert.Equal(1000, new FileInfo((string)done["filePath"]!).Length);
        Assert.Empty(Directory.GetFiles(app.DownloadFolder, "*.part"));
        var calls = YtDlpFake.Calls(url);
        Assert.Equal(2, calls.Count);
        Assert.Contains("--continue", calls[1]);
        Assert.Equal(OutputArg(calls[0]), OutputArg(calls[1])); // same -o → yt-dlp finds the .part
    }

    [Fact]
    public async Task Retrying_a_failed_download_runs_it_again_and_clears_the_error()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var (url, id) = await Create(client, Failure());
        var failed = await WaitForState(client, id, "Failed");
        Assert.Equal("HTTP Error 503: Service Unavailable", (string)failed["errorMessage"]!);
        YtDlpFake.Register(url, Success());

        var retried = await ActOk(client, id, "retry");

        Assert.NotEqual("Failed", (string)retried["state"]!);
        Assert.Null(retried["errorMessage"]);
        var done = await WaitForState(client, id, "Done");
        Assert.Null(done["errorMessage"]);
        Assert.Equal(2, YtDlpFake.Calls(url).Count);
    }

    [Fact]
    public async Task Pause_racing_a_clean_finish_leaves_it_done_and_is_409()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var (_, id) = await Create(client, new FakeScenario
        {
            Download = new FakeDownload { TotalBytes = 1000, ProgressSteps = 2, StepDelayMs = 1, LingerAfterExitMs = 2000 },
        }, "Racer");
        // yt-dlp has written the file and exited 0; its output is still open, so the Download is still Downloading.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!File.Exists(Path.Combine(app.DownloadFolder, "Racer.mp4")))
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("yt-dlp never wrote the file");
            await Task.Delay(20);
        }
        await Task.Delay(300);
        Assert.Equal("Downloading", await State(client, id));

        var response = await Act(client, id, "pause");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("Done", await State(client, id));
    }

    [Fact]
    public async Task Pausing_a_waiting_download_keeps_it_from_starting()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var busy = new List<long>();
        for (int i = 0; i < Max; i++) busy.Add((await Create(client, Hang())).Id);
        var (url, waiting) = await Create(client, Hang());

        var paused = await ActOk(client, waiting, "pause");
        await ActOk(client, busy[0], "pause"); // frees a slot

        Assert.Equal("Paused", (string)paused["state"]!);
        await Task.Delay(300);
        Assert.Equal("Paused", await State(client, waiting));
        Assert.Empty(YtDlpFake.Calls(url));
    }

    [Fact]
    public async Task Pausing_a_downloading_download_starts_the_oldest_waiting()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var busy = new List<long>();
        for (int i = 0; i < Max; i++) busy.Add((await Create(client, Hang())).Id);
        var (_, waiting) = await Create(client, Hang());
        Assert.Equal("Waiting", await State(client, waiting));

        await ActOk(client, busy[1], "pause");

        await WaitForState(client, waiting, "Downloading");
    }

    [Theory]
    [InlineData("resume")]
    [InlineData("retry")]
    public async Task Resumed_and_retried_downloads_go_to_the_back_of_the_waiting_order(string action)
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        // Oldest Download, made Paused or Failed while the 3 slots are busy.
        var (oldUrl, old) = await Create(client, action == "resume" ? Hang() : Failure());
        if (action == "resume") { await WaitUntilHung(client, old); await ActOk(client, old, "pause"); }
        else await WaitForState(client, old, "Failed");
        YtDlpFake.Register(oldUrl, Hang());
        var busy = new List<long>();
        for (int i = 0; i < Max; i++) busy.Add((await Create(client, Hang())).Id);
        var (newerUrl, newer) = await Create(client, Hang());

        Assert.Equal("Waiting", (string)(await ActOk(client, old, action))["state"]!);
        await ActOk(client, busy[0], "pause"); // one slot frees

        await WaitForState(client, newer, "Downloading");
        await Task.Delay(300);
        Assert.Equal("Waiting", await State(client, old));
        // The App first asks yt-dlp where the streams are, then yt-dlp downloads.
        for (int i = 0; i < 100 && YtDlpFake.Calls(newerUrl).Count == 0; i++) await Task.Delay(30);
        Assert.Single(YtDlpFake.Calls(newerUrl));
    }

    [Theory]
    [InlineData("Downloading", "resume")]
    [InlineData("Downloading", "retry")]
    [InlineData("Waiting", "resume")]
    [InlineData("Waiting", "retry")]
    [InlineData("Paused", "pause")]
    [InlineData("Paused", "retry")]
    [InlineData("Failed", "pause")]
    [InlineData("Failed", "resume")]
    [InlineData("Done", "pause")]
    [InlineData("Done", "resume")]
    [InlineData("Done", "retry")]
    public async Task Invalid_transition_is_409(string state, string action)
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        if (state == "Waiting") for (int i = 0; i < Max; i++) await Create(client, Hang());
        var (_, id) = await Create(client, state switch { "Done" => Success(), "Failed" => Failure(), _ => Hang() });
        if (state == "Paused") await ActOk(client, id, "pause");
        if (state is "Done" or "Failed") await WaitForState(client, id, state);
        Assert.Equal(state, await State(client, id));

        var response = await Act(client, id, action);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("invalid_transition", (string)body["error"]!);
        Assert.False(string.IsNullOrWhiteSpace((string?)body["message"]));
        Assert.Equal(state, await State(client, id));
    }

    [Theory]
    [InlineData("Downloading", "pause,play,delete")]
    [InlineData("Waiting", "pause,play,delete")]
    [InlineData("Paused", "resume,play,delete")]
    [InlineData("Failed", "retry,play,delete")]
    [InlineData("Done", "open-folder,play,delete")]
    public async Task Download_list_says_which_actions_each_download_allows(string state, string actions)
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        if (state == "Waiting") for (int i = 0; i < Max; i++) await Create(client, Hang());
        var (_, id) = await Create(client, state switch { "Done" => Success(), "Failed" => Failure(), _ => Hang() });
        if (state == "Paused") await ActOk(client, id, "pause");
        var d = await WaitForState(client, id, state);

        Assert.Equal(actions, string.Join(",", d["actions"]!.AsArray().Select(a => (string)a!)));
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("resume")]
    [InlineData("retry")]
    public async Task Unknown_download_is_404(string action)
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var response = await Act(client, 424242, action);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Downloading_and_waiting_downloads_come_back_paused_after_restart()
    {
        var root = Path.Combine(Path.GetTempPath(), "dm-tests", Guid.NewGuid().ToString("N"));
        var ids = new List<long>();
        var urls = new Dictionary<long, string>();
        long done;
        try
        {
            using (var first = new AppFactory(rootDir: root))
            {
                using var client = first.CreateAuthedClient();
                done = (await Create(client, Success())).Id;
                await WaitForState(client, done, "Done");
                for (int i = 0; i <= Max; i++)
                {
                    var (url, id) = await Create(client, Hang());
                    ids.Add(id);
                    urls[id] = url;
                }
                foreach (var id in ids.Take(Max)) await WaitUntilHung(client, id);
                Assert.Equal("Waiting", await State(client, ids[^1]));
            }

            using var second = new AppFactory(writeSettings: false, rootDir: root);
            using var client2 = second.CreateAuthedClient();

            foreach (var id in ids)
            {
                var d = await Get(client2, id);
                Assert.Equal("Paused", (string)d["state"]!);
                Assert.Null(d["speedBytesPerSecond"]);
            }
            Assert.Equal("Done", await State(client2, done));
            await Task.Delay(300);
            Assert.All(ids, id => Assert.Equal(id == ids[^1] ? 0 : 1, YtDlpFake.Calls(urls[id]).Count)); // nothing restarted
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public async Task Download_list_from_before_waiting_order_still_loads_and_resumes()
    {
        var root = Path.Combine(Path.GetTempPath(), "dm-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, Success());
        try
        {
            // Ticket 05 schema, one Paused row.
            using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(root, DownloadStore.FileName)};Pooling=False"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = $"""
                    CREATE TABLE downloads (
                        id INTEGER PRIMARY KEY AUTOINCREMENT, page_url TEXT NULL, media_url TEXT NULL, title TEXT NOT NULL,
                        format_id TEXT NOT NULL, format_label TEXT NOT NULL, state TEXT NOT NULL, progress_percent REAL NULL,
                        downloaded_bytes INTEGER NOT NULL, total_bytes INTEGER NULL, speed REAL NULL, file_path TEXT NULL,
                        error_message TEXT NULL, created_at TEXT NOT NULL, output_stem TEXT NOT NULL);
                    INSERT INTO downloads (page_url, title, format_id, format_label, state, downloaded_bytes, created_at, output_stem)
                    VALUES ('{url}', 'Old', '18', '18', 'Paused', 0, '2026-01-01T00:00:00.0000000Z', '{Path.Combine(root, "downloads", "Old")}');
                    """;
                cmd.ExecuteNonQuery();
            }
            using var app = new AppFactory(rootDir: root);
            using var client = app.CreateAuthedClient();

            var id = (long)(await client.GetFromJsonAsync<JsonArray>("/api/downloads"))!.Single()!["id"]!;
            await ActOk(client, id, "resume");

            await WaitForState(client, id, "Done");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public async Task Download_list_with_the_old_queue_order_column_still_loads_and_resumes()
    {
        var root = Path.Combine(Path.GetTempPath(), "dm-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, Success());
        try
        {
            // Ticket 06-08 schema (column queue_order), one Paused row.
            using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(root, DownloadStore.FileName)};Pooling=False"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = $"""
                    CREATE TABLE downloads (
                        id INTEGER PRIMARY KEY AUTOINCREMENT, page_url TEXT NULL, media_url TEXT NULL, title TEXT NOT NULL,
                        format_id TEXT NOT NULL, format_label TEXT NOT NULL, state TEXT NOT NULL, progress_percent REAL NULL,
                        downloaded_bytes INTEGER NOT NULL, total_bytes INTEGER NULL, speed REAL NULL, file_path TEXT NULL,
                        error_message TEXT NULL, created_at TEXT NOT NULL, output_stem TEXT NOT NULL,
                        queue_order INTEGER NOT NULL DEFAULT 0);
                    INSERT INTO downloads (page_url, title, format_id, format_label, state, downloaded_bytes, created_at, output_stem, queue_order)
                    VALUES ('{url}', 'Old', '18', '18', 'Paused', 0, '2026-01-01T00:00:00.0000000Z', '{Path.Combine(root, "downloads", "Old")}', 7);
                    """;
                cmd.ExecuteNonQuery();
            }
            using var app = new AppFactory(rootDir: root);
            using var client = app.CreateAuthedClient();

            var id = (long)(await client.GetFromJsonAsync<JsonArray>("/api/downloads"))!.Single()!["id"]!;
            await ActOk(client, id, "resume");

            await WaitForState(client, id, "Done");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    static string OutputArg(string[] argv) => argv[Array.IndexOf(argv, "-o") + 1];
}
