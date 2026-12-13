using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace DownloadManager.App.Startup;

/// <summary>
/// Starts a normal App (its own exe, <see cref="StartedBy.ChromeArgument"/>) in the background for the Native
/// Host, so that it keeps running after Chrome closes the Native Host. It doesn't inherit the Native Host's
/// stdin/stdout (Chrome's pipes). No window: on Windows the App is a GUI program with a Tray Icon.
/// </summary>
public static class AppLauncher
{
    /// <summary>The App's own exe next to its dll (<c>DownloadManager.App[.exe]</c>); null when there's none (run as <c>dotnet x.dll</c>).</summary>
    public static string? OwnExe()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "DownloadManager.App" + (OperatingSystem.IsWindows() ? ".exe" : ""));
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// The folder the App runs in: its project folder for an App built from source (bin/&lt;config&gt;/&lt;tfm&gt;
    /// under the folder holding DownloadManager.App.csproj, where the web page is built to wwwroot), like the
    /// .cmd launcher; else the exe's own folder.
    /// </summary>
    public static string WorkingFolder(string exeDir)
    {
        var dir = new DirectoryInfo(exeDir);
        for (var i = 0; i < 5 && dir is not null; i++, dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "DownloadManager.App.csproj"))) return dir.FullName;
        return exeDir;
    }

    public static void StartDetached()
    {
        var exe = OwnExe() ?? throw new InvalidOperationException($"no App exe in {AppContext.BaseDirectory}");
        var cwd = WorkingFolder(Path.GetDirectoryName(exe)!);
        if (OperatingSystem.IsWindows()) StartWindows(exe, cwd);
        else StartUnix(exe, cwd);
    }

    // ---- Linux / macOS: in the background, in a new session (setsid) so Chrome stopping the Native Host's
    // process group doesn't stop it; stdin/stdout/stderr to /dev/null.
    const string UnixScript =
        "if command -v setsid >/dev/null 2>&1; then setsid \"$0\" \"$1\" </dev/null >/dev/null 2>&1 &\n" +
        "elif command -v perl >/dev/null 2>&1; then perl -MPOSIX=setsid -e 'setsid(); exec @ARGV or exit 1' \"$0\" \"$1\" </dev/null >/dev/null 2>&1 &\n" +
        "else \"$0\" \"$1\" </dev/null >/dev/null 2>&1 &\nfi";

    static void StartUnix(string exe, string cwd)
    {
        var psi = new ProcessStartInfo("/bin/sh")
        {
            UseShellExecute = false,
            WorkingDirectory = cwd,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(UnixScript);
        psi.ArgumentList.Add(exe);
        psi.ArgumentList.Add(StartedBy.ChromeArgument);
        using var sh = Process.Start(psi) ?? throw new InvalidOperationException("could not run /bin/sh");
        sh.StandardInput.Close();
        if (!sh.WaitForExit(5000)) throw new InvalidOperationException("/bin/sh did not return");
    }

    // ---- Windows: a GUI program (WinExe), so no console window; no inherited handles, out of any job Chrome
    // may have put the Native Host in. It shows its Tray Icon.

    const uint CREATE_BREAKAWAY_FROM_JOB = 0x01000000;
    // A GUI program started without this shows the "working in background" cursor until it shows a window,
    // which the App never does (only its Tray Icon).
    const int STARTF_FORCEOFFFEEDBACK = 0x00000080;
    const int ERROR_ACCESS_DENIED = 5;

    static void StartWindows(string exe, string cwd)
    {
        if (TryCreateProcess(exe, cwd, CREATE_BREAKAWAY_FROM_JOB, out var error)) return;
        // The job doesn't allow leaving it: start inside it rather than not at all.
        if (error == ERROR_ACCESS_DENIED && TryCreateProcess(exe, cwd, 0, out error)) return;
        throw new Win32Exception(error);
    }

    static bool TryCreateProcess(string exe, string cwd, uint flags, out int error)
    {
        var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), dwFlags = STARTF_FORCEOFFFEEDBACK };
        var commandLine = new StringBuilder($"\"{exe}\" {StartedBy.ChromeArgument}");
        if (!CreateProcessW(exe, commandLine, IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, cwd, ref si, out var pi))
        {
            error = Marshal.GetLastWin32Error();
            return false;
        }
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        error = 0;
        return true;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessW(string? lpApplicationName, StringBuilder lpCommandLine, IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes, bool bInheritHandles, uint dwCreationFlags, IntPtr lpEnvironment,
        string? lpCurrentDirectory, ref STARTUPINFO lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr hObject);
}
