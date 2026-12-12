using System.Globalization;
using System.Text.Json;

namespace DownloadManager.App.Engine;

/// <summary>One stream of a video as yt-dlp resolved it (picture, sound, or both), for the App to fetch itself.</summary>
/// <param name="Protocol">"http" (one plain file), "hls" (media playlist at <paramref name="Url"/>) or "dash" (<paramref name="Pieces"/>).</param>
/// <param name="Headers">Headers the site wants (yt-dlp's http_headers), User-Agent and Referer included.</param>
/// <param name="ApproxSize">Size in bytes when yt-dlp knows or estimates it.</param>
public sealed record StreamTrack(string FormatId, string Protocol, string Url, string Ext, TrackContent Content,
    IReadOnlyDictionary<string, string> Headers, IReadOnlyList<StreamPiece>? Pieces = null, StreamPiece? Init = null,
    long? ApproxSize = null);

/// <summary>What the App fetches for one Download: one or two Tracks (picture + sound), joined at the end.</summary>
public sealed record StreamPlan(IReadOnlyList<StreamTrack> Tracks, double? Duration);

public sealed partial class YtDlpEngine
{
    static readonly TimeSpan ResolveTimeout = TimeSpan.FromSeconds(90);

    /// <summary>Args asking yt-dlp where the streams of one Format are (info dict of the chosen Format, no download).</summary>
    internal static IReadOnlyList<string> ResolveArgs(DownloadRequest r, IReadOnlyList<string>? headerArgs = null) =>
        ["-J", "--no-playlist", "--no-warnings", "-f", r.FormatId, .. headerArgs ?? [], "--", r.Url];

    /// <summary>
    /// The streams of <paramref name="request"/>'s Format when the App can fetch them itself (plain files, VOD HLS,
    /// DASH); null otherwise, or when yt-dlp can't say (the caller then lets yt-dlp download it).
    /// </summary>
    async Task<StreamPlan?> ResolveAsync(DownloadRequest request, CancellationToken ct)
    {
        if (request.FormatId == ExtractedAudioFormatId) return null;
        ProcessResult r;
        try
        {
            r = await WithHeaderArgsAsync(request.Url, request.Headers, headerArgs =>
                RunYtDlpAsync(ResolveArgs(request, headerArgs), ResolveTimeout, "yt-dlp timed out", ct));
        }
        catch (EngineException) { return null; }
        if (r.ExitCode != 0) return null;
        try { return StreamPlanParser.Parse(r.StdOut); }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or UriFormatException) { return null; }
    }
}

/// <summary>yt-dlp info dict of a chosen Format → <see cref="StreamPlan"/>, or null when any stream isn't one the App reads.</summary>
static class StreamPlanParser
{
    public static StreamPlan? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (root.TryGetProperty("is_live", out var live) && live.ValueKind == JsonValueKind.True) return null;
        if (Str(root, "_type") is { } type && type != "video") return null;

        var formats = root.TryGetProperty("requested_formats", out var rf) && rf.ValueKind == JsonValueKind.Array
            ? rf.EnumerateArray().ToList()
            : [root];
        if (formats.Count is 0 or > 2) return null;
        var tracks = new List<StreamTrack>();
        foreach (var f in formats)
        {
            if (Track(f) is not { } t) return null;
            tracks.Add(t);
        }
        return new StreamPlan(tracks, Num(root, "duration"));
    }

    static StreamTrack? Track(JsonElement f)
    {
        var protocol = Str(f, "protocol");
        var url = Str(f, "url");
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return null;
        if (f.TryGetProperty("has_drm", out var drm) && drm.ValueKind == JsonValueKind.True) return null;
        var v = Str(f, "vcodec");
        var a = Str(f, "acodec");
        var content = (v == "none", a == "none") switch
        {
            (true, false) => TrackContent.Audio,
            (false, true) => TrackContent.Video,
            (true, true) => (TrackContent?)null,
            _ => TrackContent.Both,
        };
        if (content is null) return null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (f.TryGetProperty("http_headers", out var hh) && hh.ValueKind == JsonValueKind.Object)
            foreach (var h in hh.EnumerateObject())
                if (h.Value.ValueKind == JsonValueKind.String && !h.Name.Equals("Cookie", StringComparison.OrdinalIgnoreCase))
                    headers[h.Name] = h.Value.GetString()!;
        var ext = "." + (Str(f, "ext") ?? "mp4");
        var size = Num(f, "filesize") ?? Num(f, "filesize_approx");
        long? approx = size is > 0 ? (long)size : null;
        var id = Str(f, "format_id") ?? "?";

        switch (protocol)
        {
            case "http" or "https":
                return new StreamTrack(id, "http", url, ext, content.Value, headers, ApproxSize: approx);
            case "m3u8_native":
                return new StreamTrack(id, "hls", url, ext, content.Value, headers, ApproxSize: approx);
            case "http_dash_segments":
                // fMP4 only: init + fragments join into one file and play over HLS (WebM DASH goes to yt-dlp).
                if (ext is not (".mp4" or ".m4a" or ".m4v")) return null;
                if (!f.TryGetProperty("fragments", out var frs) || frs.ValueKind != JsonValueKind.Array) return null;
                var baseUrl = Str(f, "fragment_base_url") ?? url;
                var list = frs.EnumerateArray().ToList();
                if (list.Count == 0) return null;
                var pieces = new List<StreamPiece>();
                foreach (var fr in list)
                {
                    string? target;
                    try { target = Str(fr, "url") ?? (Str(fr, "path") is { } path ? HlsPlaylist.WebUrl(new Uri(baseUrl), path) : null); }
                    catch (Exception e) when (e is StreamUnsupportedException or UriFormatException) { return null; }
                    if (target is null || !target.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return null;
                    (long, long)? range = Str(fr, "range") is { } rs && rs.Split('-') is [var x, var y]
                        && long.TryParse(x, NumberStyles.Integer, CultureInfo.InvariantCulture, out var from)
                        && long.TryParse(y, NumberStyles.Integer, CultureInfo.InvariantCulture, out var to) ? (from, to) : null;
                    if (range is { } rg && (rg.Item1 < 0 || rg.Item2 < rg.Item1)) return null;
                    pieces.Add(new StreamPiece(target, range, Num(fr, "duration") ?? -1));
                }
                // yt-dlp lists the initialization segment first, without a duration.
                StreamPiece? init = null;
                if (pieces.Count > 1 && pieces[0].Duration < 0 && pieces.Skip(1).All(p => p.Duration >= 0))
                {
                    init = pieces[0] with { Duration = 0 };
                    pieces.RemoveAt(0);
                }
                pieces = pieces.Select(p => p.Duration < 0 ? p with { Duration = 0 } : p).ToList();
                return new StreamTrack(id, "dash", url, ext, content.Value, headers, pieces, init, approx);
            default:
                return null; // rtmp, ffmpeg-only HLS, f4m, live DASH...: yt-dlp
        }
    }

    static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String && p.GetString() is { Length: > 0 } s ? s : null;

    static double? Num(JsonElement o, string name) =>
        o.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : null;
}
