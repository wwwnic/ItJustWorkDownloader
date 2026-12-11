using DownloadManager.App.Engine;

namespace DownloadManager.App.Http;

/// <summary>
/// List Formats: POST /api/formats { pageUrl?, mediaUrl? } → 200 { title, formats: [{ id, label, approxSizeBytes }] }.
/// Tries the page URL, then the media URL. Neither works → 422 { error: "not_supported", message }.
/// No URL at all → 400 { error: "bad_request", message }.
/// </summary>
public static class FormatsEndpoint
{
    public sealed record Request(string? PageUrl, string? MediaUrl);

    public static void MapFormatsEndpoint(this IEndpointRouteBuilder app) =>
        app.MapPost("/api/formats", async (Request? body, IEngine engine, CancellationToken ct) =>
        {
            var urls = new[] { body?.PageUrl, body?.MediaUrl }
                .Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u!.Trim()).Distinct().ToList();
            if (urls.Count == 0)
                return Results.BadRequest(new { error = "bad_request", message = "pageUrl or mediaUrl is required" });

            string? lastError = null;
            foreach (var url in urls)
            {
                try
                {
                    var list = await engine.ListFormatsAsync(url, ct);
                    return Results.Ok(list);
                }
                catch (EngineException e)
                {
                    lastError = e.Message;
                }
            }
            return Results.UnprocessableEntity(new { error = "not_supported", message = $"Video not supported: {lastError}" });
        });
}
