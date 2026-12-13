using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DownloadManager.App.Startup;

/// <summary>The few Windows calls the App needs outside the Tray Icon: a message box and the parent's console.</summary>
[SupportedOSPlatform("windows")]
public static class WindowsUi
{
    public const string Title = "Download Manager";

    const uint MB_OK = 0x0, MB_YESNO = 0x4, MB_ICONERROR = 0x10, MB_ICONWARNING = 0x30, MB_SETFOREGROUND = 0x10000, MB_TOPMOST = 0x40000;
    const int IDYES = 6;
    const int ATTACH_PARENT_PROCESS = -1;

    /// <summary>An error the user must see (the App has no console). Never throws.</summary>
    public static void ShowError(string message, IntPtr owner = default)
    {
        try { MessageBoxW(owner, message, Title, MB_OK | MB_ICONERROR | MB_SETFOREGROUND | MB_TOPMOST); }
        catch (Exception) { /* no desktop (service, test): nothing to show it on */ }
    }

    /// <summary>A yes / no question; false when it can't be shown.</summary>
    public static bool AskYesNo(string question, IntPtr owner = default)
    {
        try { return MessageBoxW(owner, question, Title, MB_YESNO | MB_ICONWARNING | MB_SETFOREGROUND | MB_TOPMOST) == IDYES; }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// When the App was started from a terminal, write the log there too (a GUI program gets no console of its
    /// own). Must run before anything touches <see cref="Console"/>. False when there is no parent console.
    /// </summary>
    public static bool AttachToParentConsole()
    {
        try { return AttachConsole(ATTACH_PARENT_PROCESS); }
        catch (Exception) { return false; }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AttachConsole(int processId);
}
