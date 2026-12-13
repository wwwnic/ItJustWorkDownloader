using DownloadManager.App.Downloads;
using DownloadManager.App.Logging;
using DownloadManager.App.Settings;
using DownloadManager.App.Startup;

namespace DownloadManager.App.Tray;

/// <summary>
/// What the Tray Icon's menu does, whatever draws the icon (Windows, or yad on Linux). Seams: the shell opener
/// and the confirmation are passed in, so tests run every command without opening anything.
/// </summary>
public sealed class TrayActions(
    SettingsStore settings, DownloadStore store, FileLoggerProvider logFile, IShellOpener shell,
    IHostApplicationLifetime lifetime, ILogger<TrayActions> log)
{
    public string ListUrl => SecondLaunch.ListUrl(settings.Current.Port);
    public string DownloadFolder => settings.Current.DownloadFolder;
    public string LogFilePath => logFile.FilePath;

    /// <summary>Downloads Downloading and Waiting now.</summary>
    public (int Downloading, int Waiting) Counts()
    {
        var all = store.All();
        return (all.Count(d => d.State == DownloadState.Downloading), all.Count(d => d.State == DownloadState.Waiting));
    }

    public string Tooltip()
    {
        try
        {
            var (downloading, waiting) = Counts();
            return TrayMenu.Tooltip(downloading, waiting);
        }
        catch (Exception) { return TrayMenu.Name; }
    }

    /// <summary>
    /// Runs a menu command. <paramref name="confirm"/> asks the Quit question (true: quit). Returns true when
    /// the App is stopping. Problems are logged, never thrown (the tray must keep running).
    /// </summary>
    public bool Run(TrayCommand command, Func<string, bool> confirm)
    {
        try
        {
            switch (command)
            {
                case TrayCommand.OpenList:
                    shell.Open(ListUrl);
                    return false;
                case TrayCommand.OpenFolder:
                    var folder = settings.Current.DownloadFolder;
                    Directory.CreateDirectory(folder);
                    shell.Open(folder);
                    return false;
                case TrayCommand.OpenLog:
                    if (!File.Exists(logFile.FilePath))
                        logFile.Write(FileLoggerProvider.Line(DateTimeOffset.Now, LogLevel.Information, "Tray", "Log opened.", null));
                    shell.Open(logFile.FilePath);
                    return false;
                case TrayCommand.Quit:
                    var question = TrayMenu.QuitQuestion(Counts().Downloading);
                    if (question is not null && !confirm(question)) return false;
                    log.LogInformation("Quit from the tray.");
                    lifetime.StopApplication();
                    return true;
                default:
                    return false;
            }
        }
        catch (Exception e)
        {
            log.LogWarning("Tray command {Command} failed: {Message}", command, e.Message);
            return false;
        }
    }

    /// <summary>
    /// Show the one-time "its icon is in the notification area" message now? Only once ever, and not when
    /// Chrome started the App (the person is busy in Chrome). Marks it shown.
    /// </summary>
    public bool TakeFirstRunHint(string? startedBy)
    {
        if (settings.Current.TrayHintShown || StartedBy.IsChrome(startedBy)) return false;
        settings.Current.TrayHintShown = true;
        try { settings.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogWarning("Could not save the settings: {Message}", e.Message);
        }
        return true;
    }
}
