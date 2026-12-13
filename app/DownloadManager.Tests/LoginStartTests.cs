using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DownloadManager.App.Startup;
using DownloadManager.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace DownloadManager.Tests;

/// <summary>Start at login: the setting, the XDG autostart file (LoginStartDir, any OS), the StartedBy rules.</summary>
public class LoginStartTests
{
    static AppFactory WithLoginStart(Action<JsonObject>? editSettings = null, string? rootDir = null, bool writeSettings = true)
    {
        var app = new AppFactory(editSettings, writeSettings, rootDir);
        app.LoginStart = "on";
        app.LoginStartDir = Path.Combine(app.RootDir, "autostart");
        var exeDir = Path.Combine(app.RootDir, "my app $x");
        Directory.CreateDirectory(exeDir);
        app.LoginStartExe = Path.Combine(exeDir, "DownloadManager.App");
        File.WriteAllText(app.LoginStartExe, "fake exe");
        return app;
    }

    static string FilePath(AppFactory app) => Path.Combine(app.LoginStartDir!, LoginStart.DesktopFileName);

    static async Task<JsonObject> GetSettings(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonObject>("/api/settings"))!;

    [Fact]
    public async Task On_by_default_the_App_writes_its_autostart_file_at_start()
    {
        await using var app = WithLoginStart();
        using var client = app.CreateAuthedClient();

        var file = File.ReadAllText(FilePath(app));
        Assert.Contains("[Desktop Entry]", file);
        Assert.Contains("Type=Application", file);
        Assert.Contains("Exec=" + LoginStart.QuoteExecArgument(app.LoginStartExe!).Replace("\\", "\\\\") + " --StartedBy=login", file);
        Assert.Contains("Path=" + Path.GetDirectoryName(app.LoginStartExe)!.Replace("\\", "\\\\") + "\n", file);
        Assert.Contains("Terminal=false", file);

        var s = await GetSettings(client);
        Assert.True(s["startAtLogin"]!.GetValue<bool>());
        Assert.True(s["startAtLoginAvailable"]!.GetValue<bool>());
        Assert.Null(s["startAtLoginNote"]);
        Assert.True(JsonNode.Parse(File.ReadAllText(app.SettingsPath))!["StartAtLogin"]!.GetValue<bool>());
    }

    [Fact]
    public async Task An_older_settings_file_without_the_setting_starts_at_login()
    {
        await using var app = WithLoginStart(s => s.Remove("StartAtLogin"));
        _ = app.Token;
        Assert.True(File.Exists(FilePath(app)));
    }

    [Fact]
    public async Task Turned_off_in_the_settings_file_the_App_removes_the_entry_at_start()
    {
        await using var app = WithLoginStart(s => s["StartAtLogin"] = false);
        Directory.CreateDirectory(app.LoginStartDir!);
        File.WriteAllText(FilePath(app), "left from before");
        _ = app.Token;
        Assert.False(File.Exists(FilePath(app)));
    }

    [Fact]
    public async Task The_entry_follows_the_exe_when_it_moved()
    {
        await using var app = WithLoginStart();
        Directory.CreateDirectory(app.LoginStartDir!);
        File.WriteAllText(FilePath(app), "[Desktop Entry]\nExec=/old/place/DownloadManager.App --StartedBy=login\n");
        _ = app.Token;
        Assert.DoesNotContain("/old/place", File.ReadAllText(FilePath(app)));
        Assert.Contains("my app \\\\$x", File.ReadAllText(FilePath(app)));
    }

