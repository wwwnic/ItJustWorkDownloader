using System.Globalization;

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

    /// <summary>
    /// Format id of the audio-only Format offered when a source has no separate audio stream: the best
    /// file with sound is downloaded and ffmpeg keeps just its audio. Not a yt-dlp selector (":" never
    /// appears in yt-dlp format ids); <see cref="DownloadArgs"/> turns it into flags.
    /// </summary>
    internal const string ExtractedAudioFormatId = "dm:extract-audio";

    /// <summary>
    /// Pieces of an HLS / DASH stream fetched at the same time: servers often limit each connection's speed.
    /// Kept low so hosting sites don't refuse us. No effect on a video that is one plain file.
    /// </summary>
    internal const int ConcurrentFragments = 3;

    /// <summary>Args for one Download into OutputPathWithoutExtension + ".<ext>".</summary>
    internal IReadOnlyList<string> DownloadArgs(DownloadRequest r, IReadOnlyList<string>? headerArgs = null) =>
    [
        "--newline", "--no-playlist", "--no-warnings", "--continue",
        "--concurrent-fragments", ConcurrentFragments.ToString(CultureInfo.InvariantCulture),
        "--progress", "--progress-template", ProgressTemplate,
        "--print", "after_move:" + FilePrefix + "%(filepath)s",
        "--ffmpeg-location", Ffmpeg,
        .. r.FormatId == ExtractedAudioFormatId ? ["-f", "bestaudio/best", "-x"] : new[] { "-f", r.FormatId },
        "-o", r.OutputPathWithoutExtension.Replace("%", "%%") + ".%(ext)s",
        .. headerArgs ?? [],
        "--", r.Url,
    ];

    public async Task<DownloadOutcome> DownloadAsync(DownloadRequest request, IProgress<DownloadProgress> progress, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(request.OutputPathWithoutExtension))!);
        var parser = new ProgressParser();
        string? file = null;

        var r = await WithHeaderArgsAsync(request.Url, request.Headers, headerArgs => RunYtDlpAsync(DownloadArgs(request, headerArgs), line =>
        {
            if (line.StartsWith(FilePrefix, StringComparison.Ordinal))
                file = line[FilePrefix.Length..].Trim();
            else if (line.StartsWith(ProgressPrefix, StringComparison.Ordinal) && parser.Parse(line[ProgressPrefix.Length..]) is { } p)
                progress.Report(p);
        }, ct));

        if (r.ExitCode != 0) throw new EngineException(ErrorMessage(r));
        if (file is null) throw new EngineException("yt-dlp finished without reporting the downloaded file");
        if (!File.Exists(file)) throw new EngineException($"yt-dlp reported '{file}' but the file is missing");
        return new DownloadOutcome(await RemuxToPlayableAsync(file, ct));
    }

    /// <summary>
    /// DMPROG payload → DownloadProgress. Formats like "137+140" download one stream after another, each
    /// ending with "finished": bytes accumulate across streams (percent dips once at each stream switch).
    /// </summary>
    sealed class ProgressParser
    {
        long finishedBytes;
        long? lastTotal;

        public DownloadProgress? Parse(string payload)
        {
            var f = payload.Split('|');
            if (f.Length < 5) return null;
            var status = f[0];
            var downloaded = Long(f[1]);
            var total = Long(f[2]) ?? Long(f[3]);
            var speed = Double(f[4]);

            if (status == "finished")
            {
                finishedBytes += total ?? downloaded ?? 0;
                lastTotal = null;
                return new DownloadProgress(100, finishedBytes, finishedBytes, speed);
            }
            if (status != "downloading" || downloaded is null) return null;

            total ??= lastTotal;
            lastTotal = total;
            var allDownloaded = finishedBytes + downloaded.Value;
            long? allTotal = total is null ? null : finishedBytes + total.Value;
            double? percent = allTotal is > 0 ? Math.Clamp(100.0 * allDownloaded / allTotal.Value, 0, 100) : null;
            return new DownloadProgress(percent, allDownloaded, allTotal, speed);
        }

        static long? Long(string s) =>
            long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v
            : double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? (long)d : null;

        static double? Double(string s) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }
}
