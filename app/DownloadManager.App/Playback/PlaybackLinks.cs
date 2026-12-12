using DownloadManager.App.Engine;

namespace DownloadManager.App.Playback;

/// <summary>
/// Playback Link paths. Every path starts <c>/play/{key}/{id}/</c>; the key (see
/// <see cref="Downloads.DownloadScheduler.PlayKey"/>) stands in for the token, which a player can't send.
/// </summary>
public static class PlaybackLinks
{
    /// <summary>Extensions a player can open (the Play button shows only for these, and for videos).</summary>
    static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mkv", ".webm", ".mov", ".avi", ".flv", ".wmv", ".mpg", ".mpeg", ".ts", ".m2ts", ".3gp", ".ogv",
        ".mp3", ".m4a", ".aac", ".ogg", ".opus", ".flac", ".wav",
    };

    public static bool IsMediaFile(string? path) =>
        path is not null && MediaExtensions.Contains(Path.GetExtension(path));

    static string Root(string key, long id) => $"/play/{key}/{id}";

    /// <summary>The finished file.</summary>
    public static string FilePath(string key, long id, string filePath) =>
        $"{Root(key, id)}/file/{Uri.EscapeDataString(Path.GetFileName(filePath))}";

    /// <summary>One plain-file Track read while it downloads (ranges wait for missing bytes).</summary>
    public static string TrackPath(string key, long id, int track, FileTrack t) =>
        $"{Root(key, id)}/t{track}{t.Extension}";

    /// <summary>The local HLS playlist of a stream (Fragment Tracks).</summary>
    public static string HlsPath(string key, long id) => $"{Root(key, id)}/index.m3u8";

    /// <summary>
    /// What the player opens while the Download runs: with one plain-file Track, the same link as the finished file
    /// (<paramref name="fileName"/>), so a copied link keeps working; with two plain Tracks, the picture one (the sound
    /// goes to VLC as an extra input); else the local HLS playlist.
    /// </summary>
    public static string LivePath(string key, long id, IReadOnlyList<PlaybackTrack> tracks, string fileName)
    {
        if (tracks is [FileTrack]) return FilePath(key, id, fileName);
        if (tracks.All(t => t is FileTrack))
        {
            var index = Math.Max(0, IndexOf(tracks, TrackContent.Video));
            return TrackPath(key, id, index, (FileTrack)tracks[index]);
        }
        return HlsPath(key, id);
    }

    /// <summary>The sound Track a player must open beside <see cref="LivePath"/> (two plain Tracks only), or null.</summary>
    public static string? SlavePath(string key, long id, IReadOnlyList<PlaybackTrack> tracks)
    {
        if (tracks.Count < 2 || !tracks.All(t => t is FileTrack)) return null;
        var audio = IndexOf(tracks, TrackContent.Audio);
        return audio < 0 ? null : TrackPath(key, id, audio, (FileTrack)tracks[audio]);
    }

    static int IndexOf(IReadOnlyList<PlaybackTrack> tracks, TrackContent content)
    {
        for (var i = 0; i < tracks.Count; i++)
            if (tracks[i].Content == content) return i;
        return -1;
    }
}