    [Fact]
    public async Task Settings_turn_it_off_and_on_again_at_once()
    {
        await using var app = WithLoginStart();
        using var client = app.CreateAuthedClient();

        var off = await client.PutAsJsonAsync("/api/settings", new { startAtLogin = false });
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        Assert.False((await off.Content.ReadFromJsonAsync<JsonObject>())!["startAtLogin"]!.GetValue<bool>());
        Assert.False(File.Exists(FilePath(app)));
        Assert.False(JsonNode.Parse(File.ReadAllText(app.SettingsPath))!["StartAtLogin"]!.GetValue<bool>());

        var on = await client.PutAsJsonAsync("/api/settings", new { startAtLogin = true });
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        Assert.True(File.Exists(FilePath(app)));
        Assert.True(JsonNode.Parse(File.ReadAllText(app.SettingsPath))!["StartAtLogin"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_file_the_desktop_turned_off_stays_off_until_Settings_turn_it_on()
    {
        await using var app = WithLoginStart();
        Directory.CreateDirectory(app.LoginStartDir!);
        var turnedOff = "[Desktop Entry]\nExec=/old/DownloadManager.App --StartedBy=login\nHidden=true\n";
        File.WriteAllText(FilePath(app), turnedOff);
        using var client = app.CreateAuthedClient();
        Assert.Equal(turnedOff, File.ReadAllText(FilePath(app)));

        // Settings shows what really happens at login: unticked, though the App's own setting is on.
        var shown = (await client.GetFromJsonAsync<JsonObject>("/api/settings"))!;
        Assert.False(shown["startAtLogin"]!.GetValue<bool>());

        // Saving other settings (the page sends startAtLogin only when it changed): still left alone.
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/api/settings", new { fileConnections = 5 })).StatusCode);
        Assert.Equal(turnedOff, File.ReadAllText(FilePath(app)));

        // Ticked in Settings: the App's own file again, and shown ticked.
        var r = await client.PutAsJsonAsync("/api/settings", new { startAtLogin = true });
        Assert.True((await r.Content.ReadFromJsonAsync<JsonObject>())!["startAtLogin"]!.GetValue<bool>());
        Assert.False(LoginStart.TurnedOffByDesktop(File.ReadAllText(FilePath(app))));
        Assert.True(LoginStart.TurnedOffByDesktop("[Desktop Entry]\r\nX-GNOME-Autostart-enabled=false\r\n"));
        Assert.True(LoginStart.TurnedOffByDesktop("[Desktop Entry]\nHidden = true\n"));
        Assert.False(LoginStart.TurnedOffByDesktop("[Desktop Entry]\nHidden=false\nX-GNOME-Autostart-enabled=true\n"));
    }

    [Fact]
    public async Task Other_settings_leave_it_as_it_is()
    {
        await using var app = WithLoginStart(s => s["StartAtLogin"] = false);
        using var client = app.CreateAuthedClient();
        var r = await client.PutAsJsonAsync("/api/settings", new { fileConnections = 4 });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.False((await r.Content.ReadFromJsonAsync<JsonObject>())!["startAtLogin"]!.GetValue<bool>());
        Assert.False(File.Exists(FilePath(app)));
    }

    [Fact]
    public async Task When_the_entry_cant_be_written_nothing_is_saved()
    {
        await using var app = WithLoginStart(s => s["StartAtLogin"] = false);
        using var client = app.CreateAuthedClient();
        File.WriteAllText(app.LoginStartDir!, "a file where the folder should be");

        var r = await client.PutAsJsonAsync("/api/settings", new { startAtLogin = true, fileConnections = 2 });
        Assert.Equal(HttpStatusCode.InternalServerError, r.StatusCode);
        Assert.Equal("login_start_failed", (await r.Content.ReadFromJsonAsync<JsonObject>())!["error"]!.GetValue<string>());
        var saved = JsonNode.Parse(File.ReadAllText(app.SettingsPath))!;
        Assert.False(saved["StartAtLogin"]!.GetValue<bool>());
        Assert.NotEqual(2, saved["FileConnections"]!.GetValue<int>());
        Assert.False((await GetSettings(client))["startAtLogin"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_failure_at_start_is_only_logged()
    {
        await using var app = WithLoginStart();
        Directory.CreateDirectory(app.RootDir);
        File.WriteAllText(app.LoginStartDir!, "a file where the folder should be");
        using var client = app.CreateAuthedClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/health")).StatusCode);
    }

    [Fact]
    public async Task Switched_off_it_is_not_available_and_writes_nothing_but_the_choice_is_kept()
    {
        await using var app = WithLoginStart();
        app.LoginStart = "off";
        using var client = app.CreateAuthedClient();

        var s = await GetSettings(client);
        Assert.False(s["startAtLoginAvailable"]!.GetValue<bool>());
        Assert.False(string.IsNullOrWhiteSpace(s["startAtLoginNote"]!.GetValue<string>()));
        Assert.False(Directory.Exists(app.LoginStartDir));

        var r = await client.PutAsJsonAsync("/api/settings", new { startAtLogin = false });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.False(JsonNode.Parse(File.ReadAllText(app.SettingsPath))!["StartAtLogin"]!.GetValue<bool>());
        Assert.False(Directory.Exists(app.LoginStartDir));
    }

    [Fact]
    public async Task Without_its_own_exe_it_is_not_available()
    {
        await using var app = WithLoginStart();
        app.LoginStartExe = null; // the test host runs from a dll: AppLauncher.OwnExe() finds no App exe next to it
        using var client = app.CreateAuthedClient();
        var s = await GetSettings(client);
        if (App.Startup.AppLauncher.OwnExe() is null)
        {
            Assert.False(s["startAtLoginAvailable"]!.GetValue<bool>());
            Assert.Contains("built App", s["startAtLoginNote"]!.GetValue<string>());
            Assert.False(File.Exists(FilePath(app)));
        }
        Assert.Contains(s["platform"]!.GetValue<string>(), new[] { "windows", "linux", "other" });
    }

    [Fact]
    public void Exec_arguments_are_quoted_as_the_desktop_entry_spec_says()
    {
        Assert.Equal("\"/opt/my app/DownloadManager.App\"", LoginStart.QuoteExecArgument("/opt/my app/DownloadManager.App"));
        Assert.Equal("\"/a/\\$b/\\\"c\\\"/\\`d\\`/e\\\\f/50%%\"", LoginStart.QuoteExecArgument("/a/$b/\"c\"/`d`/e\\f/50%"));
        // In the file, the string value's backslashes are doubled again.
        Assert.Contains("Exec=\"/a/\\\\$b\" --StartedBy=login\n", LoginStart.DesktopFile("/a/$b", "/a"));
        Assert.Equal("\"C:\\Apps\\DownloadManager.App.exe\" --StartedBy=login", LoginStart.CommandLine(@"C:\Apps\DownloadManager.App.exe"));
    }

    [Fact]
    public async Task At_login_the_App_stays_quiet()
    {
        Assert.False(StartedBy.ShowsStartErrorBox(StartedBy.Login));
        Assert.False(StartedBy.ShowsStartErrorBox("LOGIN"));
        Assert.False(StartedBy.SecondLaunchOpensList(StartedBy.Login));
        Assert.True(StartedBy.IsLoginStart(["--StartedBy=login"]));
        Assert.False(StartedBy.IsLoginStart(["--StartedBy=launcher"]));

        await using var factory = new AppFactory();
        _ = factory.Token;
        var actions = factory.Services.GetRequiredService<App.Tray.TrayActions>();
        Assert.False(actions.TakeFirstRunHint(StartedBy.Login));
        Assert.True(actions.TakeFirstRunHint(null)); // still shown later, to a person
    }
}
