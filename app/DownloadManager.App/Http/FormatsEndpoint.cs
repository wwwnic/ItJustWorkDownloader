using DownloadManager.App.Engine;

namespace DownloadManager.App.Http;

/// <summary>
/// List Formats: POST /api/formats { pageUrl?, mediaUrl?, kind?, referrer?, origin?, userAgent?, cookies? }
/// → 200 { title, formats: [{ id, label, approxSizeBytes }], sourceUrl, source: "page"|"media", reader: "app"|"yt-dlp",
/// durationSeconds, thumbnail } (the last two null when unknown).
/// A media URL is read by the App itself when it can (Quick Formats: plain files, HLS playlists), else by yt-dlp, with
/// the headers the player sent for it (hosting sites check them). The page URL is tried with yt-dlp only where it helps,
/// by the page site's <see cref="SiteVerdicts"/>: see <see cref="FormatLister"/>. Nothing works → 422
/// { error: "not_supported", message }. No URL at all → 400 { error: "bad_request", message }.
/// </summary>
public static class FormatsEndpoint
{
    /// <param name="Kind">The Detected Video's kind from the Extension ("mp4", "hls", "dash"...), or null.</param>
    public sealed record Request(string? PageUrl, string? MediaUrl,
        string? Referrer = null, string? Origin = null, string? UserAgent = null, string? Cookies = null, string? Kind = null);

    /// <param name="SourceUrl">The URL that yielded the Formats; send it to Create Download.</param>
    /// <param name="Source">"page" or "media": which request field SourceUrl came from.</param>
    /// <param name="Reader">"app" (Quick Formats: the App read the file or playlist itself) or "yt-dlp".</param>
    /// <param name="DurationSeconds">The video's length, when known.</param>
    /// <param name="Thumbnail">A picture of the video (http(s) address), when known.</param>
    public sealed record Response(string Title, IReadOnlyList<Format> Formats, string SourceUrl, string Source, string Reader = "yt-dlp",
        double? DurationSeconds = null, string? Thumbnail = null)
    {
        public static Response Of(FormatList list, string sourceUrl, string source, string reader) =>
            new(list.Title, list.Formats, sourceUrl, source, reader, list.DurationSeconds, list.Thumbnail);
    }

    public static void MapFormatsEndpoint(this IEndpointRouteBuilder app) =>
        app.MapPost("/api/formats", async (Request? body, FormatLister lister, CancellationToken ct) =>
        {
            var page = Clean(body?.PageUrl);
            var media = Clean(body?.MediaUrl);
            if (page is null && media is null)
                return Results.BadRequest(new { error = "bad_request", message = "pageUrl or mediaUrl is required" });
            if (page == media) media = null; // the tab's own address is the video
            var headers = RequestHeaders.From(body!.Referrer, body.Origin, body.UserAgent, body.Cookies);
            // One deadline for the whole answer, waits for a free yt-dlp included, under the Extension's 190 s.
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(FormatLister.Deadline);
            FormatLister.Outcome outcome;
            try { outcome = await lister.ListAsync(page, media, body.Kind, headers, deadline.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                outcome = new(null, $"finding the Formats took longer than {(int)FormatLister.Deadline.TotalSeconds} s");
            }
            return outcome.Response is { } r
                ? Results.Ok(r)
                : Results.UnprocessableEntity(new { error = "not_supported", message = $"Video not supported: {outcome.Error}" });
        });

    static string? Clean(string? url) => string.IsNullOrWhiteSpace(url) ? null : url.Trim();
}

/// <summary>
/// Decides which URL gives a Detected Video's Formats, and how:
/// <list type="bullet">
/// <item>Page URL only: yt-dlp with every extractor (generic included), or Quick Formats when the address itself is a
/// video file or playlist.</item>
/// <item>Media URL only: Quick Formats, else yt-dlp.</item>
/// <item>Both, page site known as <see cref="SiteVerdict.Media"/>: the media URL only (page with generic as a last try).</item>
/// <item>Both, <see cref="SiteVerdict.Page"/>: the page first, then the media URL (as before).</item>
/// <item>Both, site unknown: yt-dlp on the page with real extractors only (fails at once, without fetching the page,
/// where none matches) while Quick Formats reads the media URL. The page's answer wins when a real extractor gave one;
/// else the media URL's (yt-dlp if not quick), then the page with generic as a last try. Verdict: page when a real extractor
/// answered, media only when none matches the site (another failure, such as a private video, records nothing).</item>
/// </list>
/// </summary>
public sealed class FormatLister(IEngine engine, QuickFormats quick, SiteVerdicts verdicts)
{
    public sealed record Outcome(FormatsEndpoint.Response? Response, string? Error);

    /// <summary>The longest one List Formats answer may take (the Extension gives up after 190 s).</summary>
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(175);

