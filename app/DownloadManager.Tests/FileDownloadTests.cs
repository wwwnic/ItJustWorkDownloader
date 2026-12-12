using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DownloadManager.App.Downloads;
using DownloadManager.Tests.Support;
using FakeYtDlp;

namespace DownloadManager.Tests;

/// <summary>File Downloads over one connection: Create File Download, naming, states, actions (file-downloads 01).</summary>
public class FileDownloadTests
{
    internal static async Task<HttpResponseMessage> PostFile(HttpClient client, object body) =>
        await client.PostAsJsonAsync("/api/downloads/file", body);

    internal static async Task<JsonObject> CreateFile(HttpClient client, string url, string? fileName = null,
        string? cookies = null, string? referrer = null, string? userAgent = null, string? pageUrl = null, bool force = false)
    {
        // force: the same URL again on purpose (otherwise the "already downloaded" check answers 409).
        var response = await PostFile(client, new { url, fileName, cookies, referrer, userAgent, pageUrl, force });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    internal static async Task<JsonArray> List(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonArray>("/api/downloads"))!;

    internal static async Task<JsonObject> Get(HttpClient client, long id) =>
        (await List(client)).Single(x => (long)x!["id"]! == id)!.AsObject();

    internal static async Task<JsonObject> WaitFor(HttpClient client, long id, Func<JsonObject, bool> until, string what,
        int seconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            var d = await Get(client, id);
            if (until(d)) return d;
            if (DateTime.UtcNow > deadline) Assert.Fail($"Download {id} never {what}: {d.ToJsonString()}");
            await Task.Delay(30);
        }
    }

    internal static Task<JsonObject> WaitSettled(HttpClient client, long id) =>
        WaitFor(client, id, d => (string)d["state"]! is not ("Waiting" or "Downloading"), "settled");

    internal static long Id(JsonObject d) => (long)d["id"]!;
    internal static string State(JsonObject d) => (string)d["state"]!;

    [Fact]
    public async Task File_download_reaches_done_with_identical_file_named_from_url()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(300_000);
        var url = server.Serve("/files/setup%20v2.exe", new ServedFile { Content = content, AcceptRanges = false });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var created = await CreateFile(client, url, pageUrl: "https://example.test/page");

        Assert.Equal("File", (string)created["kind"]!);
        Assert.Equal("setup v2.exe", (string)created["title"]!);
        Assert.Equal(url, (string)created["mediaUrl"]!);
        Assert.Equal("https://example.test/page", (string)created["pageUrl"]!);
        Assert.Equal("file", (string)created["formatId"]!);
        Assert.Contains(State(created), new[] { "Waiting", "Downloading" });
        Assert.Null(created["cookies"]); // never exposed

