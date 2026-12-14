using System.Text.Json;

namespace DownloadManager.App.Engine;

public sealed partial class YtDlpEngine
{
    /// <summary>
    /// Args for listing Formats: one JSON object (yt-dlp info dict) on stdout. <paramref name="realExtractorsOnly"/>
    /// leaves out the generic extractor (which downloads and scans any web page): with no real extractor for the URL,
    /// yt-dlp fails at once, without a request.
    /// </summary>
    internal static IReadOnlyList<string> FormatsArgs(string url, IReadOnlyList<string>? headerArgs = null, bool realExtractorsOnly = false) =>
        ["-J", "--no-playlist", "--no-warnings", .. realExtractorsOnly ? (string[])["--use-extractors", "default,-generic"] : [],
            .. headerArgs ?? [], "--", url];

    static readonly TimeSpan FormatsTimeout = TimeSpan.FromSeconds(90);

    /// <summary>yt-dlp Format listings that may run at once (the Extension prepares Formats in the background).</summary>
    public const int MaxListingsAtOnce = 3;

    readonly SemaphoreSlim listings = new(MaxListingsAtOnce);

    public async Task<FormatList> ListFormatsAsync(string url, RequestHeaders? headers = null, CancellationToken ct = default,
        bool realExtractorsOnly = false)
    {
        await listings.WaitAsync(ct);
        ProcessResult r;
        try
        {
            r = await WithHeaderArgsAsync(url, headers, headerArgs =>
                RunYtDlpAsync(FormatsArgs(url, headerArgs, realExtractorsOnly), FormatsTimeout, "yt-dlp timed out while listing Formats", ct));
        }
        finally { listings.Release(); }
        // stderr may carry noise even on success (e.g. Python deprecation notices): judge by exit code + JSON.
        if (r.ExitCode != 0) throw new EngineException(ErrorMessage(r));
        return FormatParser.Parse(r.StdOut);
    }
}

/// <summary>
/// yt-dlp info dict → title + Formats (+ length and picture when yt-dlp gives them). One entry per video height (best first), then one audio-only entry
/// (an audio stream, or audio extracted from a file with sound when there is no separate audio stream).
/// Ids are <c>-f</c> selectors (video-only Formats get the best audio merged in, "v+a"), except
/// <see cref="YtDlpEngine.ExtractedAudioFormatId"/>.
/// </summary>
static class FormatParser
{
    public static FormatList Parse(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException e) { throw new EngineException("yt-dlp returned unreadable Formats", e); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new EngineException("yt-dlp returned unreadable Formats");
            var title = Str(root, "title") ?? "Untitled";

            var offered = root.TryGetProperty("formats", out var fs) && fs.ValueKind == JsonValueKind.Array
                ? fs.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.Object).Select(YtDlpFormat.From).Where(f => f.Id is not null).ToList()
                : [];
            // A single-format info dict (no formats[]) describes itself.
            if (offered.Count == 0 && Str(root, "format_id") is not null) offered.Add(YtDlpFormat.From(root));

            // yt-dlp lists formats worst → best, so "last of a kind" = yt-dlp's preferred one.
            var audio = offered.LastOrDefault(f => f.Kind == Kind.Audio);
            var videos = offered.Where(f => f.Kind is Kind.Video or Kind.Combined)
                .Select((f, i) => (f, i))
                .GroupBy(x => x.f.Height)
                .Select(g => g.Last())
                .OrderByDescending(x => x.f.Height ?? -1).ThenByDescending(x => x.i)
                .Select(x => x.f);

            var formats = new List<Format>();
            foreach (var v in videos)
            {
                var merge = v.Kind == Kind.Video && audio is not null;
                var id = merge ? $"{v.Id}+{audio!.Id}" : v.Id!;
                var size = merge ? Sum(v.Size, audio!.Size) : v.Size;
                var name = v.Height is { } h ? $"{h}p" : v.Note ?? "Original";
                formats.Add(new Format(id, Label(name, v.Ext), size));
            }
            if (audio is not null)
                formats.Add(new Format(audio.Id!, Label("Audio only", audio.Ext), audio.Size));
            else if (formats.Count > 0 && offered.Any(f => f.Kind == Kind.Combined))
                // No separate audio stream: download a file with sound and keep only the audio (ffmpeg).
                formats.Add(new Format(YtDlpEngine.ExtractedAudioFormatId, "Audio only", null));

            if (formats.Count == 0) throw new EngineException("no downloadable Formats found");
            var duration = Num(root, "duration") is { } d && d > 0 && double.IsFinite(d) ? d : (double?)null;
            return new FormatList(title, formats, duration, WebAddress(Str(root, "thumbnail")));
        }
    }

    /// <summary>An http(s) address of reasonable length, else null (the popup shows it as a picture).</summary>
    internal static string? WebAddress(string? url) =>
        url is { Length: <= 2048 } && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? url : null;

    static string Label(string name, string? ext) => ext is null ? name : $"{name} ({ext})";

    static long? Sum(long? a, long? b) => a is { } x && b is { } y ? x + y : null;

    enum Kind { Combined, Video, Audio, None }

    /// <summary>One entry of yt-dlp's formats[] (one stream or file), before it becomes a Format.</summary>
    sealed record YtDlpFormat(string? Id, string? Ext, Kind Kind, int? Height, long? Size, string? Note)
    {
        public static YtDlpFormat From(JsonElement f)
        {
            var v = Str(f, "vcodec");
            var a = Str(f, "acodec");
            // Missing/null codec = unknown (e.g. direct files): assume it carries that stream.
            var kind = (v == "none", a == "none") switch
            {
                (true, true) => Kind.None,   // storyboards etc.
                (true, false) => Kind.Audio,
                (false, true) => Kind.Video,
                _ => Kind.Combined,
            };
            if (Str(f, "ext") == "mhtml") kind = Kind.None;
            var height = Num(f, "height") is { } h && h > 0 ? (int)h : (int?)null;
            var size = Num(f, "filesize") ?? Num(f, "filesize_approx");
            return new YtDlpFormat(Str(f, "format_id"), Str(f, "ext"), kind, height, size is { } s && s > 0 ? (long)s : null, Str(f, "format_note"));
        }
    }

    static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String && p.GetString() is { Length: > 0 } s ? s : null;

    static double? Num(JsonElement o, string name) =>
        o.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : null;
}
