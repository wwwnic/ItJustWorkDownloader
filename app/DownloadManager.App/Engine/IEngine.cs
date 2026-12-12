namespace DownloadManager.App.Engine;

/// <summary>
/// The only module that knows yt-dlp exists. Callers never see command-line flags.
/// </summary>
public interface IEngine
{
    /// <summary>yt-dlp version string. Throws <see cref="EngineException"/> if yt-dlp can't run.</summary>
    Task<string> GetVersionAsync(CancellationToken ct = default);

    /// <summary>
    /// Title + Formats for a URL (ticket 03), fetched with <paramref name="headers"/> when given.
    /// Throws <see cref="EngineException"/> when none.
    /// </summary>
    Task<FormatList> ListFormatsAsync(string url, RequestHeaders? headers = null, CancellationToken ct = default);

    /// <summary>
    /// Runs one Download (ticket 02). Reports progress; cancelling kills yt-dlp and keeps partial files
    /// (so a later run continues). Throws <see cref="EngineException"/> on failure.
    /// </summary>
    Task<DownloadOutcome> DownloadAsync(DownloadRequest request, IProgress<DownloadProgress> progress, CancellationToken ct = default);
}

public sealed record Format(string Id, string Label, long? ApproxSizeBytes);

public sealed record FormatList(string Title, IReadOnlyList<Format> Formats);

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
    /// <summary>Trimmed copy, or null when every header is blank.</summary>
    public static RequestHeaders? From(string? referrer, string? origin, string? userAgent, string? cookies)
    {
        static string? T(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        var h = new RequestHeaders(T(referrer), T(origin), T(userAgent), T(cookies));
        return h is { Referrer: null, Origin: null, UserAgent: null, Cookies: null } ? null : h;
    }
}

/// <param name="Connections">File Downloads: how many connections fetch it (Segments, or 1). Null for videos.</param>
public sealed record DownloadProgress(double? Percent, long DownloadedBytes, long? TotalBytes, double? SpeedBytesPerSecond,
    int? Connections = null);

/// <param name="FilePath">Final file on disk.</param>
public sealed record DownloadOutcome(string FilePath);

/// <summary>yt-dlp missing, failed or produced unusable output. Message is user-readable.</summary>
public sealed class EngineException(string message, Exception? inner = null) : Exception(message, inner);
