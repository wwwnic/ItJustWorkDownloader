using System.Diagnostics;

namespace DownloadManager.App.Startup;

/// <summary>Opens an address, a file or a folder with what the system uses for it. Seam: tests record instead.</summary>
public interface IShellOpener
{
    void Open(string target);
}

/// <summary>Windows: the shell (default browser, editor, Explorer). Linux: xdg-open. macOS: open.</summary>
public sealed class OsShellOpener : IShellOpener
{
    public void Open(string target)
    {
        var psi = OperatingSystem.IsWindows()
            ? new ProcessStartInfo(target) { UseShellExecute = true }
            : new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open", [target]) { UseShellExecute = false };
        using var _ = Process.Start(psi);
    }
}
