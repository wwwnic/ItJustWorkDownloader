using System.Diagnostics;
using DownloadManager.App.Engine;
using DownloadManager.App.Settings;

namespace DownloadManager.App.Playback;

/// <summary>Starts a video player on a file or Playback Link. Tests swap in a recorder.</summary>
public interface IPlayerLauncher
{
    /// <summary>Where the player is, or null when it can't be found.</summary>
    string? Find();

    /// <summary>Opens a file path or URL, with <paramref name="slaveUrl"/> as an optional audio input.</summary>
    Process? Open(string player, string source, string? slaveUrl, string? title, IReadOnlyList<string> options);
}

/// <summary>VLC: the VlcPath setting, else the usual install folders, else vlc on the PATH.</summary>
public sealed class VlcLauncher(AppSettings settings, ILogger<VlcLauncher> log) : IPlayerLauncher
{
    public string? Find()
    {
        if (!string.IsNullOrWhiteSpace(settings.VlcPath)) return Runnable(ToolLocator.Resolve(settings.VlcPath));
        foreach (var candidate in UsualPlaces())
            if (File.Exists(candidate)) return candidate;
        return Runnable(ToolLocator.Resolve("vlc"));
    }

    string? Runnable(string? path)
    {
        if (path is null || IsSafePlayer(path, OperatingSystem.IsWindows())) return path;
        log.LogWarning("Not starting {Player}: on Windows the player must be an .exe", path);
        return null;
    }

    /// <summary>
    /// On Windows only an .exe: a .bat / .cmd runs through cmd.exe, which reads the arguments again, so a video title
    /// (chosen by its site) could run commands. Elsewhere arguments reach the program as they are.
    /// </summary>
    internal static bool IsSafePlayer(string path, bool windows) =>
        !windows || string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase);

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

    public Process? Open(string player, string source, string? slaveUrl, string? title, IReadOnlyList<string> options)
    {
        var psi = new ProcessStartInfo(player) { UseShellExecute = false };
        foreach (var option in options) psi.ArgumentList.Add(option);
        if (slaveUrl is not null) psi.ArgumentList.Add($"--input-slave={slaveUrl}");
        if (!string.IsNullOrWhiteSpace(title)) psi.ArgumentList.Add($"--meta-title={title}");
        psi.ArgumentList.Add(source);
        try
        {
            return Process.Start(psi) ?? throw new InvalidOperationException("VLC failed to start.");
        }
        catch (Exception e)
        {
            log.LogWarning(e, "Could not start {Player}", player);
            throw;
        }
    }
}
