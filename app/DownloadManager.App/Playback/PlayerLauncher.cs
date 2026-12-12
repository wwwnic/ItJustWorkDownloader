using System.Diagnostics;
using DownloadManager.App.Engine;
using DownloadManager.App.Settings;

namespace DownloadManager.App.Playback;

/// <summary>Starts a video player on a Playback Link. Seam: tests swap in a recorder so no player opens.</summary>
public interface IPlayerLauncher
{
    /// <summary>Where the player is, or null when it can't be found.</summary>
    string? Find();

    /// <summary>Starts the player on <paramref name="url"/>, with <paramref name="slaveUrl"/> as an extra (sound) input.</summary>
    void Open(string player, string url, string? slaveUrl, string? title);
}

/// <summary>VLC: the VlcPath setting, else the usual install folders, else vlc on the PATH.</summary>
public sealed class VlcLauncher(AppSettings settings, ILogger<VlcLauncher> log) : IPlayerLauncher
{
    public string? Find()
    {
        if (!string.IsNullOrWhiteSpace(settings.VlcPath)) return ToolLocator.Resolve(settings.VlcPath);
        foreach (var candidate in UsualPlaces())
            if (File.Exists(candidate)) return candidate;
        return ToolLocator.Resolve("vlc");
    }

    static IEnumerable<string> UsualPlaces()
    {
        if (OperatingSystem.IsWindows())
        {
            foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                var dir = Environment.GetFolderPath(root);
                if (dir.Length > 0) yield return Path.Combine(dir, "VideoLAN", "VLC", "vlc.exe");
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            yield return "/Applications/VLC.app/Contents/MacOS/VLC";
        }
        else
        {
            yield return "/usr/bin/vlc";
            yield return "/snap/bin/vlc";
        }
    }

    public void Open(string player, string url, string? slaveUrl, string? title)
    {
        var psi = new ProcessStartInfo(player) { UseShellExecute = false };
        if (slaveUrl is not null) psi.ArgumentList.Add($"--input-slave={slaveUrl}");
        if (!string.IsNullOrWhiteSpace(title)) psi.ArgumentList.Add($"--meta-title={title}");
        psi.ArgumentList.Add(url);
        try
        {
            using var _ = Process.Start(psi); // the player lives on its own
        }
        catch (Exception e)
        {
            log.LogWarning(e, "Could not start {Player}", player);
            throw;
        }
    }
}
