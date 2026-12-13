using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using DownloadManager.App.Logging;
using DownloadManager.App.Startup;
using DownloadManager.App.Tray;
using DownloadManager.Tests.Support;
using FakeYtDlp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DownloadManager.Tests;

/// <summary>The App in the tray (no console, log file, tray menu, Quit) and automatic Pairing (spec tray-and-pairing).</summary>
public class TrayAndPairingTests
{
    static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dm-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    // ---- log file ----

    [Fact]
    public void The_log_file_sits_next_to_the_settings_file()
    {
        var dir = TempDir();
        Assert.Equal(Path.Combine(dir, "logs", "app.log"), FileLoggerProvider.PathFor(Path.Combine(dir, "settings.json")));
    }

    [Fact]
    public void The_log_rolls_over_to_app_1_log_at_its_size_limit()
    {
        var path = Path.Combine(TempDir(), "logs", "app.log");
        var provider = new FileLoggerProvider(path, maxBytes: 100);
        provider.Write(new string('a', 80) + "\n");
        provider.Write(new string('b', 80) + "\n");

        Assert.StartsWith("b", File.ReadAllText(path));
        Assert.StartsWith("a", File.ReadAllText(Path.Combine(Path.GetDirectoryName(path)!, "app.1.log")));
    }

    [Fact]
    public void A_log_write_that_fails_is_dropped_without_an_error()
    {
        var dir = TempDir();
        var blocker = Path.Combine(dir, "logs");
        File.WriteAllText(blocker, "a file where the folder should be");
        var provider = new FileLoggerProvider(Path.Combine(blocker, "app.log"));
        provider.Write("line\n"); // no exception
        provider.CreateLogger("X").LogError("still no exception");
    }

    [Fact]
    public void A_log_line_has_time_level_short_category_and_message()
    {
        var line = FileLoggerProvider.Line(DateTimeOffset.Now, LogLevel.Warning,
            FileLoggerProvider.ShortCategory("DownloadManager.App.Startup.ChromeRegistration"), "hello", null);
        Assert.Matches(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3} WARN  ChromeRegistration: hello\r?\n$", line);
    }

    [Fact]
    public async Task The_App_writes_its_log_file_and_never_the_token()
    {
        await using var factory = new AppFactory();
        var token = factory.Token; // starts the App (first run: the token is created)
        var log = FileLoggerProvider.PathFor(factory.SettingsPath);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!(File.Exists(log) && File.ReadAllText(log).Contains("First run")) && DateTime.UtcNow < deadline)
            await Task.Delay(50);

