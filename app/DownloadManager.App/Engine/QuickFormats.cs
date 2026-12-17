using System.Globalization;
using System.Text;

namespace DownloadManager.App.Engine;

/// <summary>
/// Quick Formats: the Formats of a media URL listed by the App itself, without starting yt-dlp, when it is a plain
/// video file or an HLS playlist. Fetched through the File Engine with the player's headers. Ids are yt-dlp format
/// selectors, so Create Download (yt-dlp resolving the chosen Format, then the Stream Engine) works as for yt-dlp's own
/// list. Unsupported shapes return null for yt-dlp. Refusals and network failures propagate.
/// </summary>
public sealed class QuickFormats(FileEngine files)
{
    /// <summary>Timeout for the whole quick listing.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);

    const long MaxPlaylistBytes = 4L << 20;

    /// <summary>Selector for the one stream of a file or media playlist (yt-dlp's default choice).</summary>
    public const string SingleFormatId = "bv*+ba/b";

    /// <summary>Selector for a master playlist's best sound rendition.</summary>
    public const string BestAudioId = "ba";

    /// <summary>Selector for the best video of height <paramref name="h"/>, with the separate sound when there is one.</summary>
    public static string HeightId(int h) => $"bv*[height={h}]+ba/b[height={h}]";

    static readonly HashSet<string> FileKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp4", "webm", "mkv", "mov", "avi", "flv", "wmv", "mpg", "3gp", "ogv", "m2ts", "video",
    };

    static readonly Dictionary<string, string> FileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mp4"] = "mp4", ["webm"] = "webm", ["mkv"] = "mkv", ["mov"] = "mov", ["avi"] = "avi", ["flv"] = "flv", ["wmv"] = "wmv",
        ["mpg"] = "mpg", ["mpeg"] = "mpg", ["3gp"] = "3gp", ["ogv"] = "ogv", ["m2ts"] = "m2ts", ["m4v"] = "mp4",
    };

    static readonly Dictionary<string, string> VideoTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["video/mp4"] = "mp4", ["video/webm"] = "webm", ["video/x-matroska"] = "mkv", ["video/quicktime"] = "mov",
        ["video/x-msvideo"] = "avi", ["video/x-flv"] = "flv", ["video/mpeg"] = "mpg", ["video/3gpp"] = "3gp", ["video/ogg"] = "ogv",
    };

    /// <summary>What a media URL is, from the Extension's kind or else its extension: "hls", "file" or null (not quick).</summary>
    internal static string? ShapeOf(string url, string? kind)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return null;
        if (!string.IsNullOrWhiteSpace(kind))
        {
            var k = kind.Trim();
            if (k.Equals("hls", StringComparison.OrdinalIgnoreCase)) return "hls";
            return FileKinds.Contains(k) ? "file" : null; // dash, page, anything new: yt-dlp
        }
        var ext = Path.GetExtension(u.AbsolutePath).TrimStart('.');
        if (ext.Equals("m3u8", StringComparison.OrdinalIgnoreCase)) return "hls";
        return FileExtensions.ContainsKey(ext) ? "file" : null;
    }

    /// <summary>Title + Formats of <paramref name="url"/>, or null when not quick.</summary>
    /// <param name="kind">The Detected Video's kind (Extension), or null to go by the URL.</param>
    public async Task<FormatList?> ListAsync(string url, string? kind, RequestHeaders? headers, CancellationToken ct)
    {
        var shape = ShapeOf(url, kind);
        if (shape is null) return null;
        var request = new FileRequest(url, headers?.Referrer, headers?.Cookies, headers?.UserAgent,
            headers?.Origin is { } origin ? [KeyValuePair.Create("Origin", origin)] : null);
        try
        {
            var formats = shape == "hls" ? await HlsAsync(request, ct) : await FileAsync(request, kind, ct);
            return formats is null ? null : new FormatList(TitleOf(url), formats);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new EngineException("The server did not answer in time", transient: true);
        }
        catch (Exception e) when (e is StreamUnsupportedException or FormatException or OverflowException)
        {
            return null;
        }
    }

    async Task<IReadOnlyList<Format>?> FileAsync(FileRequest request, string? kind, CancellationToken ct)
    {
        var probe = await files.ProbeAsync(request, ct, Timeout);
        var type = probe.ContentType ?? "";
        if (type.StartsWith("text/", StringComparison.Ordinal) || type.Contains("json") || type.Contains("xml")
            || type.Contains("mpegurl")) return null; // an error page or a playlist in disguise: yt-dlp
        if (probe.Size is 0) return null;
        var ext = ExtensionOf(kind, request.Url, probe);
        return
        [
            new Format(SingleFormatId, ext is null ? "Original" : $"Original ({ext})", probe.Size, SizeIsExact: probe.Size > 0),
            new Format(YtDlpEngine.ExtractedAudioFormatId, "Audio only", null),
        ];
    }

    static string? ExtensionOf(string? kind, string url, FileProbe probe)
    {
        if (kind is not null && !kind.Equals("video", StringComparison.OrdinalIgnoreCase) && FileKinds.Contains(kind)) return kind.ToLowerInvariant();
        foreach (var name in new[] { new Uri(url).AbsolutePath, probe.FileName })
            if (name is not null && FileExtensions.TryGetValue(Path.GetExtension(name).TrimStart('.'), out var e)) return e;
        return probe.ContentType is { } t && VideoTypes.TryGetValue(t, out var byType) ? byType : null;
    }

    async Task<IReadOnlyList<Format>?> HlsAsync(FileRequest request, CancellationToken ct)
    {
        using var budget = new FileEngine.NetworkBudget(ct, Timeout);
        var (bytes, landed) = await files.GetWithUrlAsync(request, null, MaxPlaylistBytes, null, ct, budget);
        var text = Encoding.UTF8.GetString(bytes);
        var master = HlsMaster.Parse(text, landed);
        if (master is null)
        {
            var playlist = HlsPlaylist.Parse(text, landed); // live, or a key the App doesn't read: throws → yt-dlp
            var seconds = Duration(playlist);
            return [new Format(SingleFormatId, "Original (mp4)", null, DurationSeconds: seconds),
                new Format(YtDlpEngine.ExtractedAudioFormatId, "Audio only", null, DurationSeconds: seconds)];
        }

        // The best variant's playlist: is it a finished video (live → yt-dlp), and how long (sizes)?
        var best = master.Variants.MaxBy(v => (v.Height, v.Bandwidth))!;
        // The player's cookies are for the master playlist's host only (as StreamEngine.RequestFor sends them).
        var cookies = SameHost(request.Url, best.Url) ? request.Cookies : null;
        var (mediaBytes, mediaUrl) = await files.GetWithUrlAsync(request with { Url = best.Url, Cookies = cookies }, null, MaxPlaylistBytes, null, ct, budget);
        var media = HlsPlaylist.Parse(Encoding.UTF8.GetString(mediaBytes), mediaUrl);
        var duration = Duration(media);

        var formats = master.Variants
            .GroupBy(v => v.Height)
            .Select(g => g.MaxBy(v => v.Bandwidth)!)
            .OrderByDescending(v => v.Height)
            .Select(v => new Format(HeightId(v.Height), $"{v.Height}p (mp4)",
                duration > 0 && v.Bandwidth > 0 ? (long)(v.Bandwidth * duration.Value / 8) : null, DurationSeconds: duration))
            .ToList();
        if (master.HasAudioRendition) formats.Add(new Format(BestAudioId, "Audio only", null, DurationSeconds: duration));
        else if (!master.Silent) formats.Add(new Format(YtDlpEngine.ExtractedAudioFormatId, "Audio only", null, DurationSeconds: duration));
        return formats;
    }

    static double? Duration(HlsMedia playlist)
    {
        var seconds = playlist.Pieces.Sum(p => p.Duration);
        return seconds > 0 && double.IsFinite(seconds) ? seconds : null;
    }

    static bool SameHost(string a, string b) =>
        Uri.TryCreate(a, UriKind.Absolute, out var x) && Uri.TryCreate(b, UriKind.Absolute, out var y)
        && string.Equals(x.Host, y.Host, StringComparison.OrdinalIgnoreCase);

    /// <summary>The URL's file name without extension, as yt-dlp titles a media URL ("master", "video").</summary>
    internal static string TitleOf(string url)
    {
        var u = new Uri(url);
        var last = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        if (last is null) return u.Host;
        var name = Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(last));
        return string.IsNullOrWhiteSpace(name) ? u.Host : name;
    }
}

