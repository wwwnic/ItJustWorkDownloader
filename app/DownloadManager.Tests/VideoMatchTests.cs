using DownloadManager.App.Downloads;

namespace DownloadManager.Tests;

public class VideoMatchTests
{
    static Download Clip(string title = "Mountain walk", double? seconds = 600, long? bytes = null,
        bool exact = false, string? page = null, string label = "Original") => new()
    {
        Title = title, DurationSeconds = seconds, SourceSizeBytes = bytes,
        SizeIsExact = exact, WatchPageUrl = page, FormatLabel = label,
    };

    [Fact]
    public void Different_sites_can_match_by_measured_bytes_and_duration()
    {
        var first = Clip("First title", 600, 123456, true);
        Assert.Equal(70, VideoMatch.Score(first, Clip("Another title", 602, 123456, true)));
        Assert.Equal(45, VideoMatch.Score(first, Clip("Another title", 602, 123456)));
        Assert.Equal(30, VideoMatch.Score(first, Clip("Another title", 602, 123457, true)));
    }

    [Fact]
    public void Estimated_size_needs_a_title_and_duration_and_only_counts_once()
    {
        var first = Clip(bytes: 100000);
        Assert.Equal(70, VideoMatch.Score(first, Clip("MOUNTAIN.Wálk", bytes: 102000)));
        Assert.Equal(55, VideoMatch.Score(first, Clip(bytes: 102001)));
        Assert.Equal(45, VideoMatch.Score(Clip("index", bytes: 100000), Clip("index", bytes: 100000)));
    }

    [Fact]
    public void Catalog_and_resolution_alone_do_not_identify_an_episode()
    {
        const string page = "https://example.com/catalog";
        var first = Clip("Episode 12", page: page, label: "720p (mp4)");
        Assert.Equal(0, VideoMatch.Score(first, Clip("Episode 13", page: page)));
        Assert.Equal(0, VideoMatch.Score(Clip("S01E02", page: page), Clip("S02E02", page: page)));
        Assert.Equal(0, VideoMatch.Score(first, Clip("Episode 12", 603, page: page)));
        Assert.Equal(0, VideoMatch.Score(first, Clip("Episode 12", null, page: page, label: "720p (mp4)")));
        Assert.Equal(0, VideoMatch.Score(first, Clip("Episode 12", page: page, label: "Audio only")));
        Assert.Equal(75, VideoMatch.Score(first, Clip("A different title", page: page, label: "720p (webm)")));
    }
}