        var text = File.ReadAllText(log);
        Assert.Contains("First run", text);
        Assert.Contains("Settings", text); // says where to copy it from, by hand
        Assert.DoesNotContain(token, text);
    }

    // ---- tray menu ----

    [Fact]
    public void The_tooltip_counts_Downloading_and_Waiting()
    {
        Assert.Equal("Download Manager", TrayMenu.Tooltip(0, 0));
        Assert.Equal("Download Manager: 2 downloading", TrayMenu.Tooltip(2, 0));
        Assert.Equal("Download Manager: 1 downloading, 3 waiting", TrayMenu.Tooltip(1, 3));
        Assert.True(TrayMenu.Tooltip(int.MaxValue, int.MaxValue).Length <= TrayMenu.MaxTooltip);
    }

    [Fact]
    public void Quit_asks_only_when_something_is_Downloading()
    {
        Assert.Null(TrayMenu.QuitQuestion(0));
        Assert.Contains("1 Download is running", TrayMenu.QuitQuestion(1));
        Assert.Contains("2 Downloads are running", TrayMenu.QuitQuestion(2));
    }

    [Fact]
    public void The_menu_opens_the_list_by_default_and_ends_with_Quit()
    {
        Assert.Equal(TrayCommand.OpenList, TrayMenu.Items[0]!.Value.Command);
        Assert.Equal(TrayCommand.OpenList, TrayMenu.Default);
        Assert.Equal(TrayCommand.Quit, TrayMenu.Items[^1]!.Value.Command);
    }

    [Fact]
    public async Task The_menu_opens_the_list_the_folder_and_the_log()
    {
        await using var factory = new AppFactory();
        _ = factory.Token;
        var actions = factory.Services.GetRequiredService<TrayActions>();

        actions.Run(TrayCommand.OpenList, _ => throw new InvalidOperationException("no question"));
        actions.Run(TrayCommand.OpenFolder, _ => throw new InvalidOperationException("no question"));
        actions.Run(TrayCommand.OpenLog, _ => throw new InvalidOperationException("no question"));

        var opened = factory.Shell.Opened;
        Assert.Equal(3, opened.Count);
        Assert.Matches(@"^http://127\.0\.0\.1:\d+/$", opened[0]);
        Assert.Equal(factory.DownloadFolder, opened[1]);
        Assert.Equal(FileLoggerProvider.PathFor(factory.SettingsPath), opened[2]);
        Assert.True(File.Exists(opened[2]));
    }

    [Fact]
    public async Task Quit_with_nothing_Downloading_stops_the_App_without_asking()
    {
        await using var factory = new AppFactory();
        _ = factory.Token;
        var actions = factory.Services.GetRequiredService<TrayActions>();
        var lifetime = factory.Services.GetRequiredService<IHostApplicationLifetime>();

        Assert.True(actions.Run(TrayCommand.Quit, _ => throw new InvalidOperationException("no question")));
        Assert.True(lifetime.ApplicationStopping.IsCancellationRequested);
    }

    [Fact]
    public async Task Quit_while_Downloading_asks_and_No_keeps_the_App_running()
    {
        await using var factory = new AppFactory();
        var client = factory.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario
        {
            Download = new FakeDownload { TotalBytes = 1000, ProgressSteps = 4, StepDelayMs = 1, End = FakeEnd.Hang },
        });
        var created = await client.PostAsJsonAsync("/api/downloads", new { pageUrl = url, formatId = "18", title = "t" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var actions = factory.Services.GetRequiredService<TrayActions>();
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (actions.Counts().Downloading == 0 && DateTime.UtcNow < deadline) await Task.Delay(30);

        string? asked = null;
        Assert.False(actions.Run(TrayCommand.Quit, q => { asked = q; return false; }));
        Assert.Contains("1 Download is running", asked);
        Assert.False(factory.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested);
        Assert.Equal("Download Manager: 1 downloading", actions.Tooltip());

        Assert.True(actions.Run(TrayCommand.Quit, _ => true));
    }

    [Fact]
    public async Task The_first_run_hint_shows_once_and_never_when_Chrome_started_the_App()
    {
        await using var factory = new AppFactory();
        _ = factory.Token;
        var actions = factory.Services.GetRequiredService<TrayActions>();

        Assert.False(actions.TakeFirstRunHint(StartedBy.Chrome));
        Assert.True(actions.TakeFirstRunHint(null));
        Assert.False(actions.TakeFirstRunHint(null));
        Assert.True(JsonNode.Parse(File.ReadAllText(factory.SettingsPath))!["TrayHintShown"]!.GetValue<bool>());
    }

    // ---- quit endpoint ----

    [Fact]
    public async Task The_quit_endpoint_needs_the_token()
    {
        await using var factory = new AppFactory();
        _ = factory.Token;
        var response = await factory.CreateClient().PostAsync("/api/app/quit", null);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.False(factory.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested);
    }

    [Fact]
    public async Task The_quit_endpoint_stops_the_App()
    {
        await using var factory = new AppFactory();
        var client = factory.CreateAuthedClient();
        var stopping = factory.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;

        var response = await client.PostAsync("/api/app/quit", null);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!stopping.IsCancellationRequested && DateTime.UtcNow < deadline) await Task.Delay(20);
        Assert.True(stopping.IsCancellationRequested);
    }

    // ---- who started the App ----

    [Fact]
    public void Only_a_start_by_hand_opens_the_list_on_a_second_launch()
    {
        Assert.True(StartedBy.SecondLaunchOpensList(null));
        Assert.False(StartedBy.SecondLaunchOpensList(StartedBy.Chrome));
        Assert.False(StartedBy.SecondLaunchOpensList(StartedBy.Launcher));
        Assert.False(StartedBy.ShowsStartErrorBox("CHROME"));
        Assert.True(StartedBy.ShowsStartErrorBox(StartedBy.Launcher));
    }

    sealed class Recorder : IShellOpener
    {
        public List<string> Opened { get; } = [];
        public void Open(string target) => Opened.Add(target);
    }

    [Fact]
    public async Task A_second_launch_opens_the_running_Apps_list_once_it_answers()
    {
        var dir = TempDir();
        var settings = Path.Combine(dir, "settings.json");
        File.WriteAllText(settings, """{"Port": 5299}""");
        var calls = 0;
        var opener = new Recorder();

        Assert.True(await SecondLaunch.OpenListAsync(settings, opener, (port, _) => Task.FromResult(port == 5299 && ++calls > 2)));
        Assert.Equal(["http://127.0.0.1:5299/"], opener.Opened);
    }

    [Fact]
    public async Task A_second_launch_gives_up_quietly_when_nothing_answers()
    {
        var opener = new Recorder();
        Assert.False(await SecondLaunch.OpenListAsync(Path.Combine(TempDir(), "settings.json"), opener,
            (_, _) => Task.FromResult(false), TimeSpan.FromMilliseconds(100)));
        Assert.Empty(opener.Opened);
    }

    // ---- fixed Extension id ----

    static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "extension", "manifest.json"))) return dir.FullName;
        throw new InvalidOperationException("repository root not found");
    }

    [Fact]
    public void The_Extensions_key_gives_the_id_the_App_allows()
    {
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "extension", "manifest.json")))!;
        var key = Convert.FromBase64String(manifest["key"]!.GetValue<string>());
        var hash = SHA256.HashData(key);
        var id = string.Concat(hash.Take(16).SelectMany(b => new[] { (char)('a' + (b >> 4)), (char)('a' + (b & 0xF)) }));

        Assert.Equal(ChromeRegistration.BuiltInExtensionIds[0], id);
    }

    [Fact]
    public void The_built_in_id_is_always_allowed_and_never_twice()
    {
        var builtIn = ChromeRegistration.BuiltInExtensionIds[0];
        Assert.Equal([builtIn], ChromeRegistration.AllowedIds([]));
        Assert.Equal([builtIn, "abcdefghijklmnopabcdefghijklmnop"],
            ChromeRegistration.AllowedIds([builtIn, "abcdefghijklmnopabcdefghijklmnop"]));
    }

    // ---- pair ----

    static readonly JsonNode Pair = JsonNode.Parse("""{"type":"pair"}""")!;
    const string Other = "abcdefghijklmnopabcdefghijklmnop";

    static NativeHost PairHost(string? caller, PairingInfo? info, Action? launch = null) =>
        new(5191, Path.Combine(TempDir(), NativeHost.StartErrorFileName),
            _ => throw new InvalidOperationException("pair never checks the App"),
            launch ?? (() => throw new InvalidOperationException("pair never starts the App")),
            callerId: caller, readPairing: () => info);

    static JsonNode Reply(object reply) => JsonSerializer.SerializeToNode(reply)!;

    [Fact]
    public async Task Our_Extension_gets_the_token_and_port_without_starting_the_App()
    {
        var reply = Reply(await PairHost(ChromeRegistration.BuiltInExtensionIds[0], new PairingInfo("tok", 5222, []))
            .HandleAsync(Pair));
        Assert.Equal("paired", (string?)reply["status"]);
        Assert.Equal("tok", (string?)reply["token"]);
        Assert.Equal(5222, (int?)reply["port"]);
    }

    [Fact]
    public async Task An_Extension_the_App_learned_may_pair_too()
    {
        var reply = Reply(await PairHost(Other, new PairingInfo("tok", 5222, [Other])).HandleAsync(Pair));
        Assert.Equal("paired", (string?)reply["status"]);
    }

    [Fact]
    public async Task Another_Extension_gets_no_token()
    {
        var reply = Reply(await PairHost(Other, new PairingInfo("tok", 5222, [])).HandleAsync(Pair));
        Assert.Equal("failed", (string?)reply["status"]);
        Assert.Equal(NativeHost.NotAllowedText, (string?)reply["message"]);
        Assert.Null(reply["token"]);
    }

    [Fact]
    public async Task Without_a_caller_id_from_Chrome_pairing_gives_nothing_and_reads_nothing()
    {
        var read = false;
        var host = new NativeHost(5191, Path.Combine(TempDir(), NativeHost.StartErrorFileName),
            _ => throw new InvalidOperationException("pair never checks the App"),
            () => throw new InvalidOperationException("pair never starts the App"),
            callerId: null, readPairing: () => { read = true; return new PairingInfo("tok", 5222, []); });
        var reply = Reply(await host.HandleAsync(Pair));
        Assert.Equal("failed", (string?)reply["status"]);
        Assert.Null(reply["token"]);
        Assert.False(read);
    }

    [Fact]
    public async Task Before_the_App_ever_ran_pairing_says_to_start_it_once()
    {
        var reply = Reply(await PairHost(ChromeRegistration.BuiltInExtensionIds[0], null).HandleAsync(Pair));
        Assert.Equal("failed", (string?)reply["status"]);
        Assert.Equal(NativeHost.NotRunYetText, (string?)reply["message"]);
    }

    [Fact]
    public void Pairing_reads_the_token_port_and_learned_ids_from_the_settings_file()
    {
        var dir = TempDir();
        var settings = Path.Combine(dir, "settings.json");
        Assert.Null(NativeHost.ReadPairing(settings));

        File.WriteAllText(settings, $$"""{"token":"tok","port":5333,"chromeExtensions":["{{Other}}"]}""");
        var info = NativeHost.ReadPairing(settings)!;
        Assert.Equal("tok", info.Token);
        Assert.Equal(5333, info.Port);
        Assert.Equal([Other], info.Extensions);
    }

    // ---- Linux tray (yad) ----

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")] // only the Linux tests call it
    static string FakeYad(string dir, string exitAfter)
    {
        var path = Path.Combine(dir, "yad");
        File.WriteAllText(path, $$"""
            #!/bin/sh
            printf '%s\n' "$@" > "{{dir}}/args.txt"
            {{exitAfter}}
            while IFS= read -r line; do
              printf '%s\n' "$line" >> "{{dir}}/stdin.txt"
              [ "$line" = quit ] && exit 0
            done
            """);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    static async Task WaitForFile(string path, string contains)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!(File.Exists(path) && File.ReadAllText(path).Contains(contains)))
        {
            if (DateTime.UtcNow > deadline) Assert.Fail($"{path} never held '{contains}'");
            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task On_Linux_yad_draws_the_icon_with_the_menu_and_is_closed_with_the_App()
    {
        if (!OperatingSystem.IsLinux()) return;
        var dir = TempDir();
        var factory = new AppFactory { Tray = "on", TrayYadPath = FakeYad(dir, "") };
        _ = factory.Token;

        await WaitForFile(Path.Combine(dir, "args.txt"), "--menu=");
        var args = File.ReadAllLines(Path.Combine(dir, "args.txt"));
        Assert.Contains("--notification", args);
        Assert.Matches(@"^--command=xdg-open 'http://127\.0\.0\.1:\d+/'$", args.Single(a => a.StartsWith("--command="))); // left click
        var menu = args.Single(a => a.StartsWith("--menu="));
        Assert.Matches(@"Open download list!xdg-open 'http://127\.0\.0\.1:\d+/'", menu);
        Assert.Contains($"Open downloads folder!xdg-open '{factory.DownloadFolder}'", menu);
        Assert.EndsWith("Quit!quit", menu);

        await factory.DisposeAsync();
        await WaitForFile(Path.Combine(dir, "stdin.txt"), "quit");
    }

    [Fact]
    public async Task On_Linux_Quit_in_yads_menu_stops_the_App()
    {
        if (!OperatingSystem.IsLinux()) return;
        var dir = TempDir();
        await using var factory = new AppFactory { Tray = "on", TrayYadPath = FakeYad(dir, "sleep 0.3; exit 0") };
        _ = factory.Token;
        var stopping = factory.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!stopping.IsCancellationRequested && DateTime.UtcNow < deadline) await Task.Delay(50);
        Assert.True(stopping.IsCancellationRequested);
    }

    [Fact]
    public void Yads_menu_leaves_out_a_path_it_cannot_hold()
    {
        var menu = YadTrayIcon.Menu("http://127.0.0.1:5191/", "/home/x/My|Videos", "/home/x/it's/app.log");
        Assert.DoesNotContain("Open downloads folder", menu);
        Assert.Contains(@"Open log!xdg-open '/home/x/it'\''s/app.log'", menu);
    }
}