/// <summary>One quality of an HLS master playlist.</summary>
/// <param name="Bandwidth">AVERAGE-BANDWIDTH when given, else BANDWIDTH (bits per second).</param>
sealed record HlsVariant(string Url, int Height, long Bandwidth);

/// <summary>What Quick Formats needs from an HLS master playlist.</summary>
/// <param name="HasAudioRendition">Sound comes as its own playlist (EXT-X-MEDIA TYPE=AUDIO with a URI).</param>
/// <param name="Silent">The variants name their codecs and none of them is a sound codec.</param>
sealed record HlsMaster(IReadOnlyList<HlsVariant> Variants, bool HasAudioRendition, bool Silent)
{
    static readonly string[] VideoCodecs = ["avc1", "avc3", "hvc1", "hev1", "vp09", "vp9", "vp8", "av01", "dvh1", "dvhe", "mp4v"];

    /// <summary>Null when <paramref name="text"/> isn't a master playlist (a media playlist).</summary>
    /// <exception cref="StreamUnsupportedException">Not an HLS playlist, a variant without RESOLUTION, no variant.</exception>
    public static HlsMaster? Parse(string text, Uri baseUrl)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0 || lines[0] != "#EXTM3U") throw new StreamUnsupportedException("not an HLS playlist");
        if (!lines.Any(l => l.StartsWith("#EXT-X-STREAM-INF:", StringComparison.Ordinal))) return null;

        var variants = new List<HlsVariant>();
        var audio = false;
        var codecsNamed = true;
        var anySound = false;
        Dictionary<string, string>? pending = null;
        foreach (var line in lines)
        {
            if (line.StartsWith("#EXT-X-MEDIA:", StringComparison.Ordinal))
            {
                var a = HlsPlaylist.Attributes(line[13..]);
                if (a.GetValueOrDefault("TYPE") == "AUDIO" && a.ContainsKey("URI")) audio = true;
            }
            else if (line.StartsWith("#EXT-X-STREAM-INF:", StringComparison.Ordinal))
                pending = HlsPlaylist.Attributes(line[18..]);
            else if (!line.StartsWith('#') && pending is { } a)
            {
                pending = null;
                if (!a.TryGetValue("RESOLUTION", out var res) || res.Split('x') is not [_, var hs]
                    || !int.TryParse(hs, NumberStyles.Integer, CultureInfo.InvariantCulture, out var height) || height <= 0)
                    throw new StreamUnsupportedException("a quality without a resolution");
                var bw = long.TryParse(a.GetValueOrDefault("AVERAGE-BANDWIDTH"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var avg) ? avg
                    : long.TryParse(a.GetValueOrDefault("BANDWIDTH"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var peak) ? peak : 0;
                if (a.TryGetValue("CODECS", out var codecs))
                    anySound |= codecs.Split(',').Select(c => c.Trim()).Any(c => c.Length > 0 && !VideoCodecs.Any(v => c.StartsWith(v, StringComparison.OrdinalIgnoreCase)));
                else codecsNamed = false;
                variants.Add(new HlsVariant(HlsPlaylist.WebUrl(baseUrl, line), height, bw));
            }
        }
        if (variants.Count == 0) throw new StreamUnsupportedException("a master playlist without qualities");
        return new HlsMaster(variants, audio, Silent: codecsNamed && !anySound && !audio);
    }
}
