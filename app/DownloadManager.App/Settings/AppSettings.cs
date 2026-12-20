using System.Security.Cryptography;
using System.Text.Json;

namespace DownloadManager.App.Settings;

/// <summary>User settings, stored as JSON in the settings file.</summary>
public sealed class AppSettings
{
    public const int DefaultMaxDownloads = 3;
    public const int DownloadLimit = 16;
    public int MaxDownloads { get; set; } = DefaultMaxDownloads;
    public const int DefaultPort = 5179;

    /// <summary>Where Downloads are saved.</summary>
    public string DownloadFolder { get; set; } = "";
    /// <summary>Port on 127.0.0.1. 0 = pick a free port (tests).</summary>
    public int Port { get; set; } = DefaultPort;
    /// <summary>Pairing token; every API request must send it in the X-Token header.</summary>
    public string Token { get; set; } = "";
    /// <summary>yt-dlp executable: a path, or a bare name looked up on PATH.</summary>
    public string YtDlpPath { get; set; } = "yt-dlp";
    /// <summary>ffmpeg executable: a path, or a bare name looked up on PATH.</summary>
    public string FfmpegPath { get; set; } = "ffmpeg";
    /// <summary>Connections of a plain file (File Download, or a video that is one file): Segments fetched at once.</summary>
    public int FileConnections { get; set; } = DefaultFileConnections;
    /// <summary>Connections of an HLS / DASH stream: Fragments fetched at once.</summary>
    public int StreamConnections { get; set; } = DefaultStreamConnections;
    public const int DefaultRewindSeconds = 15;
    public static readonly IReadOnlyList<int> RewindChoices = [0, 5, 10, 15, 30, 60];
    public int ResumeRewindSeconds { get; set; } = DefaultRewindSeconds;
    public bool TrackPlayback { get; set; } = true;
    public bool MarkWatchedOnPlay { get; set; } = true;
    /// <summary>VLC executable for Play: a path, or "" to look in the usual places.</summary>
    public string VlcPath { get; set; } = "";
    /// <summary>Ids of the Extensions that paired with the App: Chrome lets them start it (Native Host).</summary>
    public List<string> ChromeExtensions { get; set; } = [];
    /// <summary>The one-time "its icon is in the notification area" message was shown (Tray Icon).</summary>
    public bool TrayHintShown { get; set; }
    /// <summary>Start the App when the person logs in (Windows Run key, Linux XDG autostart). On by default.</summary>
    public bool StartAtLogin { get; set; } = true;

    public const int DefaultFileConnections = 8;
    public const int DefaultStreamConnections = 3;
    public const int MinConnections = 1;
    public const int MaxConnections = 16;

    /// <summary>A connection count within <see cref="MinConnections"/>..<see cref="MaxConnections"/>.</summary>
    public static int ClampConnections(int n) => Math.Clamp(n, MinConnections, MaxConnections);
}

/// <summary>Loads the settings file, fills defaults and generates the token on first run.</summary>
public sealed class SettingsStore
{
    /// <summary>Configuration key (command line / env / test host) overriding the settings file location.</summary>
    public const string PathKey = "SettingsPath";

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public string FilePath { get; }
    public AppSettings Current { get; }
    /// <summary>True when the token was created during this start (first run).</summary>
    public bool TokenGenerated { get; }

    SettingsStore(string filePath, AppSettings current, bool tokenGenerated)
    {
        FilePath = filePath;
        Current = current;
        TokenGenerated = tokenGenerated;
    }

    public static string DefaultFilePath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
            "DownloadManager", "settings.json");

    public static SettingsStore Load(string? filePath)
    {
        filePath = Path.GetFullPath(string.IsNullOrWhiteSpace(filePath) ? DefaultFilePath() : filePath);
        var settings = File.Exists(filePath)
            ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(filePath), Json) ?? new AppSettings()
            : new AppSettings();

        if (string.IsNullOrWhiteSpace(settings.DownloadFolder))
            settings.DownloadFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "DownloadManager");
        if (string.IsNullOrWhiteSpace(settings.YtDlpPath)) settings.YtDlpPath = "yt-dlp";
        if (string.IsNullOrWhiteSpace(settings.FfmpegPath)) settings.FfmpegPath = "ffmpeg";
        if (!AppSettings.RewindChoices.Contains(settings.ResumeRewindSeconds))
            settings.ResumeRewindSeconds = AppSettings.DefaultRewindSeconds;
        if (settings.MaxDownloads is < 1 or > AppSettings.DownloadLimit) settings.MaxDownloads = AppSettings.DefaultMaxDownloads;
        settings.FileConnections = settings.FileConnections == 0 ? AppSettings.DefaultFileConnections : AppSettings.ClampConnections(settings.FileConnections);
        settings.StreamConnections = settings.StreamConnections == 0 ? AppSettings.DefaultStreamConnections : AppSettings.ClampConnections(settings.StreamConnections);
        settings.VlcPath = settings.VlcPath?.Trim() ?? "";
        settings.ChromeExtensions ??= [];

        bool generated = false;
        if (string.IsNullOrWhiteSpace(settings.Token))
        {
            settings.Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
            generated = true;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        File.WriteAllText(filePath, JsonSerializer.Serialize(settings, Json));
        return new SettingsStore(filePath, settings, generated);
    }

    readonly Lock saving = new();

    /// <summary>Writes the current settings back to the settings file (after a change from the web page).</summary>
    public void Save()
    {
        lock (saving)
        {
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Json));
            File.Move(tmp, FilePath, overwrite: true);
        }
    }
}
