namespace DownloadManager.App.Engine;

/// <summary>
/// The only module that knows yt-dlp exists. Callers never see command-line flags.
/// </summary>
public interface IEngine
{
    /// <summary>yt-dlp version string. Throws <see cref="EngineException"/> if yt-dlp can't run.</summary>
    Task<string> GetVersionAsync(CancellationToken ct = default);

    /// <summary>
    /// Title + Formats for a URL (ticket 03), fetched with <paramref name="headers"/> when given. At most
    /// <see cref="YtDlpEngine.MaxListingsAtOnce"/> run at once; more wait. <paramref name="realExtractorsOnly"/>: only
    /// extractors made for a site, not the generic one that scans any page (fails at once on other sites).
    /// Throws <see cref="EngineException"/> when none.
    /// </summary>
    Task<FormatList> ListFormatsAsync(string url, RequestHeaders? headers = null, CancellationToken ct = default,
        bool realExtractorsOnly = false);

    /// <summary>
    /// Runs one Download (ticket 02). Reports progress; cancelling kills yt-dlp and keeps partial files
    /// (so a later run continues). Throws <see cref="EngineException"/> on failure.
    /// </summary>
    Task<DownloadOutcome> DownloadAsync(DownloadRequest request, IProgress<DownloadProgress> progress, TransferControl? control = null,
        CancellationToken ct = default);
}

public sealed record Format(string Id, string Label, long? ApproxSizeBytes);

/// <param name="DurationSeconds">The video's length when known (yt-dlp's duration, an HLS playlist's pieces), else null.</param>
/// <param name="Thumbnail">A picture of the video (http(s) address, from yt-dlp), else null.</param>
public sealed record FormatList(string Title, IReadOnlyList<Format> Formats, double? DurationSeconds = null, string? Thumbnail = null);

/// <param name="Url">Page or media URL handed to yt-dlp.</param>
/// <param name="FormatId">Format id from <see cref="IEngine.ListFormatsAsync"/>.</param>
/// <param name="OutputPathWithoutExtension">Target file path minus extension; yt-dlp picks the extension.</param>
/// <param name="Headers">Headers to fetch <paramref name="Url"/> with (a hosting site's player), or null.</param>
public sealed record DownloadRequest(string Url, string FormatId, string OutputPathWithoutExtension, RequestHeaders? Headers = null);

/// <summary>
/// Headers a player sent with a media request, so the App can fetch the stream the same way (servers of
/// hosting sites check them). Cookies: a Cookie header value for the media URL's site.
/// </summary>
public sealed record RequestHeaders(string? Referrer, string? Origin, string? UserAgent, string? Cookies)
{
    /// <summary>
    /// Trimmed copy, or null when every header is blank. A value holding a control character (CR/LF could add a
    /// header where yt-dlp hands the request to ffmpeg) is dropped, and so are a Referer that isn't an absolute
    /// http(s) URL and an Origin that isn't "scheme://host[:port]": Chrome never sends those.
    /// </summary>
    public static RequestHeaders? From(string? referrer, string? origin, string? userAgent, string? cookies)
    {
        static string? T(string? s) => string.IsNullOrWhiteSpace(s) || s.Trim().Any(char.IsControl) ? null : s.Trim();
        var h = new RequestHeaders(HttpUrl(T(referrer)), OriginOf(T(origin)), T(userAgent), T(cookies));
        return h is { Referrer: null, Origin: null, UserAgent: null, Cookies: null } ? null : h;
    }

    static string? HttpUrl(string? s) =>
        s is not null && Uri.TryCreate(s, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps)
            ? s : null;

    static string? OriginOf(string? s) =>
        HttpUrl(s) is { } url && new Uri(url).GetLeftPart(UriPartial.Authority) == url
            ? url : null;
}

/// <param name="Connections">How many connections fetch it right now, when the App fetches it itself. Null otherwise.</param>
public sealed record DownloadProgress(double? Percent, long DownloadedBytes, long? TotalBytes, double? SpeedBytesPerSecond,
    int? Connections = null);

/// <param name="FilePath">Final file on disk.</param>
public sealed record DownloadOutcome(string FilePath);

/// <summary>yt-dlp missing, failed or produced unusable output. Message is user-readable.</summary>
public sealed class EngineException(string message, Exception? inner = null) : Exception(message, inner);
