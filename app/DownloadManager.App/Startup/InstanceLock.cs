namespace DownloadManager.App.Startup;

/// <summary>
/// One App at a time per settings file: the App holds <see cref="FileName"/> (next to the settings file) open
/// with no sharing for as long as it runs. A second App (started by the .cmd launcher or by Chrome while the
/// first one is still starting or slow to answer) finds it taken and stops before it opens the Download List,
/// so it never pauses the running App's Downloads or deletes its files.
/// Windows refuses the second open (sharing); Linux / macOS use flock, which .NET takes for FileShare.None.
/// The lock goes with the process, also when it crashes.
/// </summary>
public sealed class InstanceLock : IDisposable
{
    public const string FileName = "app.lock";

    /// <summary>Exit code of an App that stopped because another one holds the lock.</summary>
    public const int AlreadyRunningExitCode = 3;

    readonly FileStream file;

    InstanceLock(FileStream file) => this.file = file;

    /// <summary>The lock file for a settings file (null or empty: the default settings file).</summary>
    public static string PathFor(string? settingsPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(
            string.IsNullOrWhiteSpace(settingsPath) ? Settings.SettingsStore.DefaultFilePath() : settingsPath))!, FileName);

    /// <summary>Takes the lock, or null when another process holds it.</summary>
    public static InstanceLock? TryTake(string lockPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
        try
        {
            return new InstanceLock(new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException) { return null; } // taken (a file that can't be opened at all throws UnauthorizedAccessException)
    }

    /// <summary>
    /// Takes the lock, retrying for a moment: <see cref="IsHeld"/> takes it briefly to look, so a refusal
    /// right then doesn't mean another App runs.
    /// </summary>
    public static InstanceLock? TakeOrWait(string lockPath, TimeSpan? wait = null)
    {
        var deadline = DateTime.UtcNow + (wait ?? TimeSpan.FromSeconds(1));
        while (true)
        {
            if (TryTake(lockPath) is { } taken) return taken;
            if (DateTime.UtcNow >= deadline) return null;
            Thread.Sleep(50);
        }
    }

    /// <summary>Is an App running (or starting) on this settings file? Never creates the lock file.</summary>
    public static bool IsHeld(string lockPath)
    {
        if (!File.Exists(lockPath)) return false;
        try
        {
            using var _ = new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return false; } // can't be opened at all: the App started will say why
    }

    public void Dispose() => file.Dispose();
}
