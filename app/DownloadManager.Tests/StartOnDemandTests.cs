using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DownloadManager.App.Startup;
using DownloadManager.Tests.Support;

namespace DownloadManager.Tests;

/// <summary>Chrome starts the App when the Extension needs it: the Native Host and the registration.</summary>
public class StartOnDemandTests
{
    const string Id = "abcdefghijklmnopabcdefghijklmnop";
    const string Origin = "chrome-extension://" + Id;

    // ---- framing ----

    static byte[] Frame(string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var bytes = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, body.Length);
        body.CopyTo(bytes, 4);
        return bytes;
    }

    [Fact]
    public async Task Framing_round_trips()
    {
        var output = new MemoryStream();
        await NativeMessaging.WriteAsync(output, new { status = "started", port = 5179 });
        var bytes = output.ToArray();
        Assert.Equal(bytes.Length - 4, BinaryPrimitives.ReadInt32LittleEndian(bytes));

        var read = await NativeMessaging.ReadAsync(new MemoryStream(bytes));
        Assert.Equal("started", read!["status"]!.GetValue<string>());
        Assert.Equal(5179, read["port"]!.GetValue<int>());
    }

    [Fact]
    public async Task Reads_messages_one_after_the_other_then_null_when_chrome_closes_stdin()
    {
        var input = new MemoryStream([.. Frame("""{"type":"start"}"""), .. Frame("""{"type":"other"}""")]);
        Assert.Equal("start", (await NativeMessaging.ReadAsync(input))!["type"]!.GetValue<string>());
        Assert.Equal("other", (await NativeMessaging.ReadAsync(input))!["type"]!.GetValue<string>());
        Assert.Null(await NativeMessaging.ReadAsync(input));
    }

    [Fact]
    public async Task Too_long_or_cut_short_messages_are_refused()
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, NativeMessaging.MaxMessageBytes + 1);
        await Assert.ThrowsAsync<InvalidDataException>(() => NativeMessaging.ReadAsync(new MemoryStream(header)));

        var cut = Frame("""{"type":"start"}""")[..10];
        await Assert.ThrowsAsync<EndOfStreamException>(() => NativeMessaging.ReadAsync(new MemoryStream(cut)));
    }

    [Theory]
    [InlineData(true, "chrome-extension://" + Id + "/")]
    [InlineData(true, "chrome-extension://" + Id + "/", "--parent-window=0")] // Windows adds this
    [InlineData(false)]
    [InlineData(false, "--SettingsPath=x.json")]
    public void Chrome_launch_is_recognised_by_its_first_argument(bool expected, params string[] args) =>
        Assert.Equal(expected, NativeHost.IsChromeLaunch(args));

    // ---- the start ----

    sealed class FakeApp
    {
        public int Launches;
        public bool Running;
        /// <summary>Health checks after a launch before it answers; -1: never.</summary>
        public int AnswersAfter = 2;
        int checksSinceLaunch;
        public Action? OnLaunch;

        public Task<bool> IsRunning(CancellationToken _)
        {
            if (!Running && Launches > 0 && AnswersAfter >= 0 && ++checksSinceLaunch > AnswersAfter) Running = true;
            return Task.FromResult(Running);
        }

        public void Launch()
        {
            Launches++;
            OnLaunch?.Invoke();
        }
    }

    static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dm-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static NativeHost Host(FakeApp app, string errorPath, TimeSpan? timeout = null) =>
        new(5191, errorPath, app.IsRunning, app.Launch, timeout ?? TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(10));

    static string Status(object reply) => JsonSerializer.SerializeToNode(reply)!["status"]!.GetValue<string>();
    static string? Message(object reply) => JsonSerializer.SerializeToNode(reply)!["message"]?.GetValue<string>();

    static readonly JsonNode Start = JsonNode.Parse("""{"type":"start"}""")!;

    [Fact]
    public async Task Already_running_is_not_started_again()
    {
        var app = new FakeApp { Running = true };
        var reply = await Host(app, Path.Combine(TempDir(), NativeHost.StartErrorFileName)).HandleAsync(Start);
        Assert.Equal("running", Status(reply));
        Assert.Equal(0, app.Launches);
        Assert.Equal(5191, JsonSerializer.SerializeToNode(reply)!["port"]!.GetValue<int>());
    }

    [Fact]
    public async Task Not_running_is_started_and_answered_once_it_answers()
    {
        var errorPath = Path.Combine(TempDir(), NativeHost.StartErrorFileName);
        File.WriteAllText(errorPath, "an old error"); // from an earlier start: removed before launching
        var app = new FakeApp();

        var reply = await Host(app, errorPath).HandleAsync(Start);

        Assert.Equal("started", Status(reply));
        Assert.Equal(1, app.Launches);
        Assert.False(File.Exists(errorPath));
    }

    [Fact]
    public async Task A_start_error_is_the_reason_given()
    {
        var errorPath = Path.Combine(TempDir(), NativeHost.StartErrorFileName);
        var app = new FakeApp { AnswersAfter = -1, OnLaunch = () => File.WriteAllText(errorPath, "Cannot start:\n  yt-dlp not found") };

        var reply = await Host(app, errorPath).HandleAsync(Start);

        Assert.Equal("failed", Status(reply));
        Assert.Contains("yt-dlp not found", Message(reply));
    }

    [Fact]
    public async Task No_answer_in_time_fails()
    {
        var app = new FakeApp { AnswersAfter = -1 };
        var reply = await Host(app, Path.Combine(TempDir(), NativeHost.StartErrorFileName), TimeSpan.FromMilliseconds(200)).HandleAsync(Start);
        Assert.Equal("failed", Status(reply));
        Assert.Contains("did not answer", Message(reply));
    }

    [Fact]
    public async Task A_launch_that_throws_fails_with_its_reason()
    {
        var app = new FakeApp { OnLaunch = () => throw new InvalidOperationException("no App exe") };
        var reply = await Host(app, Path.Combine(TempDir(), NativeHost.StartErrorFileName)).HandleAsync(Start);
        Assert.Equal("failed", Status(reply));
        Assert.Contains("no App exe", Message(reply));
    }

    [Fact]
    public async Task Unknown_requests_start_nothing()
    {
        var app = new FakeApp();
        var reply = await Host(app, Path.Combine(TempDir(), NativeHost.StartErrorFileName)).HandleAsync(JsonNode.Parse("""{"type":"stop"}"""));
        Assert.Equal("failed", Status(reply));
        Assert.Equal(0, app.Launches);
    }

    [Fact]
    public void Port_comes_from_the_settings_file_else_the_default()
    {
        var dir = TempDir();
        var path = Path.Combine(dir, "settings.json");
        Assert.Equal(5179, NativeHost.ReadPort(path));
        File.WriteAllText(path, """{"port": 6123, "Token": "x"}""");
        Assert.Equal(6123, NativeHost.ReadPort(path));
        File.WriteAllText(path, "not json");
        Assert.Equal(5179, NativeHost.ReadPort(path));
        Assert.False(File.Exists(Path.Combine(dir, NativeHost.StartErrorFileName)));
    }

    [Fact]
    public void Start_error_is_written_next_to_the_settings_file()
    {
        var dir = TempDir();
        NativeHost.WriteStartError(Path.Combine(dir, "settings.json"), "Cannot start: ffmpeg not found");
        Assert.Equal("Cannot start: ffmpeg not found", File.ReadAllText(Path.Combine(dir, NativeHost.StartErrorFileName)));
    }

    [Fact]
    public void Built_from_source_the_App_runs_in_its_project_folder()
    {
        var root = TempDir();
        var project = Directory.CreateDirectory(Path.Combine(root, "app", "DownloadManager.App")).FullName;
        File.WriteAllText(Path.Combine(project, "DownloadManager.App.csproj"), "<Project />");
        var bin = Directory.CreateDirectory(Path.Combine(project, "bin", "Release", "net10.0")).FullName;
        Assert.Equal(project, AppLauncher.WorkingFolder(bin));

        var published = Directory.CreateDirectory(Path.Combine(root, "published")).FullName;
        Assert.Equal(published, AppLauncher.WorkingFolder(published));
    }

    // ---- registration ----

    static AppFactory Registered(out string hostsDir, string? rootDir = null, bool writeSettings = true)
    {
        var app = new AppFactory(writeSettings: writeSettings, rootDir: rootDir);
        hostsDir = Path.Combine(app.RootDir, "NativeMessagingHosts");
        app.ChromeHosts = "on";
        app.ChromeHostsDir = hostsDir;
        app.NativeHostPath = Path.Combine(app.RootDir, "DownloadManager.App");
        return app;
    }

    static JsonNode ManifestIn(string hostsDir) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(hostsDir, NativeHost.Name + ".json")))!;

    static string[] Origins(JsonNode manifest) =>
        manifest["allowed_origins"]!.AsArray().Select(o => o!.GetValue<string>()).ToArray();

    static HttpRequestMessage Health(string? origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        if (origin is not null) request.Headers.Add("Origin", origin);
        return request;
    }

    [Fact]
    public void The_App_registers_its_exe_with_Chrome_when_it_starts()
    {
        using var app = Registered(out var hostsDir);
        _ = app.Services;

        var manifest = ManifestIn(hostsDir);
        Assert.Equal(NativeHost.Name, manifest["name"]!.GetValue<string>());
        Assert.Equal("stdio", manifest["type"]!.GetValue<string>());
        Assert.Equal(app.NativeHostPath, manifest["path"]!.GetValue<string>());
        Assert.Empty(Origins(manifest)); // no Extension has paired yet
    }

    [Fact]
    public async Task A_paired_Extension_is_allowed_to_start_the_App_and_remembered()
    {
        using var app = Registered(out var hostsDir);
        using var client = app.CreateAuthedClient();

        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Health(Origin))).StatusCode);
        await client.SendAsync(Health(Origin)); // once only

        Assert.Equal([$"{Origin}/"], Origins(ManifestIn(hostsDir)));
        var saved = JsonNode.Parse(File.ReadAllText(app.SettingsPath))!["ChromeExtensions"]!.AsArray();
        Assert.Equal([Id], saved.Select(x => x!.GetValue<string>()));
    }

    [Fact]
    public async Task The_id_is_kept_after_a_restart()
    {
        var root = TempDir();
        string hostsDir;
        using (var first = Registered(out hostsDir, root))
        {
            using var client = first.CreateAuthedClient();
            await client.SendAsync(Health(Origin));
        }
        File.Delete(Path.Combine(hostsDir, NativeHost.Name + ".json"));
        using var again = Registered(out hostsDir, root, writeSettings: false);
        _ = again.Services;
        Assert.Equal([$"{Origin}/"], Origins(ManifestIn(hostsDir)));
        Directory.Delete(root, true);
    }

    [Fact]
    public async Task The_Extension_header_teaches_the_id_too_without_an_Origin()
    {
        using var app = Registered(out var hostsDir);
        using var client = app.CreateAuthedClient();
        var request = Health(null);
        request.Headers.Add("X-Extension", Id);
        await client.SendAsync(request);
        Assert.Equal([$"{Origin}/"], Origins(ManifestIn(hostsDir)));
    }

    [Fact]
    public async Task A_malformed_Extension_header_is_ignored()
    {
        using var app = Registered(out var hostsDir);
        using var client = app.CreateAuthedClient();
        var request = Health(null);
        request.Headers.Add("X-Extension", "../../etc");
        await client.SendAsync(request);
        Assert.Empty(Origins(ManifestIn(hostsDir)));
    }

    [Fact]
    public async Task Preflight_allows_the_Extension_header()
    {
        using var app = new AppFactory();
        using var client = app.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Options, "/api/formats");
        request.Headers.Add("Origin", Origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "x-token,content-type,x-extension");
        var response = await client.SendAsync(request);
        Assert.True(response.IsSuccessStatusCode);
        Assert.Contains("x-extension", string.Join(",", response.Headers.GetValues("Access-Control-Allow-Headers")).ToLowerInvariant());
    }

    [Theory]
    [InlineData("http://127.0.0.1:5179")] // the App's own page
    [InlineData("chrome-extension://not-an-id")]
    [InlineData("https://example.com")]
    public async Task Other_origins_are_not_learned(string origin)
    {
        using var app = Registered(out var hostsDir);
        using var client = app.CreateAuthedClient();
        await client.SendAsync(Health(origin));
        Assert.Empty(Origins(ManifestIn(hostsDir)));
    }

    [Fact]
    public async Task An_Extension_without_the_token_is_not_learned()
    {
        using var app = Registered(out var hostsDir);
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Add(AppFactory.TokenHeader, "wrong");

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Health(Origin))).StatusCode);

        Assert.Empty(Origins(ManifestIn(hostsDir)));
    }

    [Fact]
    public async Task At_most_ten_ids_are_kept_newest_last()
    {
        using var app = Registered(out var hostsDir);
        using var client = app.CreateAuthedClient();
        var ids = Enumerable.Range(0, 12).Select(i => new string((char)('a' + i), 32)).ToArray();
        foreach (var id in ids) await client.SendAsync(Health($"chrome-extension://{id}"));

        Assert.Equal(ids[2..].Select(id => $"chrome-extension://{id}/"), Origins(ManifestIn(hostsDir)));
    }

    [Fact]
    public async Task With_registration_off_nothing_is_written_but_the_id_is_still_remembered()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        await client.SendAsync(Health(Origin));
        Assert.Contains(Id, File.ReadAllText(app.SettingsPath));
        Assert.Empty(Directory.GetFiles(app.RootDir, NativeHost.Name + ".json", SearchOption.AllDirectories));
    }
}
