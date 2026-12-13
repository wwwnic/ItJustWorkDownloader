using System.Text;
using DownloadManager.App.Settings;

namespace DownloadManager.App.Startup;

/// <summary>
/// Start at login: the App's exe registered to start, with <see cref="StartedBy.LoginArgument"/>, when the person
/// logs in. Windows: a value in HKCU\...\Run. Linux: an XDG autostart file. Follows the setting
/// <see cref="AppSettings.StartAtLogin"/> on every normal start (so the entry follows the exe if it moves), and
/// at once when the setting is changed from the web page. Problems at start are logged, never fatal.
/// </summary>
public sealed class LoginStart(SettingsStore store, IConfiguration config, ILogger<LoginStart> log) : IHostedService
{
    /// <summary>Configuration: "off" turns it off (tests, e2e scripts): nothing is written or removed.</summary>
    public const string SwitchKey = "LoginStart";
    /// <summary>Configuration: write the XDG autostart file into this folder, on any OS (tests).</summary>
    public const string DirKey = "LoginStartDir";
    /// <summary>Configuration: the exe the entry starts, instead of the App's own (tests).</summary>
    public const string ExeKey = "LoginStartExe";

    /// <summary>Name of the Windows Run value; also the Linux file's name (+ .desktop).</summary>
    public const string EntryName = "ItJustWorkDownloader";
    public const string DesktopFileName = EntryName + ".desktop";

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    // Task Manager's "Disabled" mark for a Run value lives here (first byte 3 = disabled).
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    readonly Lock gate = new();

    bool SwitchedOff => string.Equals(config[SwitchKey], "off", StringComparison.OrdinalIgnoreCase);
    string? TestDir => config[DirKey] is { Length: > 0 } d ? Path.GetFullPath(d) : null;
    bool UsesWindowsRegistry => OperatingSystem.IsWindows() && TestDir is null;

    string? Exe() => config[ExeKey] is { Length: > 0 } given ? Path.GetFullPath(given) : AppLauncher.OwnExe();

