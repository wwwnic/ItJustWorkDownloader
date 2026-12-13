using System.Diagnostics;

namespace DownloadManager.App.Tray;

/// <summary>
/// Linux: the Tray Icon drawn by yad (<c>yad --notification</c>), simple but enough. A left click opens the
/// download list and a right click shows the menu (yad 0.40, in Ubuntu and Debian, can't show the menu on a
/// left click).
/// Open items run xdg-open from yad itself; Quit makes yad exit, which the App takes as the person's Quit
/// (asking first with <c>yad --question</c> when Downloads are running, and showing the icon again on No).
/// The tooltip is updated through yad's stdin (<c>--listen</c>).
/// </summary>
public sealed class YadTrayIcon(string yad, TrayActions actions, string? startedBy, ILogger<YadTrayIcon> log) : ITrayIcon
{
    static readonly TimeSpan TooltipEvery = TimeSpan.FromSeconds(2);

    readonly Lock gate = new();
    Process? process;
    Timer? timer;
    string tooltip = TrayMenu.Name;
    volatile bool disposed;

    /// <summary>The icon picture next to the App's exe (copied there by the build).</summary>
    public static string IconPath => Path.Combine(AppContext.BaseDirectory, "tray.png");

    /// <summary>
    /// yad's --menu value: "label!command|...". A path that would break that syntax (! or |) leaves its item out.
    /// Quit is yad's own "quit" (yad exits). Pure.
    /// </summary>
    public static string Menu(string listUrl, string folder, string logFile)
    {
        var items = new List<string>();
        foreach (var item in TrayMenu.Items)
        {
            if (item is not { } i) continue; // yad's menu has no separators
            var command = i.Command switch
            {
                TrayCommand.OpenList => Open(listUrl),
                TrayCommand.OpenFolder => Open(folder),
                TrayCommand.OpenLog => Open(logFile),
                _ => "quit",
            };
            if (command is not null) items.Add($"{i.Label}!{command}");
        }
        return string.Join("|", items);
    }

    /// <summary>The shell command yad runs to open a target, or null when its menu syntax can't hold it. Pure.</summary>
    public static string? Open(string target) =>
        target.Contains('!') || target.Contains('|') ? null : $"xdg-open '{target.Replace("'", "'\\''")}'";

    public void Start()
    {
        if (actions.TakeFirstRunHint(startedBy)) ShowHint();
        Launch();
        timer = new Timer(_ => UpdateTooltip(), null, TooltipEvery, TooltipEvery);
    }

    void Launch()
    {
        lock (gate)
        {
            if (disposed) return;
            tooltip = actions.Tooltip();
            var logFile = actions.LogFilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);
            if (!File.Exists(logFile)) File.AppendAllText(logFile, "");
            var psi = new ProcessStartInfo(yad)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var arg in (string[])[
                         "--notification", "--listen", $"--image={IconPath}", $"--text={tooltip}",
                         $"--command={Open(actions.ListUrl) ?? "menu"}",
                         $"--menu={Menu(actions.ListUrl, actions.DownloadFolder, logFile)}",
                     ])
                psi.ArgumentList.Add(arg);
            var p = Process.Start(psi) ?? throw new InvalidOperationException("yad did not start");
            p.EnableRaisingEvents = true;
            p.Exited += (_, _) => OnExit(p);
            _ = p.StandardOutput.ReadToEndAsync(); // drain; nothing is expected there
            _ = p.StandardError.ReadToEndAsync();
            process = p;
        }
    }

    void OnExit(Process p)
    {
        lock (gate)
        {
            if (disposed || process != p) return;
            process = null;
        }
        // yad exits on its menu's Quit (exit code 0). Anything else: it was closed or crashed; the App keeps running.
        if (p.ExitCode != 0)
        {
            log.LogWarning("The tray icon (yad) stopped with code {Code}; the App keeps running.", p.ExitCode);
            return;
        }
        if (!actions.Run(TrayCommand.Quit, Ask)) Launch(); // No: show the icon again
    }

    /// <summary>yad's question dialog; Yes only on its Quit button.</summary>
    bool Ask(string question)
    {
        try
        {
            using var q = Process.Start(new ProcessStartInfo(yad,
                ["--question", "--title=Download Manager", $"--text={question}", "--button=Quit:0", "--button=Cancel:1", "--center", "--on-top"])
            { UseShellExecute = false });
            if (q is null) return false;
            q.WaitForExit();
            return q.ExitCode == 0;
        }
        catch (Exception) { return false; }
    }

    void ShowHint()
    {
        try
        {
            if (Engine.ToolLocator.Resolve("notify-send") is not { } notify) return;
            using var _ = Process.Start(new ProcessStartInfo(notify, [TrayMenu.Name, TrayMenu.FirstRunHint]) { UseShellExecute = false });
        }
        catch (Exception) { /* only a hint */ }
    }

    void UpdateTooltip()
    {
        var text = actions.Tooltip();
        lock (gate)
        {
            if (disposed || process is not { } p || text == tooltip) return;
            try
            {
                p.StandardInput.WriteLine($"tooltip:{text}");
                p.StandardInput.Flush();
                tooltip = text;
            }
            catch (Exception) { /* yad left; its exit handler deals with it */ }
        }
    }

    public void Dispose()
    {
        Process? p;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            p = process;
            process = null;
        }
        timer?.Dispose();
        if (p is null) return;
        try
        {
            p.StandardInput.WriteLine("quit");
            p.StandardInput.Flush();
            if (!p.WaitForExit(2000)) p.Kill();
        }
        catch (Exception) { try { p.Kill(); } catch (Exception) { } }
        p.Dispose();
    }
}
