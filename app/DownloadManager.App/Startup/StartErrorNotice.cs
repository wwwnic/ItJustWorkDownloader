using System.Diagnostics;

namespace DownloadManager.App.Startup;

/// <summary>
/// Tells the person why the App didn't start when they started it themselves (Chrome shows the reason in the
/// popup instead). Windows: a message box. Linux: a desktop notification when notify-send is there (the
/// message is also on stderr and in the log). Never throws.
/// </summary>
public static class StartErrorNotice
{
    public static void Show(string? startedBy, string message)
    {
        if (!StartedBy.ShowsStartErrorBox(startedBy)) return;
        try
        {
            if (OperatingSystem.IsWindows()) WindowsUi.ShowError(message);
            else if (OperatingSystem.IsLinux() && Engine.ToolLocator.Resolve("notify-send") is { } notify)
            {
                using var p = Process.Start(new ProcessStartInfo(notify, ["--urgency=critical", "Download Manager", message]) { UseShellExecute = false });
                p?.WaitForExit(3000);
            }
        }
        catch (Exception) { /* nothing more to try */ }
    }
}