        var done = await WaitSettled(client, Id(created));
        Assert.Equal("Done", State(done));
        var path = Path.Combine(app.DownloadFolder, "setup v2.exe");
        Assert.Equal(path, (string)done["filePath"]!);
        Assert.Equal(content, await File.ReadAllBytesAsync(path));
        Assert.Equal(300_000, (long)done["totalBytes"]!);
        Assert.Equal(100.0, (double)done["progressPercent"]!);
        Assert.Equal("1 connection", (string)done["formatLabel"]!);
        Assert.False(File.Exists(path + ".part"));
    }

    [Fact]
    public async Task Name_comes_from_server_then_suggested_name_then_url_with_clash_suffix()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(1000);
        var withHeader = server.Serve("/a/x.bin", new ServedFile { Content = content, ContentDisposition = "attachment; filename=\"report.pdf\"" });
        var plain = server.Serve("/b/x.bin", new ServedFile { Content = content });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var a = await CreateFile(client, withHeader, fileName: "ignored.pdf");
        var b = await CreateFile(client, plain, fileName: "report.pdf");
        var c = await CreateFile(client, plain, force: true);
        var d = await CreateFile(client, plain, force: true);

        Assert.Equal("report.pdf", (string)a["title"]!);
        Assert.Equal("report (1).pdf", (string)b["title"]!);
        Assert.Equal("x.bin", (string)c["title"]!);
        Assert.Equal("x (1).bin", (string)d["title"]!);
        foreach (var x in new[] { a, b, c, d })
        {
            var done = await WaitSettled(client, Id(x));
            Assert.Equal("Done", State(done));
            Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
        }
    }

    [Fact]
    public async Task Unsafe_server_file_name_is_sanitised()
    {
        await using var server = new FileServer();
        var url = server.Serve("/f", new ServedFile { Content = [1, 2, 3], ContentDisposition = "attachment; filename=\"../../evil:name?.txt\"" });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var done = await WaitSettled(client, Id(await CreateFile(client, url)));

        Assert.Equal(Path.Combine(app.DownloadFolder, "evil_name_.txt"), (string)done["filePath"]!);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(403)]
    [InlineData(500)]
    public async Task Server_refusing_the_probe_gives_422_and_creates_nothing(int status)
    {
        await using var server = new FileServer();
        var url = server.Serve("/f", new ServedFile { Status = status });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var response = await PostFile(client, new { url });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("unreachable", (string)body["error"]!);
        Assert.Contains(status.ToString(), (string)body["message"]!);
        Assert.Empty(await List(client));
    }

    [Fact]
    public async Task Unreachable_host_gives_422()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var port = FreePort();

        var response = await PostFile(client, new { url = $"http://127.0.0.1:{port}/file.zip" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Empty(await List(client));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ftp://example.test/file")]
    [InlineData("not a url")]
    public async Task Missing_or_non_web_url_gives_400(string? url)
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var response = await PostFile(client, new { url });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Cookies_referrer_and_user_agent_are_sent_on_every_request()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(200_000);
        var url = server.Serve("/private.zip", new ServedFile
        {
            Content = content, RequireCookie = "session=abc; theme=dark", RequireReferer = "https://example.test/page",
        });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var done = await WaitSettled(client, Id(await CreateFile(client, url,
            cookies: "session=abc; theme=dark", referrer: "https://example.test/page", userAgent: "TestBrowser/1.0")));

        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
        var requests = server.Requests("/private.zip");
        Assert.True(requests.Count >= 2);
        Assert.All(requests, r =>
        {
            Assert.Equal("session=abc; theme=dark", r.Cookie);
            Assert.Equal("https://example.test/page", r.Referer);
            Assert.Equal("TestBrowser/1.0", r.UserAgent);
        });
    }

    [Fact]
    public async Task Cookies_are_not_sent_to_another_host_after_a_redirect()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(5000);
        // Same server, other host name: 127.0.0.1 → localhost.
        var target = server.Serve("/real.bin", new ServedFile { Content = content }).Replace("127.0.0.1", "localhost");
        var url = server.Serve("/short", new ServedFile { RedirectTo = target });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var done = await WaitSettled(client, Id(await CreateFile(client, url, cookies: "session=abc")));

        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
        Assert.All(server.Requests("/short"), r => Assert.Equal("session=abc", r.Cookie));
        Assert.All(server.Requests("/real.bin"), r => Assert.Null(r.Cookie));
        Assert.NotEmpty(server.Requests("/real.bin"));
    }

    [Fact]
    public async Task Unknown_size_still_downloads()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(150_000);
        var url = server.Serve("/stream.bin", new ServedFile { Content = content, AcceptRanges = false, HideLength = true });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var done = await WaitSettled(client, Id(await CreateFile(client, url)));

        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
    }

    [Fact]
    public async Task Server_failing_after_the_probe_fails_the_download_and_retry_completes_it()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(10_000);
        var file = new ServedFile { Content = content, FailBodyRequests = (1000, 403) };
        var url = server.Serve("/f.bin", file);
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var created = await CreateFile(client, url);
        var failed = await WaitSettled(client, Id(created));
        Assert.Equal("Failed", State(failed));
        Assert.Contains("403", (string)failed["errorMessage"]!);

        file.FailBodyRequests = null;
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/downloads/{Id(created)}/retry", null)).StatusCode);
        var done = await WaitSettled(client, Id(created));
        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
    }

    [Fact]
    public async Task Pause_resume_and_delete_with_file_work_on_a_file_download()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(2_000_000);
        var file = new ServedFile { Content = content, AcceptRanges = false, BytesPerSecond = 400_000 };
        var url = server.Serve("/slow.bin", file);
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var id = Id(await CreateFile(client, url));
        await WaitFor(client, id, d => (long)d["downloadedBytes"]! > 0, "made progress");

        var paused = await client.PostAsync($"/api/downloads/{id}/pause", null);
        Assert.Equal(HttpStatusCode.OK, paused.StatusCode);
        Assert.Equal("Paused", State(await Get(client, id)));
        var partial = Path.Combine(app.DownloadFolder, "slow.bin.part");
        Assert.True(File.Exists(partial));

        file.BytesPerSecond = null;
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/downloads/{id}/resume", null)).StatusCode);
        var done = await WaitSettled(client, id);
        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));

        var deleted = await client.DeleteAsync($"/api/downloads/{id}?deleteFile=true");
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.True((bool)(await deleted.Content.ReadFromJsonAsync<JsonObject>())!["fileDeleted"]!);
        Assert.False(File.Exists((string)done["filePath"]!));
        Assert.Empty(await List(client));
    }

    [Fact]
    public async Task Deleting_a_downloading_file_download_removes_its_partial_file()
    {
        await using var server = new FileServer();
        var url = server.Serve("/slow.bin", new ServedFile { Content = FileServer.RandomBytes(2_000_000), BytesPerSecond = 200_000 });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var id = Id(await CreateFile(client, url));
        await WaitFor(client, id, d => (long)d["downloadedBytes"]! > 0, "made progress");

        var deleted = await client.DeleteAsync($"/api/downloads/{id}?deleteFile=true");

        Assert.True((bool)(await deleted.Content.ReadFromJsonAsync<JsonObject>())!["fileDeleted"]!);
        Assert.Empty(Directory.GetFiles(app.DownloadFolder));
    }

    [Fact]
    public async Task App_restart_turns_a_downloading_file_download_paused_and_resume_completes_it()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(2_000_000);
        var file = new ServedFile { Content = content, BytesPerSecond = 300_000 };
        var url = server.Serve("/slow.bin", file);
        var root = Path.Combine(Path.GetTempPath(), "dm-tests", Guid.NewGuid().ToString("N"));
        try
        {
            long id;
            using (var first = new AppFactory(rootDir: root))
            using (var client = first.CreateAuthedClient())
            {
                id = Id(await CreateFile(client, url, cookies: "session=abc"));
                await WaitFor(client, id, d => (long)d["downloadedBytes"]! > 0, "made progress");
            }

            file.BytesPerSecond = null;
            using var second = new AppFactory(writeSettings: false, rootDir: root);
            using var client2 = second.CreateAuthedClient();
            Assert.Equal("Paused", State(await Get(client2, id)));
            Assert.Equal(HttpStatusCode.OK, (await client2.PostAsync($"/api/downloads/{id}/resume", null)).StatusCode);
            var done = await WaitSettled(client2, id);
            Assert.Equal("Done", State(done));
            Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
            Assert.All(server.Requests("/slow.bin"), r => Assert.Equal("session=abc", r.Cookie)); // kept across restart
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public async Task File_and_video_downloads_share_the_max_three_rule()
    {
        await using var server = new FileServer();
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var ids = new List<long>();
        for (int i = 0; i < 2; i++)
        {
            var url = server.Serve($"/slow{i}.bin", new ServedFile { Content = FileServer.RandomBytes(2_000_000), BytesPerSecond = 100_000 });
            ids.Add(Id(await CreateFile(client, url)));
        }
        var hang = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(hang, new FakeScenario
        {
            Download = new FakeDownload { TotalBytes = 1000, ProgressSteps = 4, StepDelayMs = 1, End = FakeEnd.Hang },
        });
        var video = await client.PostAsJsonAsync("/api/downloads", new { pageUrl = hang, formatId = "18", title = "v" });
        ids.Add(Id((await video.Content.ReadFromJsonAsync<JsonObject>())!));
        var last = Id(await CreateFile(client, server.Serve("/last.bin", new ServedFile { Content = [1, 2, 3] })));

        Assert.Equal(DownloadScheduler.MaxDownloading, ids.Count);
        foreach (var id in ids) Assert.Equal("Downloading", State(await Get(client, id)));
        Assert.Equal("Waiting", State(await Get(client, last)));

        foreach (var id in ids) await client.DeleteAsync($"/api/downloads/{id}");
        Assert.Equal("Done", State(await WaitSettled(client, last)));
    }

    [Fact]
    public async Task A_file_download_does_not_count_as_a_duplicate_video()
    {
        await using var server = new FileServer();
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var page = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(page, new FakeScenario { Download = new FakeDownload { TotalBytes = 10, ProgressSteps = 1, StepDelayMs = 1 } });
        await CreateFile(client, server.Serve("/f.bin", new ServedFile { Content = [1] }), pageUrl: page);

        var video = await client.PostAsJsonAsync("/api/downloads", new { pageUrl = page, formatId = "18", title = "v" });

        Assert.Equal(HttpStatusCode.Created, video.StatusCode);
        Assert.Equal("Video", (string)(await video.Content.ReadFromJsonAsync<JsonObject>())!["kind"]!);
    }

    static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}
