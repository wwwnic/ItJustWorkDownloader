using System.Text;

namespace DownloadManager.App.Engine;

public sealed partial class YtDlpEngine
{
    /// <summary>
    /// The App's own folder for yt-dlp, next to the settings file (so it belongs to this user): "cookies" holds the
    /// temporary cookie files, "plugins" the plugin that keeps them on their host.
    /// </summary>
    readonly string WorkDir;

    string CookiesDir => Path.Combine(WorkDir, "cookies");
    string PluginsDir => Path.Combine(WorkDir, "plugins");

    public const string PluginFileName = "itjustwork_host_only_cookies.py";

    /// <summary>
    /// yt-dlp plugin, imported at its start. yt-dlp (Python's cookie jar) sends a cookie of the file to every
    /// subdomain of its host, while Chrome sends a host-only cookie to that exact host. This makes cookies that
    /// name no domain (all of the App's) host-only again, in every jar yt-dlp builds, redirects included.
    /// </summary>
    public const string PluginSource = """
        # Written by ItJustWorkDownloader; rewritten at each run. Makes cookies that name no domain host-only,
        # as browsers do (Python's cookie jar sends them to every subdomain by default).
        import http.cookiejar

        _init = http.cookiejar.DefaultCookiePolicy.__init__

        def _host_only_init(self, *args, **kwargs):
            _init(self, *args, **kwargs)
            self.strict_ns_domain |= http.cookiejar.DefaultCookiePolicy.DomainStrictNonDomain

        http.cookiejar.DefaultCookiePolicy.__init__ = _host_only_init

        """;

    /// <summary>
    /// yt-dlp flags for <paramref name="headers"/>: Referer, user agent and Origin as flags (they apply to every
    /// request, segments included), cookies through <paramref name="cookieFile"/> with the plugin directory that keeps
    /// them on their host. Nothing when null.
    /// </summary>
    internal static IReadOnlyList<string> HeaderArgs(RequestHeaders? headers, string? cookieFile, string? pluginDir)
    {
        var args = new List<string>();
        if (headers?.Referrer is { } referrer) args.AddRange(["--referer", referrer]);
        if (headers?.UserAgent is { } userAgent) args.AddRange(["--user-agent", userAgent]);
        if (headers?.Origin is { } origin) args.AddRange(["--add-headers", "Origin:" + origin]);
        if (cookieFile is not null)
        {
            if (pluginDir is not null) args.AddRange(["--plugin-dirs", pluginDir]);
            args.AddRange(["--cookies", cookieFile]);
        }
        return args;
    }

    /// <summary>
    /// Runs <paramref name="run"/> with the flags for <paramref name="headers"/>. Cookies go to yt-dlp in a temporary
    /// Netscape cookie file (never on the command line), host-only for <paramref name="url"/>'s host like the Cookie
    /// header Chrome sent there, and deleted once yt-dlp has exited.
    /// </summary>
    async Task<T> WithHeaderArgsAsync<T>(string url, RequestHeaders? headers, Func<IReadOnlyList<string>, Task<T>> run)
    {
        string? cookieFile = null, pluginDir = null;
        if (CookieLines(url, headers?.Cookies) is { } lines)
        {
            pluginDir = WritePlugin();
            cookieFile = WriteCookieFile(lines);
        }
        try
        {
            return await run(HeaderArgs(headers, cookieFile, pluginDir));
        }
        finally
        {
            if (cookieFile is not null) TryDelete(cookieFile);
        }
    }

    /// <summary>
    /// Cookie header value → Netscape cookie file content for <paramref name="url"/>'s host (no domain flag, so the
    /// plugin keeps them host-only; Secure when the URL is https, so a redirect to http doesn't carry them). Null when
    /// there are no cookies.
    /// </summary>
    internal static string? CookieLines(string url, string? cookieHeader)
    {
        if (string.IsNullOrWhiteSpace(cookieHeader) || !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Host.Length == 0)
            return null;
        var secure = u.Scheme == Uri.UriSchemeHttps ? "TRUE" : "FALSE";
        var lines = new StringBuilder("# Netscape HTTP Cookie File\n");
        var any = false;
        foreach (var pair in cookieHeader.Split(';'))
        {
            var eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            var name = pair[..eq].Trim();
            var value = pair[(eq + 1)..].Trim();
            if (name.Length == 0 || name.Any(c => char.IsControl(c) || c == ' ') || value.Any(char.IsControl)) continue;
            lines.Append($"{u.Host}\tFALSE\t/\t{secure}\t0\t{name}\t{value}\n");
            any = true;
        }
        return any ? lines.ToString() : null;
    }

    /// <summary>Writes <paramref name="content"/> to a new cookie file only this user can read; returns its path.</summary>
    string WriteCookieFile(string content)
    {
        CreatePrivateDirectory(CookiesDir);
        var path = Path.Combine(CookiesDir, $"cookies-{Guid.NewGuid():N}.txt");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var w = new StreamWriter(path, new UTF8Encoding(false), options)) w.Write(content);
        return path;
    }

    /// <summary>(Re)writes the plugin; returns the directory to pass to --plugin-dirs.</summary>
    string WritePlugin()
    {
        CreatePrivateDirectory(PluginsDir);
        var extractorDir = Path.Combine(PluginsDir, "itjustwork", "yt_dlp_plugins", "extractor");
        Directory.CreateDirectory(extractorDir);
        var file = Path.Combine(extractorDir, PluginFileName);
        if (!File.Exists(file) || File.ReadAllText(file) != PluginSource) File.WriteAllText(file, PluginSource);
        return PluginsDir;
    }

    static void CreatePrivateDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>
    /// Cookie files left behind when the App was killed while yt-dlp ran (and those of older versions, which
    /// were written to the temp folder): deleted at start, before any Download runs.
    /// </summary>
    void DeleteLeftoverCookieFiles()
    {
        try
        {
            if (Directory.Exists(CookiesDir))
                foreach (var f in Directory.EnumerateFiles(CookiesDir)) TryDelete(f);
            foreach (var f in Directory.EnumerateFiles(Path.GetTempPath(), "dm-cookies-*.txt")) TryDelete(f);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
