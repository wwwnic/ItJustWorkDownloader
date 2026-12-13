namespace DownloadManager.App.Tray;

/// <summary>What the Tray Icon's menu offers.</summary>
public enum TrayCommand { OpenList = 1, OpenFolder = 2, OpenLog = 3, Quit = 4 }

/// <summary>The Tray Icon's menu, tooltip and Quit question: plain text, the same on every system. Pure.</summary>
public static class TrayMenu
{
    public const string Name = "Download Manager";

    /// <summary>The menu, top to bottom; null is a separator. The first item is the default (double click).</summary>
    public static readonly IReadOnlyList<(TrayCommand Command, string Label)?> Items =
    [
        (TrayCommand.OpenList, "Open download list"),
        (TrayCommand.OpenFolder, "Open downloads folder"),
        null,
        (TrayCommand.OpenLog, "Open log"),
        null,
        (TrayCommand.Quit, "Quit"),
    ];

    public const TrayCommand Default = TrayCommand.OpenList;

    /// <summary>Longest tooltip Windows shows (szTip holds 128 characters with the terminating zero).</summary>
    public const int MaxTooltip = 127;

    /// <summary>"Download Manager", or "Download Manager: 2 downloading, 3 waiting" (parts at zero left out).</summary>
    public static string Tooltip(int downloading, int waiting)
    {
        var parts = new List<string>();
        if (downloading > 0) parts.Add($"{downloading} downloading");
        if (waiting > 0) parts.Add($"{waiting} waiting");
        var text = parts.Count == 0 ? Name : $"{Name}: {string.Join(", ", parts)}";
        return text.Length <= MaxTooltip ? text : text[..MaxTooltip];
    }

    /// <summary>The question before Quit, or null when nothing is Downloading (quit at once).</summary>
    public static string? QuitQuestion(int downloading) => downloading switch
    {
        <= 0 => null,
        1 => "1 Download is running. It will be Paused, and you can resume it from the list. Quit anyway?",
        _ => $"{downloading} Downloads are running. They will be Paused, and you can resume them from the list. Quit anyway?",
    };

    /// <summary>The one-time message when the App first shows its icon.</summary>
    public const string FirstRunHint =
        "Download Manager is running. Click its icon in the notification area to open the download list or quit.";
}