    public async Task<Outcome> ListAsync(string? page, string? media, string? kind, RequestHeaders? headers, CancellationToken ct)
    {
        if (media is null) return await PageOnlyAsync(page!, ct);
        if (page is null) return await MediaAsync(media, kind, headers, ct);

        var host = SiteVerdicts.HostOf(page);
        switch (verdicts.Get(host))
        {
            case SiteVerdict.Media:
            {
                var m = await MediaAsync(media, kind, headers, ct);
                return m.Response is not null ? m : Prefer(await PageAsync(page, false, ct), m);
            }
            case SiteVerdict.Page:
            {
                var p = await PageAsync(page, false, ct);
                return p.Response is not null ? p : await MediaAsync(media, kind, headers, ct); // the media URL's error is the useful one
            }
        }

        using var both = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var quickTask = quick.ListAsync(media, kind, headers, both.Token);
        var first = await PageAsync(page, true, ct);
        if (first.Response is not null)
        {
            verdicts.Set(host, SiteVerdict.Page);
            both.Cancel();
            try { await quickTask; }
            catch (OperationCanceledException) { } // cancelled just above: its answer isn't needed
            return first;
        }
        // Only "no extractor for this site" says the media URL is the way; a real extractor failing (private video,
        // rate limit, timeout) says nothing about the site's other pages.
        if (NoExtractor(first.Error)) verdicts.Set(host, SiteVerdict.Media);
        if (await quickTask is { } fast) return new(Media(fast, media, "app"), null);
        var viaYtDlp = await YtDlpAsync(media, headers, ct);
        return viaYtDlp.Response is not null ? viaYtDlp : Prefer(await PageAsync(page, false, ct), viaYtDlp);
    }

    internal static bool NoExtractor(string? error) =>
        error is not null && (error.Contains("No suitable extractor", StringComparison.OrdinalIgnoreCase)
                              || error.Contains("Unsupported URL", StringComparison.OrdinalIgnoreCase));

    /// <summary>The first outcome when it worked, else the second (whose error message is the one to show).</summary>
    static Outcome Prefer(Outcome a, Outcome b) => a.Response is not null ? a : b;

    async Task<Outcome> PageOnlyAsync(string page, CancellationToken ct)
    {
        if (QuickFormats.ShapeOf(page, null) is not null && await quick.ListAsync(page, null, null, ct) is { } fast)
            return new(FormatsEndpoint.Response.Of(fast, page, "page", "app"), null);
        return await PageAsync(page, false, ct);
    }

    async Task<Outcome> MediaAsync(string media, string? kind, RequestHeaders? headers, CancellationToken ct) =>
        await quick.ListAsync(media, kind, headers, ct) is { } fast ? new(Media(fast, media, "app"), null) : await YtDlpAsync(media, headers, ct);

    static FormatsEndpoint.Response Media(FormatList list, string url, string reader) => FormatsEndpoint.Response.Of(list, url, "media", reader);

    async Task<Outcome> YtDlpAsync(string media, RequestHeaders? headers, CancellationToken ct)
    {
        try { return new(Media(await engine.ListFormatsAsync(media, headers, ct), media, "yt-dlp"), null); }
        catch (EngineException e) { return new(null, e.Message); }
    }

    /// <summary>yt-dlp on the page URL, as the browser shows it (no player headers).</summary>
    async Task<Outcome> PageAsync(string page, bool realExtractorsOnly, CancellationToken ct)
    {
        try
        {
            var list = await engine.ListFormatsAsync(page, null, ct, realExtractorsOnly);
            return new(FormatsEndpoint.Response.Of(list, page, "page", "yt-dlp"), null);
        }
        catch (EngineException e) { return new(null, e.Message); }
    }
}

/// <summary>What the App learnt about a site's pages: yt-dlp has a real extractor for them (page) or not (media).</summary>
public enum SiteVerdict { Unknown, Page, Media }

/// <summary>
/// Site Verdicts, per page host, in memory: at most <see cref="MaxHosts"/>, each kept <see cref="Lifetime"/> (a site that
/// failed once for another reason gets another chance).
/// </summary>
public sealed class SiteVerdicts(TimeProvider clock)
{
    public const int MaxHosts = 500;
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    readonly Dictionary<string, (SiteVerdict Verdict, DateTimeOffset At)> hosts = new(StringComparer.OrdinalIgnoreCase);
    readonly Lock gate = new();

    public static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Authority : url;

    public SiteVerdict Get(string host)
    {
        lock (gate)
        {
            if (!hosts.TryGetValue(host, out var v)) return SiteVerdict.Unknown;
            if (clock.GetUtcNow() - v.At < Lifetime) return v.Verdict;
            hosts.Remove(host);
            return SiteVerdict.Unknown;
        }
    }

    public void Set(string host, SiteVerdict verdict)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            if (!hosts.ContainsKey(host) && hosts.Count >= MaxHosts)
            {
                foreach (var old in hosts.Where(h => now - h.Value.At >= Lifetime).Select(h => h.Key).ToList()) hosts.Remove(old);
                if (hosts.Count >= MaxHosts) hosts.Remove(hosts.MinBy(h => h.Value.At).Key);
            }
            hosts[host] = (verdict, now);
        }
    }
}
