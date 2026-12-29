using System.Text.Json;
using System.Text.Json.Nodes;
using DownloadManager.App.Downloads;
using DownloadManager.App.Playback;
using DownloadManager.App.Startup;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace DownloadManager.Tests.Support;

/// <summary>
/// Runs the App in-process (Seam A). Each instance gets its own temp folder
/// holding the settings file and download folder. By default yt-dlp points
/// at the fake (Seam B) and ffmpeg at a dummy file, so no real tools are needed.
/// </summary>
public sealed class AppFactory : WebApplicationFactory<Program>
{
    public const string TokenHeader = "X-Token";

    public string RootDir { get; }
    public string SettingsPath { get; }
    public string DownloadFolder { get; }
    /// <summary>Built web page folder (empty by default; never the real wwwroot).</summary>
    public string WebPageDir { get; }
    public TimeProvider? Clock { get; init; }
    public IDownloadFilePicker? FilePicker { get; init; }

    readonly bool ownsRootDir;

    /// <param name="editSettings">Tweak the settings file before start.</param>
    /// <param name="writeSettings">False → keep whatever settings file is already in <paramref name="rootDir"/>.</param>
    /// <param name="rootDir">Reuse a folder (simulates an App restart). Not deleted on dispose.</param>
    public AppFactory(Action<JsonObject>? editSettings = null, bool writeSettings = true, string? rootDir = null)
    {
        ownsRootDir = rootDir is null;
        RootDir = rootDir ?? Path.Combine(Path.GetTempPath(), "dm-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(RootDir);
        SettingsPath = Path.Combine(RootDir, "settings.json");
        DownloadFolder = Path.Combine(RootDir, "downloads");
        WebPageDir = Path.Combine(RootDir, "web");

        if (writeSettings)
        {
            var settings = new JsonObject
            {
                ["DownloadFolder"] = DownloadFolder,
                ["Port"] = 0,
                ["YtDlpPath"] = YtDlpFake.ExecutablePath,
                ["FfmpegPath"] = CreateDummyFfmpeg(RootDir),
            };
            editSettings?.Invoke(settings);
            File.WriteAllText(SettingsPath, settings.ToJsonString());
        }
    }

    /// <summary>Token as persisted in the settings file (what the user would paste).</summary>
    public string Token
    {
        get
        {
            _ = Services; // make sure the App has started (and generated the token)
            using var doc = JsonDocument.Parse(File.ReadAllText(SettingsPath));
            return doc.RootElement.GetProperty("Token").GetString()!;
        }
    }

    public HttpClient CreateAuthedClient()
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add(TokenHeader, Token);
        return client;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("SettingsPath", SettingsPath);
        builder.UseSetting("ThrowStartupErrors", "true");
        builder.UseSetting("WebPageDir", WebPageDir);
        builder.UseSetting("ChromeHosts", ChromeHosts); // never the real Chrome profile / registry
        if (ChromeHostsDir is not null) builder.UseSetting("ChromeHostsDir", ChromeHostsDir);
        if (NativeHostPath is not null) builder.UseSetting("NativeHostPath", NativeHostPath);
        builder.UseSetting("LoginStart", LoginStart); // never the real Run key / autostart folder
        if (LoginStartDir is not null) builder.UseSetting("LoginStartDir", LoginStartDir);
        if (LoginStartExe is not null) builder.UseSetting("LoginStartExe", LoginStartExe);
        builder.UseSetting("Tray", Tray); // never a real tray icon
        if (TrayYadPath is not null) builder.UseSetting("TrayYadPath", TrayYadPath);
        builder.ConfigureTestServices(s =>
        {
            if (Clock is not null) s.AddSingleton<TimeProvider>(Clock);
            s.AddSingleton<IShellOpener>(Shell); // never open a real browser or file
            s.AddSingleton<IFolderOpener>(FolderOpener); // never open real windows
            if (FilePicker is not null) s.AddSingleton(FilePicker);
            s.AddSingleton<IPlayerLauncher>(Player); // never start a real player
        });
    }

    /// <summary>"off" (default): no Chrome registration. Set "on" together with <see cref="ChromeHostsDir"/>.</summary>
    public string ChromeHosts { get; set; } = "off";
    public string? ChromeHostsDir { get; set; }
    public string? NativeHostPath { get; set; }

    /// <summary>"off" (default): no start at login. Set "on" together with <see cref="LoginStartDir"/>.</summary>
    public string LoginStart { get; set; } = "off";
    public string? LoginStartDir { get; set; }
    public string? LoginStartExe { get; set; }

    /// <summary>"off" (default): no Tray Icon. "on" with <see cref="TrayYadPath"/>: a fake yad draws it.</summary>
    public string Tray { get; set; } = "off";
    public string? TrayYadPath { get; set; }

    /// <summary>Records what the App opens (list page, folder, log) instead of opening it.</summary>
    public RecordingShellOpener Shell { get; } = new();

    public sealed class RecordingShellOpener : IShellOpener
    {
        readonly List<string> opened = [];
        public IReadOnlyList<string> Opened { get { lock (opened) return opened.ToList(); } }
        public void Open(string target) { lock (opened) opened.Add(target); }
    }

    /// <summary>Records open-folder requests instead of launching Explorer / xdg-open.</summary>
    public RecordingFolderOpener FolderOpener { get; } = new();

    public sealed class RecordingFolderOpener : IFolderOpener
    {
        readonly List<string> shown = [];
        public IReadOnlyList<string> Shown { get { lock (shown) return shown.ToList(); } }
        /// <summary>When set, ShowFile throws it (no file manager available).</summary>
        public Exception? Fail { get; set; }
        public void ShowFile(string filePath)
        {
            if (Fail is { } e) throw e;
            lock (shown) shown.Add(filePath);
        }
    }

    /// <summary>Records Play requests instead of starting VLC.</summary>
    public RecordingPlayer Player { get; } = new();

    public sealed class RecordingPlayer : IPlayerLauncher
    {
        readonly List<(string Url, string? Slave, string? Title)> opened = [];
        public IReadOnlyList<(string Url, string? Slave, string? Title)> Opened { get { lock (opened) return opened.ToList(); } }
        /// <summary>False: VLC "not installed".</summary>
        public bool Installed { get; set; } = true;
        public string? Find() => Installed ? "/fake/vlc" : null;
        public IReadOnlyList<string> Options { get; private set; } = [];
        public System.Diagnostics.Process? Open(string player, string url, string? slaveUrl, string? title, IReadOnlyList<string> options)
        {
            lock (opened) opened.Add((url, slaveUrl, title));
            Options = options;
            return null;
        }
    }

    public static string CreateDummyFfmpeg(string dir)
    {
        var path = Path.Combine(dir, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
        File.WriteAllText(path, "dummy ffmpeg for tests");
        return path;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        // The test host can stop just before Program exits its using block.
        // Let it release app.lock before a restart or temporary folder cleanup.
        var lockPath = InstanceLock.PathFor(SettingsPath);
        if (disposing && OperatingSystem.IsWindows())
            SpinWait.SpinUntil(() => !InstanceLock.IsHeld(lockPath), TimeSpan.FromSeconds(1));
        if (ownsRootDir)
            try { Directory.Delete(RootDir, recursive: true); } catch { /* best effort */ }
    }
}
