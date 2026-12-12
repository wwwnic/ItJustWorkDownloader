using DownloadManager.App.Engine;

namespace DownloadManager.App.Http;

/// <summary>
/// List Formats: POST /api/formats { pageUrl?, mediaUrl?, referrer?, origin?, userAgent?, cookies? }
/// → 200 { title, formats: [{ id, label, approxSizeBytes }], sourceUrl, source: "page"|"media" }.
/// Tries the page URL as is, then the media URL with the headers the player sent for it (hosting sites check them):
/// first through Quick Formats (plain files and HLS playlists, no yt-dlp), else yt-dlp. Neither works → 422 { error: "not_supported", message }.
/// No URL at all → 400 { error: "bad_request", message }.
/// </summary>
public static class FormatsEndpoint
{
    /// <param name="Kind">The Detected Video's kind from the Extension ("mp4", "hls", "dash"...), or null.</param>
    public sealed record Request(string? PageUrl, string? MediaUrl,
        string? Referrer = null, string? Origin = null, string? UserAgent = null, string? Cookies = null, string? Kind = null);

    /// <param name="SourceUrl">The URL that yielded the Formats; send it to Create Download.</param>
    /// <param name="Source">"page" or "media": which request field SourceUrl came from.</param>
    /// <param name="Reader">"app" (Quick Formats: the App read the file or playlist itself) or "yt-dlp".</param>
    public sealed record Response(string Title, IReadOnlyList<Format> Formats, string SourceUrl, string Source, string Reader = "yt-dlp");

    public static void MapFormatsEndpoint(this IEndpointRouteBuilder app) =>
        app.MapPost("/api/formats", async (Request? body, IEngine engine, QuickFormats quick, CancellationToken ct) =>
        {
            var candidates = new[] { (Url: body?.PageUrl, Source: "page"), (Url: body?.MediaUrl, Source: "media") }
                .Where(c => !string.IsNullOrWhiteSpace(c.Url)).Select(c => (Url: c.Url!.Trim(), c.Source))
                .DistinctBy(c => c.Url).ToList();
            if (candidates.Count == 0)
                return Results.BadRequest(new { error = "bad_request", message = "pageUrl or mediaUrl is required" });

            var mediaHeaders = RequestHeaders.From(body!.Referrer, body.Origin, body.UserAgent, body.Cookies);
            string? lastError = null;
            foreach (var (url, source) in candidates)
            {
                if (source == "media" && await quick.ListAsync(url, body.Kind, mediaHeaders, ct) is { } fast)
                    return Results.Ok(new Response(fast.Title, fast.Formats, url, source, "app"));
                try
                {
                    var list = await engine.ListFormatsAsync(url, source == "media" ? mediaHeaders : null, ct);
                    return Results.Ok(new Response(list.Title, list.Formats, url, source));
                }
                catch (EngineException e)
                {
                    lastError = e.Message;
                }
            }
            return Results.UnprocessableEntity(new { error = "not_supported", message = $"Video not supported: {lastError}" });
        });
}
