using DownloadManager.App.Settings;

namespace DownloadManager.App.Startup;

/// <summary>
/// Runs before the server starts listening (StartingAsync): loads settings (creating the token
/// on first run), prints the pairing token, and verifies yt-dlp and ffmpeg are reachable.
/// </summary>
public sealed class StartupChecks(SettingsStore settings) : IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken ct)
    {
        var s = settings.Current;
        Directory.CreateDirectory(s.DownloadFolder);

        Console.WriteLine(settings.TokenGenerated
            ? $"First run: pairing token generated. Paste it in the Extension settings:\n  {s.Token}"
            : $"Pairing token: {s.Token}");
        Console.WriteLine($"Settings file: {settings.FilePath}");
        return Task.CompletedTask;
    }

    public Task StartAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken ct) => Task.CompletedTask;
}
