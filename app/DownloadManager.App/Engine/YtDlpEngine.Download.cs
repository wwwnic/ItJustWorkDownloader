namespace DownloadManager.App.Engine;

public sealed partial class YtDlpEngine
{
    /// <summary>Prefix of machine-readable progress lines on stdout.</summary>
    internal const string ProgressPrefix = "DMPROG|";

    /// <summary>Prefix of the final-file line printed after the move (stdout).</summary>
    internal const string FilePrefix = "DMFILE|";

    /// <summary>
    /// Progress line: DMPROG|status|downloaded_bytes|total_bytes|total_bytes_estimate|speed
    /// Unknown values are "NA". Speed is bytes/second (float).
    /// </summary>
    internal const string ProgressTemplate =
        "download:" + ProgressPrefix +
        "%(progress.status)s|%(progress.downloaded_bytes)s|%(progress.total_bytes)s|" +
        "%(progress.total_bytes_estimate)s|%(progress.speed)s";

    /// <summary>Args for one Download into OutputPathWithoutExtension + ".<ext>".</summary>
    internal IReadOnlyList<string> DownloadArgs(DownloadRequest r) =>
    [
        "--newline", "--no-playlist", "--no-warnings", "--continue",
        "--progress", "--progress-template", ProgressTemplate,
        "--print", "after_move:" + FilePrefix + "%(filepath)s",
        "--ffmpeg-location", Ffmpeg,
        "-f", r.FormatId,
        "-o", r.OutputPathWithoutExtension.Replace("%", "%%") + ".%(ext)s",
        "--", r.Url,
    ];

    // Ticket 02: run DownloadArgs, parse DMPROG| lines into DownloadProgress, DMFILE| line into the outcome,
    // non-zero exit → EngineException(stderr tail).
    public Task<DownloadOutcome> DownloadAsync(DownloadRequest request, IProgress<DownloadProgress> progress, CancellationToken ct = default) =>
        throw new NotImplementedException("Download: ticket 02");
}
