namespace DownloadManager.App.Startup;

/// <summary>
/// Who started the App (configuration <c>--StartedBy=...</c>): Chrome through the Native Host, the .cmd
/// launcher, or nobody said (Explorer, the Start menu, a terminal). It decides who hears about a start error
/// and whether a second launch opens the download list.
/// </summary>
public static class StartedBy
{
    public const string Key = "StartedBy";
    public const string Chrome = "chrome";
    public const string Launcher = "launcher";

    /// <summary>The command-line argument the Native Host starts the App with.</summary>
    public const string ChromeArgument = "--" + Key + "=" + Chrome;

    public static bool IsChrome(string? startedBy) => string.Equals(startedBy, Chrome, StringComparison.OrdinalIgnoreCase);

    /// <summary>A start error goes in a message box when a person started the App (Chrome shows it in the popup).</summary>
    public static bool ShowsStartErrorBox(string? startedBy) => !IsChrome(startedBy);

    /// <summary>
    /// A second App (another one already runs) opens the download list only when a person started it from
    /// Explorer or the Start menu: Chrome doesn't need it, and the .cmd launcher opens the list itself.
    /// </summary>
    public static bool SecondLaunchOpensList(string? startedBy) => string.IsNullOrWhiteSpace(startedBy);
}
