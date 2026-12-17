namespace DownloadManager.App.Engine;

/// <summary>
/// The only module that speaks HTTP to file servers (File Downloads). Callers see a request in, progress
/// and a final file out; partial and Segment progress files are its own business.
/// </summary>
public interface IFileEngine
{
    /// <summary>
    /// One GET asking for the first byte: does the server answer, does it accept ranges, how big is the
    /// file, what does it call it. Throws <see cref="EngineException"/> (user-readable) when it can't be fetched.
    /// </summary>
    Task<FileProbe> ProbeAsync(FileRequest request, CancellationToken ct = default);

    /// <summary>
    /// Fetches the file into <paramref name="targetPath"/> (written as "targetPath.part" until complete), with the
    /// connections <paramref name="control"/> asks for, in order from the Play Position; publishes the Track a player
    /// can read there. Cancelling keeps the partial file so a later run continues where it can. Throws
    /// <see cref="EngineException"/> on failure.
    /// </summary>
    Task<DownloadOutcome> DownloadAsync(FileRequest request, string targetPath, IProgress<DownloadProgress> progress,
        TransferControl? control = null, CancellationToken ct = default);
}

/// <param name="Url">The file's URL (final URL after redirects when known).</param>
/// <param name="Referrer">Page the download came from (Referer header), if any.</param>
/// <param name="Cookies">Cookie header value for <paramref name="Url"/>'s site, if any. Never sent to another host.</param>
/// <param name="UserAgent">Browser user agent to send, if any.</param>
/// <param name="Headers">More headers to send (a stream's own, e.g. Origin, Accept), or null.</param>
public sealed record FileRequest(string Url, string? Referrer, string? Cookies, string? UserAgent,
    IReadOnlyList<KeyValuePair<string, string>>? Headers = null);

/// <param name="AcceptsRanges">Server answered the byte-range request with 206 and a total size.</param>
/// <param name="Size">Total size in bytes, when known.</param>
/// <param name="FileName">Name from Content-Disposition, if the server gave one.</param>
/// <param name="ContentType">Media type the server gave (e.g. "video/mp4"), lower case, without parameters.</param>
public sealed record FileProbe(bool AcceptsRanges, long? Size, string? ETag, string? LastModified, string? FileName,
    string? ContentType = null)
{
    internal string? Resource { get; init; }
}
