using System.Text;

namespace DownloadManager.App.Engine;

public sealed partial class YtDlpEngine
{
    /// <summary>
    /// yt-dlp flags for <paramref name="headers"/>: Referer, user agent and Origin as flags (they apply to every
    /// request, segments included), cookies through <paramref name="cookieFile"/>. Nothing when null.
    /// </summary>
    internal static IReadOnlyList<string> HeaderArgs(RequestHeaders? headers, string? cookieFile)
    {
        var args = new List<string>();
        if (headers?.Referrer is { } referrer) args.AddRange(["--referer", referrer]);
        if (headers?.UserAgent is { } userAgent) args.AddRange(["--user-agent", userAgent]);
        if (headers?.Origin is { } origin) args.AddRange(["--add-headers", "Origin:" + origin]);
        if (cookieFile is not null) args.AddRange(["--cookies", cookieFile]);
        return args;
    }

    /// <summary>
    /// Runs <paramref name="run"/> with the flags for <paramref name="headers"/>. Cookies go to yt-dlp in a temporary
    /// Netscape cookie file (never on the command line), scoped to <paramref name="url"/>'s host like the Cookie
    /// header Chrome sent there, and deleted once yt-dlp has exited.
    /// </summary>
    static async Task<T> WithHeaderArgsAsync<T>(string url, RequestHeaders? headers, Func<IReadOnlyList<string>, Task<T>> run)
    {
        var cookieFile = WriteCookieFile(url, headers?.Cookies);
        try
        {
            return await run(HeaderArgs(headers, cookieFile));
        }
        finally
        {
            if (cookieFile is not null)
                try { File.Delete(cookieFile); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Cookie header value → temporary Netscape cookie file for <paramref name="url"/>'s host (readable by this user
    /// only; Secure when the URL is https, so a redirect to http doesn't carry them). Null when there are no cookies.
    /// </summary>
    internal static string? WriteCookieFile(string url, string? cookieHeader)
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
        if (!any) return null;

        var path = Path.Combine(Path.GetTempPath(), $"dm-cookies-{Guid.NewGuid():N}.txt");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var w = new StreamWriter(path, new UTF8Encoding(false), options)) w.Write(lines.ToString());
        return path;
    }
}
