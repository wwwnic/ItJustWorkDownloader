using System.Diagnostics;

namespace DownloadManager.App.Downloads;

/// <summary>Shows a file in the OS file manager. Seam: tests swap in a recorder so no window opens.</summary>
public interface IFolderOpener
{
    void ShowFile(string filePath);
}

/// <summary>Windows: Explorer with the file selected. Linux: xdg-open on its folder. macOS: Finder reveal.</summary>
public sealed class OsFolderOpener(ILogger<OsFolderOpener> log) : IFolderOpener
{
    public void ShowFile(string filePath)
    {
        var psi = OperatingSystem.IsWindows()
            // One raw argument string: ArgumentList would quote "/select,..." as a whole and Explorer misreads it.
            // Explorer exits 1 even on success, so the exit code is not checked.
            ? new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"")
            : OperatingSystem.IsMacOS()
                ? new ProcessStartInfo("open", ["-R", filePath])
                : new ProcessStartInfo("xdg-open", [Path.GetDirectoryName(filePath)!]);
        psi.UseShellExecute = false;
        try
        {
            using var _ = Process.Start(psi); // fire and forget
        }
        catch (Exception e)
        {
            log.LogWarning(e, "Could not open the folder of {File}", filePath);
            throw;
        }
    }
}
