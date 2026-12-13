using DownloadManager.App.Engine;
using DownloadManager.App.Settings;

namespace DownloadManager.App.Startup;

/// <summary>Startup can't continue; the message is meant for the user.</summary>
public sealed class StartupException(string message) : Exception(message);

/// <summary>
/// Runs before the server starts listening (StartingAsync): loads settings (creating the token
/// on first run), logs where the settings file is, and verifies yt-dlp and ffmpeg are reachable. The token is never
/// written to the log: it is in the settings file and on the App's page (Settings), and the Extension pairs itself.
/// Later tickets add "Downloading/Waiting → Paused" here.
/// </summary>
public sealed class StartupChecks(SettingsStore settings, IEngine engine, ILogger<StartupChecks> log) : IHostedLifecycleService
{
    public async Task StartingAsync(CancellationToken ct)
    {
        var s = settings.Current;
        await CheckToolsAsync(s, ct);
        Directory.CreateDirectory(s.DownloadFolder);

        if (settings.TokenGenerated)
            log.LogInformation("First run: pairing token created. The Extension pairs itself; to pair by hand, copy it from the App's page (Settings).");
        log.LogInformation("Settings file: {Path}", settings.FilePath);
    }

    async Task CheckToolsAsync(AppSettings s, CancellationToken ct)
    {
        var problems = new List<string>();

        var ytdlp = ToolLocator.Resolve(s.YtDlpPath);
        if (ytdlp is null)
            problems.Add($"yt-dlp not found: '{s.YtDlpPath}'. Install yt-dlp or set \"YtDlpPath\" in {settings.FilePath}.");
        else
        {
            try { await engine.GetVersionAsync(ct); }
            catch (EngineException e)
            {
                problems.Add($"yt-dlp at '{ytdlp}' does not run ({e.Message}). Fix it or set \"YtDlpPath\" in {settings.FilePath}.");
            }
        }

        if (ToolLocator.Resolve(s.FfmpegPath) is null)
            problems.Add($"ffmpeg not found: '{s.FfmpegPath}'. Install ffmpeg or set \"FfmpegPath\" in {settings.FilePath}.");

        if (problems.Count > 0)
            throw new StartupException("Cannot start:\n  " + string.Join("\n  ", problems));
    }

    public Task StartAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken ct) => Task.CompletedTask;
}
