using System.Text.RegularExpressions;

namespace DownloadManager.App.Downloads;

/// <summary>Best-effort reminder for different URLs. Exact URL checks run first.</summary>
internal static partial class VideoMatch
{
    internal const int Threshold = 70;
    internal const double Seconds = 2;
    internal const double Tolerance = 0.02;

    internal static int Score(Download video, Download other)
    {
        if (Audio(video) != Audio(other)) return 0;
        var duration = 0;
        if (video.DurationSeconds is double a && other.DurationSeconds is double b)
        {
            if (Math.Abs(a - b) > Seconds) return 0;
            duration = 30;
        }

        var size = 0;
        var completedBytes = other.State == DownloadState.Done ? other.TotalBytes : null;
        if (video.SourceSizeBytes is long x && (other.SourceSizeBytes ?? completedBytes) is long y)
        {
            if (video.SizeIsExact && (other.SizeIsExact || other.SourceSizeBytes is null))
            {
                if (x == y) size = 40;
            }
            else if (Math.Abs(x - y) <= x * Tolerance) size = 15;
        }
        // One catalog can give every episode the same page, title and resolution.
        if (duration + size == 0) return 0;

        var title = SearchText.Normalize(video.Title);
        var previous = SearchText.Normalize(other.Title);
        var episode = Episode().Match(title);
        if (episode.Success && Episode().Match(previous) is { Success: true } old &&
            (episode.Groups[2].Value != old.Groups[2].Value ||
             (episode.Groups[1].Success && old.Groups[1].Success && episode.Groups[1].Value != old.Groups[1].Value))) return 0;

        var score = duration + size;
        var page = video.WatchPageUrl ?? video.PageUrl;
        if (page != null && page == (other.WatchPageUrl ?? other.PageUrl)) score += 40;
        if (title == previous && title.Length >= 4 &&
            title is not ("untitled" or "video" or "master" or "index" or "stream" or "playlist" or "default" or "unknown"))
            score += 25;
        var height = Height().Match(video.FormatLabel);
        if (height.Success && height.Value == Height().Match(other.FormatLabel).Value) score += 5;
        return score;
    }

    static bool Audio(Download d) => d.FormatLabel.StartsWith("Audio only", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^\d+p\b")]
    private static partial Regex Height();

    [GeneratedRegex(@"\b(?:episode|ep|part|s0*(\d+)e) *0*(\d+)\b")]
    private static partial Regex Episode();
}
