namespace DownloadManager.App.Downloads;

/// <summary>Create Download input. Needs a page or media URL and a Format id. Force: ticket 08.</summary>
public sealed record CreateDownloadBody(
    string? PageUrl, string? MediaUrl, string? FormatId, string? FormatLabel, string? Title, bool Force = false);

/// <summary>Download Store + Scheduler wiring and the /api/downloads endpoints.</summary>
public static class DownloadEndpoints
{
    public static IServiceCollection AddDownloads(this IServiceCollection services)
    {
        services.AddSingleton<DownloadStore>();
        services.AddSingleton<DownloadScheduler>();
        services.AddHostedService(sp => sp.GetRequiredService<DownloadScheduler>());
        return services;
    }

    public static IEndpointRouteBuilder MapDownloadEndpoints(this IEndpointRouteBuilder app)
    {
        // List Downloads: the whole Download List, newest first.
        app.MapGet("/api/downloads", (DownloadScheduler scheduler) => Results.Ok(scheduler.List()));

        // Create Download → 201 + the new Download.
        app.MapPost("/api/downloads", (CreateDownloadBody body, DownloadScheduler scheduler) =>
        {
            // Same 400 shape as List Formats.
            if (string.IsNullOrWhiteSpace(body.PageUrl) && string.IsNullOrWhiteSpace(body.MediaUrl))
                return Results.BadRequest(new { error = "bad_request", message = "pageUrl or mediaUrl is required" });
            if (string.IsNullOrWhiteSpace(body.FormatId))
                return Results.BadRequest(new { error = "bad_request", message = "formatId is required" });

            var d = scheduler.Create(new NewDownload(body.PageUrl, body.MediaUrl, body.FormatId!.Trim(), body.FormatLabel, body.Title));
            return Results.Created($"/api/downloads/{d.Id}", d);
        });

        return app;
    }
}
