using DownloadManager.App.Engine;
using DownloadManager.App.Settings;

namespace DownloadManager.App.Startup;

/// <summary>Startup can't continue; the message is meant for the user.</summary>
public sealed class StartupException(string message) : Exception(message);

/// <summary>
/// Runs before the server starts listening (StartingAsync): loads settings (creating the token
/// on first run), prints the pairing token, and verifies yt-dlp and ffmpeg are reachable.
/// Later tickets add "Downloading/Waiting → Paused" here.
/// </summary>
public sealed class StartupChecks(SettingsStore settings, IEngine engine) : IHostedLifecycleService
{
    public async Task StartingAsync(CancellationToken ct)
    {
        var s = settings.Current;
        await CheckToolsAsync(s, ct);
        Directory.CreateDirectory(s.DownloadFolder);

        Console.WriteLine(settings.TokenGenerated
            ? $"First run: pairing token generated. Paste it in the Extension settings:\n  {s.Token}"
            : $"Pairing token: {s.Token}");
        Console.WriteLine($"Settings file: {settings.FilePath}");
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
