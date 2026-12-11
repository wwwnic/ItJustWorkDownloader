using System.Text.Json;

namespace DownloadManager.App.Engine;

public sealed partial class YtDlpEngine
{
    /// <summary>Args for listing Formats: one JSON object (yt-dlp info dict) on stdout.</summary>
    internal static IReadOnlyList<string> FormatsArgs(string url) =>
        ["-J", "--no-playlist", "--no-warnings", "--", url];

    static readonly TimeSpan FormatsTimeout = TimeSpan.FromSeconds(90);

    public async Task<FormatList> ListFormatsAsync(string url, CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(FormatsTimeout);
        ProcessResult r;
        try
        {
            r = await RunYtDlpAsync(FormatsArgs(url), null, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new EngineException("yt-dlp timed out while listing Formats");
        }
        // stderr may carry noise even on success (e.g. Python deprecation notices): judge by exit code + JSON.
        if (r.ExitCode != 0)
            throw new EngineException(LastErrorLine(r.StdErr) ?? $"yt-dlp exited with code {r.ExitCode}");
        return FormatParser.Parse(r.StdOut);
    }

    static string? LastErrorLine(string stderr) =>
        stderr.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("ERROR:", StringComparison.Ordinal));
}

/// <summary>
/// yt-dlp info dict → title + Formats. One entry per video height (best first), then one audio-only entry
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

            var raw = root.TryGetProperty("formats", out var fs) && fs.ValueKind == JsonValueKind.Array
                ? fs.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.Object).Select(Raw.From).Where(f => f.Id is not null).ToList()
                : [];
            // A single-format info dict (no formats[]) describes itself.
            if (raw.Count == 0 && Str(root, "format_id") is not null) raw.Add(Raw.From(root));

            // yt-dlp lists formats worst → best, so "last of a kind" = yt-dlp's preferred one.
            var audio = raw.LastOrDefault(f => f.Kind == Kind.Audio);
            var videos = raw.Where(f => f.Kind is Kind.Video or Kind.Combined)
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
            else if (formats.Count > 0 && raw.Any(f => f.Kind == Kind.Combined))
                // No separate audio stream: download a file with sound and keep only the audio (ffmpeg).
                formats.Add(new Format(YtDlpEngine.ExtractedAudioFormatId, "Audio only", null));

            if (formats.Count == 0) throw new EngineException("no downloadable Formats found");
            return new FormatList(title, formats);
        }
    }

    static string Label(string name, string? ext) => ext is null ? name : $"{name} ({ext})";

    static long? Sum(long? a, long? b) => a is { } x && b is { } y ? x + y : null;

    enum Kind { Combined, Video, Audio, None }

    sealed record Raw(string? Id, string? Ext, Kind Kind, int? Height, long? Size, string? Note)
    {
        public static Raw From(JsonElement f)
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
            return new Raw(Str(f, "format_id"), Str(f, "ext"), kind, height, size is { } s && s > 0 ? (long)s : null, Str(f, "format_note"));
        }
    }

    static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String && p.GetString() is { Length: > 0 } s ? s : null;

    static double? Num(JsonElement o, string name) =>
        o.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : null;
}
