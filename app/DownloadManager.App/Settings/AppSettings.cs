using System.Security.Cryptography;
using System.Text.Json;

namespace DownloadManager.App.Settings;

/// <summary>User settings, stored as JSON in the settings file.</summary>
public sealed class AppSettings
{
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
}
