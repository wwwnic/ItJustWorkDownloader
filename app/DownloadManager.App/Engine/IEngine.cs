namespace DownloadManager.App.Engine;

/// <summary>
/// The only module that knows yt-dlp exists. Callers never see command-line flags.
/// </summary>
public interface IEngine
{
    /// <summary>yt-dlp version string. Throws <see cref="EngineException"/> if yt-dlp can't run.</summary>
    Task<string> GetVersionAsync(CancellationToken ct = default);

    /// <summary>Title + Formats for a URL (ticket 03). Throws <see cref="EngineException"/> when none.</summary>
    Task<FormatList> ListFormatsAsync(string url, CancellationToken ct = default);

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
public sealed record DownloadRequest(string Url, string FormatId, string OutputPathWithoutExtension);

/// <param name="Connections">File Downloads: how many connections fetch it (Segments, or 1). Null for videos.</param>
public sealed record DownloadProgress(double? Percent, long DownloadedBytes, long? TotalBytes, double? SpeedBytesPerSecond,
    int? Connections = null);

/// <param name="FilePath">Final file on disk.</param>
public sealed record DownloadOutcome(string FilePath);

/// <summary>yt-dlp missing, failed or produced unusable output. Message is user-readable.</summary>
public sealed class EngineException(string message, Exception? inner = null) : Exception(message, inner);
