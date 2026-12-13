using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DownloadManager.App.Startup;

namespace DownloadManager.App.Tray;

/// <summary>
/// Windows: the Tray Icon in the notification area, in plain Win32 (no WinForms). One thread owns a hidden
/// window, the icon and the message loop. Left or right click: the menu. Double click: the download list.
/// The tooltip follows the Download counts; the icon comes back when Explorer restarts ("TaskbarCreated").
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsTrayIcon(TrayActions actions, string? startedBy, ILogger<WindowsTrayIcon> log) : ITrayIcon
{
    const uint WM_APP_TRAY = 0x8000 + 1; // WM_APP + 1: the icon's mouse messages
    const uint WM_CLOSE = 0x0010, WM_DESTROY = 0x0002, WM_TIMER = 0x0113, WM_NULL = 0x0000;
    const uint WM_LBUTTONUP = 0x0202, WM_LBUTTONDBLCLK = 0x0203, WM_RBUTTONUP = 0x0205, WM_CONTEXTMENU = 0x007B;
    const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_INFO = 0x10;
    const uint NIIF_INFO = 1;
    const uint MF_STRING = 0, MF_SEPARATOR = 0x800;
    const uint TPM_RIGHTBUTTON = 0x2, TPM_RETURNCMD = 0x100, TPM_NONOTIFY = 0x80, TPM_BOTTOMALIGN = 0x20;
    const uint IMAGE_ICON = 1, LR_LOADFROMFILE = 0x10, LR_DEFAULTCOLOR = 0;
    const int SM_CXSMICON = 49, SM_CYSMICON = 50;
    const nuint TooltipTimer = 1, ClickTimer = 2;
    const uint TooltipEveryMs = 2000;
    static readonly IntPtr IDI_APPLICATION = 32512;
    static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4;

    readonly ManualResetEventSlim ready = new();
    Thread? thread;
    WndProc? proc; // kept alive: the window calls it
    IntPtr hwnd, hicon;
    uint taskbarCreated;
    string tooltip = TrayMenu.Name;
    // The menu or a command (the Quit question) is open: clicks wait, so a second menu or question can't stack up.
    bool busy;
    // After a double click the shell sends one more left-button-up: it must not open the menu too.
    bool swallowNextUp;

    /// <summary>The icon file next to the exe (copied there by the build), else the exe's own icon.</summary>
    public static string IconPath => Path.Combine(AppContext.BaseDirectory, "app.ico");

    public void Start()
    {
        thread = new Thread(Run) { IsBackground = true, Name = "Tray icon" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait(TimeSpan.FromSeconds(5));
    }

    void Run()
    {
        try
        {
            // Sharp icon and dialogs at 125-200 % (this thread makes the App's only windows).
            try { SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2); } catch (EntryPointNotFoundException) { }

            proc = WindowProc;
            var instance = GetModuleHandleW(null);
            var cls = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(proc),
                hInstance = instance,
                lpszClassName = "DownloadManagerTray",
            };
            if (RegisterClassExW(ref cls) == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            // A hidden top-level window (not message-only): only those receive the "TaskbarCreated" broadcast.
            hwnd = CreateWindowExW(0, cls.lpszClassName, TrayMenu.Name, 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            if (hwnd == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
            hicon = LoadTrayIcon();
            tooltip = actions.Tooltip();
            if (!AddIcon()) log.LogWarning("The tray icon could not be added (Explorer not running?); it comes back when Explorer starts.");
            SetTimer(hwnd, TooltipTimer, TooltipEveryMs, IntPtr.Zero);
            if (actions.TakeFirstRunHint(startedBy)) ShowBalloon(TrayMenu.FirstRunHint);
        }
        catch (Exception e)
        {
            log.LogWarning("No tray icon: {Message}", e.Message);
            ready.Set();
            return;
        }
        ready.Set();

        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    IntPtr LoadTrayIcon()
    {
        int cx = GetSystemMetrics(SM_CXSMICON), cy = GetSystemMetrics(SM_CYSMICON);
        if (File.Exists(IconPath))
        {
            var icon = LoadImageW(IntPtr.Zero, IconPath, IMAGE_ICON, cx, cy, LR_LOADFROMFILE);
            if (icon != IntPtr.Zero) return icon;
        }
        if (AppLauncher.OwnExe() is { } exe && ExtractIconExW(exe, 0, IntPtr.Zero, out var small, 1) > 0 && small != IntPtr.Zero) return small;
        return LoadIconW(IntPtr.Zero, IDI_APPLICATION);
    }

    NOTIFYICONDATAW Data(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = hwnd,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = WM_APP_TRAY,
        hIcon = hicon,
        szTip = tooltip,
        szInfo = "",
        szInfoTitle = "",
    };

    bool AddIcon()
    {
        var data = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP);
        return Shell_NotifyIconW(NIM_ADD, ref data);
    }

    void ShowBalloon(string text)
    {
        var data = Data(NIF_INFO);
        data.szInfo = text;
        data.szInfoTitle = TrayMenu.Name;
        data.dwInfoFlags = NIIF_INFO;
        Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    void UpdateTooltip()
    {
        var text = actions.Tooltip();
        if (text == tooltip) return;
        tooltip = text;
        var data = Data(NIF_TIP);
        Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    IntPtr WindowProc(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (msg == taskbarCreated && taskbarCreated != 0)
            {
                AddIcon(); // Explorer restarted: its tray is new and empty
                return IntPtr.Zero;
            }
            switch (msg)
            {
                case WM_APP_TRAY:
                    OnIconMessage((uint)(lParam.ToInt64() & 0xFFFF));
                    return IntPtr.Zero;
                case WM_TIMER when wParam == (IntPtr)TooltipTimer:
                    UpdateTooltip();
                    return IntPtr.Zero;
                case WM_TIMER when wParam == (IntPtr)ClickTimer:
                    KillTimer(h, ClickTimer);
                    if (!busy) ShowMenu(); // a single left click (no second click came)
                    return IntPtr.Zero;
                case WM_CLOSE:
                    var data = Data(0);
                    Shell_NotifyIconW(NIM_DELETE, ref data);
                    DestroyWindow(h);
                    return IntPtr.Zero;
                case WM_DESTROY:
                    PostQuitMessage(0);
                    return IntPtr.Zero;
            }
        }
        catch (Exception e)
        {
            log.LogWarning("Tray icon: {Message}", e.Message);
        }
        return DefWindowProcW(h, msg, wParam, lParam);
    }

    void OnIconMessage(uint mouse)
    {
        if (busy) return;
        switch (mouse)
        {
            case WM_LBUTTONUP:
                // A double click comes as up, double-click, up: the last up is part of it.
                if (swallowNextUp) { swallowNextUp = false; break; }
                // Wait for a possible second click: a double click opens the list, a single one the menu.
                SetTimer(hwnd, ClickTimer, GetDoubleClickTime(), IntPtr.Zero);
                break;
            case WM_LBUTTONDBLCLK:
                KillTimer(hwnd, ClickTimer);
                swallowNextUp = true;
                Run(TrayMenu.Default);
                break;
            case WM_RBUTTONUP:
            case WM_CONTEXTMENU:
                KillTimer(hwnd, ClickTimer);
                swallowNextUp = false;
                ShowMenu();
                break;
        }
    }

    void ShowMenu()
    {
        if (busy) return;
        var menu = CreatePopupMenu();
        try
        {
            foreach (var item in TrayMenu.Items)
            {
                if (item is { } i) AppendMenuW(menu, MF_STRING, (nuint)i.Command, i.Label);
                else AppendMenuW(menu, MF_SEPARATOR, 0, null);
            }
            SetMenuDefaultItem(menu, (uint)TrayMenu.Default, 0);
            GetCursorPos(out var at);
            SetForegroundWindow(hwnd); // else the menu doesn't close when clicking elsewhere
            busy = true;
            int chosen;
            try { chosen = TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY | TPM_BOTTOMALIGN, at.X, at.Y, hwnd, IntPtr.Zero); }
            finally { busy = false; }
            PostMessageW(hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
            if (chosen > 0) Run((TrayCommand)chosen);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    void Run(TrayCommand command)
    {
        // The Quit question is a message box: its own message loop keeps delivering icon clicks meanwhile.
        busy = true;
        try { actions.Run(command, question => WindowsUi.AskYesNo(question, hwnd)); }
        finally { busy = false; }
    }

    public void Dispose()
    {
        if (hwnd != IntPtr.Zero) PostMessageW(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        thread?.Join(TimeSpan.FromSeconds(3));
        ready.Dispose();
    }

    // ---- Win32 ----

    delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam, lParam;
        public uint time;
        public POINT pt;
        public uint lPrivate;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATAW data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern uint ExtractIconExW(string file, int index, IntPtr large, out IntPtr small, uint icons);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern ushort RegisterClassExW(ref WNDCLASSEXW cls);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int w, int h,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] static extern IntPtr DefWindowProcW(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] static extern int GetMessageW(out MSG msg, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref MSG msg);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern nuint SetTimer(IntPtr h, nuint id, uint ms, IntPtr func);
    [DllImport("user32.dll")] static extern bool KillTimer(IntPtr h, nuint id);
    [DllImport("user32.dll")] static extern uint GetDoubleClickTime();
    [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool AppendMenuW(IntPtr menu, uint flags, nuint id, string? text);
    [DllImport("user32.dll")] static extern bool SetMenuDefaultItem(IntPtr menu, uint item, uint byPosition);
    [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr h, IntPtr tpm);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr LoadImageW(IntPtr instance, string name, uint type, int cx, int cy, uint load);
    [DllImport("user32.dll")] static extern IntPtr LoadIconW(IntPtr instance, IntPtr name);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
}
