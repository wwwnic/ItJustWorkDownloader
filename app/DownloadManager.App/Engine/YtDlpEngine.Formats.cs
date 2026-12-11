namespace DownloadManager.App.Engine;

public sealed partial class YtDlpEngine
{
    /// <summary>Args for listing Formats: one JSON object (yt-dlp info dict) on stdout.</summary>
    internal static IReadOnlyList<string> FormatsArgs(string url) =>
        ["-J", "--no-playlist", "--no-warnings", "--", url];

    // Ticket 03: run FormatsArgs, parse "title" + "formats"[] (format_id, ext, vcodec, acodec, height,
    // filesize / filesize_approx, format_note), best first + an audio-only entry.
    public Task<FormatList> ListFormatsAsync(string url, CancellationToken ct = default) =>
        throw new NotImplementedException("List Formats: ticket 03");
}
