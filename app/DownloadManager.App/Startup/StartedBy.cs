namespace DownloadManager.App.Startup;

/// <summary>
/// Who started the App (configuration <c>--StartedBy=...</c>): Chrome through the Native Host, the .cmd
/// launcher, the login (start at login), or nobody said (Explorer, the Start menu, a terminal). It decides who hears about a start error
/// and whether a second launch opens the download list.
/// </summary>
public static class StartedBy
{
    public const string Key = "StartedBy";
    public const string Chrome = "chrome";
    public const string Launcher = "launcher";
    public const string Login = "login";

    /// <summary>The command-line argument the Native Host starts the App with.</summary>
    public const string ChromeArgument = "--" + Key + "=" + Chrome;

    /// <summary>The command-line argument of the start at login entry (<see cref="LoginStart"/>).</summary>
    public const string LoginArgument = "--" + Key + "=" + Login;

    public static bool IsChrome(string? startedBy) => string.Equals(startedBy, Chrome, StringComparison.OrdinalIgnoreCase);

    public static bool IsLogin(string? startedBy) => string.Equals(startedBy, Login, StringComparison.OrdinalIgnoreCase);

    /// <summary>The App was started at login (its args, read before configuration exists).</summary>
    public static bool IsLoginStart(string[] args) => args.Any(a => string.Equals(a, LoginArgument, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A start error goes in a message box when a person started the App. Chrome shows it in the popup; at
    /// login nothing pops up (it's in the log and start-error.txt, which the popup shows if Chrome can't start it).
    /// </summary>
    public static bool ShowsStartErrorBox(string? startedBy) => !IsChrome(startedBy) && !IsLogin(startedBy);

    /// <summary>
    /// A second App (another one already runs) opens the download list only when a person started it from
    /// Explorer or the Start menu: Chrome doesn't need it, and the .cmd launcher opens the list itself.
    /// </summary>
    public static bool SecondLaunchOpensList(string? startedBy) => string.IsNullOrWhiteSpace(startedBy);
}