    /// <summary>Why the App can't start at login here (shown under the checkbox), or null when it can.</summary>
    public string? Unavailable()
    {
        if (SwitchedOff) return "Turned off for this App (LoginStart=off).";
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && TestDir is null)
            return "Not available on this system.";
        if (Exe() is null) return "Only for the built App (it isn't running from its own exe).";
        return null;
    }

    public static string Platform =>
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsLinux() ? "linux" : "other";

    public Task StartAsync(CancellationToken ct)
    {
        if (Unavailable() is null)
        {
            try { Apply(store.Current.StartAtLogin, fromSettings: false); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                log.LogWarning("Could not {Action} the start at login: {Message}",
                    store.Current.StartAtLogin ? "set up" : "remove", e.Message);
            }
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

    /// <summary>
    /// Writes (on) or removes (off) the entry. <paramref name="fromSettings"/>: the person just turned it on in
    /// Settings, so on Windows Task Manager's "Disabled" mark is cleared too. Throws when it can't be done.
    /// Does nothing when <see cref="Unavailable"/>.
    /// </summary>
    public void Apply(bool on, bool fromSettings)
    {
        if (Unavailable() is not null) return;
        var exe = Exe()!;
        lock (gate)
        {
            if (UsesWindowsRegistry)
            {
                if (OperatingSystem.IsWindows()) ApplyWindows(on, CommandLine(exe), fromSettings);
                return;
            }
            var path = DesktopFilePath();
            if (on)
            {
                var content = DesktopFile(exe, AppLauncher.WorkingFolder(Path.GetDirectoryName(exe)!));
                var existing = File.Exists(path) ? File.ReadAllText(path) : null;
                if (existing == content) return;
                // The desktop's own startup settings turned it off (like Task Manager on Windows): that choice
                // stays, unless the person just turned it on in Settings.
                if (existing is not null && !fromSettings && TurnedOffByDesktop(existing))
                {
                    log.LogInformation("Start at login is turned off in the desktop's startup settings ({Path}).", path);
                    return;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, content);
                log.LogInformation("The App will start at login ({Path}).", path);
            }
            else if (File.Exists(path))
            {
                File.Delete(path);
                log.LogInformation("The App won't start at login any more.");
            }
        }
    }

    /// <summary>
    /// The entry is there but turned off outside the App: in Task Manager's Startup apps (Windows) or the
    /// desktop's startup settings (Linux). Settings then shows it unticked, and ticking it turns it on again.
    /// </summary>
    public bool TurnedOffOutside()
    {
        if (Unavailable() is not null) return false;
        try
        {
            lock (gate)
            {
                if (UsesWindowsRegistry) return OperatingSystem.IsWindows() && DisabledInTaskManager();
                var path = DesktopFilePath();
                return File.Exists(path) && TurnedOffByDesktop(File.ReadAllText(path));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>An autostart file the desktop turned off (<c>Hidden=true</c> or <c>X-GNOME-Autostart-enabled=false</c>).</summary>
    public static bool TurnedOffByDesktop(string desktopFile) =>
        desktopFile.Split('\n').Select(l => l.Split('=', 2)).Where(kv => kv.Length == 2).Any(kv =>
            (Is(kv[0], "Hidden") && Is(kv[1], "true")) || (Is(kv[0], "X-GNOME-Autostart-enabled") && Is(kv[1], "false")));

    // Desktop entry spec: spaces around '=' are ignored.
    static bool Is(string part, string expected) => string.Equals(part.Trim(), expected, StringComparison.OrdinalIgnoreCase);

    string DesktopFilePath() => Path.Combine(TestDir ?? AutostartDir(), DesktopFileName);

    /// <summary>Task Manager's Startup apps has it Disabled (its mark: first byte odd, e.g. 03; 02 is Enabled).</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static bool DisabledInTaskManager()
    {
        using var approved = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(ApprovedKey);
        return approved?.GetValue(EntryName) is byte[] { Length: > 0 } mark && (mark[0] & 1) == 1;
    }

    /// <summary>The Windows Run value's data: the quoted exe and the login argument.</summary>
    public static string CommandLine(string exe) => $"\"{exe}\" {StartedBy.LoginArgument}";

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    void ApplyWindows(bool on, string commandLine, bool fromSettings)
    {
        using var run = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
        if (on)
        {
            if (run.GetValue(EntryName) as string != commandLine)
            {
                run.SetValue(EntryName, commandLine);
                log.LogInformation("The App will start with Windows.");
            }
            if (fromSettings)
            {
                using var approved = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
                approved?.DeleteValue(EntryName, throwOnMissingValue: false);
            }
        }
        else if (run.GetValue(EntryName) is not null)
        {
            run.DeleteValue(EntryName, throwOnMissingValue: false);
            log.LogInformation("The App won't start with Windows any more.");
        }
    }

    /// <summary>~/.config/autostart (or $XDG_CONFIG_HOME/autostart).</summary>
    static string AutostartDir()
    {
        var configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrWhiteSpace(configHome) || !Path.IsPathRooted(configHome))
            configHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(configHome, "autostart");
    }

    /// <summary>The XDG autostart file: starts <paramref name="exe"/> with the login argument in <paramref name="workingFolder"/>.</summary>
    public static string DesktopFile(string exe, string workingFolder)
    {
        var sb = new StringBuilder();
        sb.Append("[Desktop Entry]\n");
        sb.Append("Type=Application\n");
        sb.Append("Name=Download Manager\n");
        sb.Append("Comment=Starts the Download Manager App in the background (its icon is in the tray)\n");
        sb.Append("Exec=").Append(EscapeValue(QuoteExecArgument(exe))).Append(' ').Append(StartedBy.LoginArgument).Append('\n');
        sb.Append("Path=").Append(EscapeValue(workingFolder)).Append('\n');
        sb.Append("Terminal=false\n");
        sb.Append("X-GNOME-Autostart-enabled=true\n");
        return sb.ToString();
    }

    /// <summary>
    /// An Exec argument, quoted (desktop entry spec): inside double quotes, <c>" ` $ \</c> take a backslash;
    /// <c>%</c> is doubled (field codes).
    /// </summary>
    public static string QuoteExecArgument(string arg)
    {
        var sb = new StringBuilder("\"");
        foreach (var c in arg)
        {
            if (c is '"' or '`' or '$' or '\\') sb.Append('\\');
            sb.Append(c);
            if (c == '%') sb.Append('%');
        }
        return sb.Append('"').ToString();
    }

    /// <summary>A desktop entry string value: backslashes doubled, line breaks escaped.</summary>
    static string EscapeValue(string value) =>
        value.Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t");
}
