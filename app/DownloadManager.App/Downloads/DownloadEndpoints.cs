namespace DownloadManager.App.Downloads;

/// <summary>Create Download input. Needs a page or media URL and a Format id. Force skips the duplicate check.</summary>
public sealed record CreateDownloadBody(
    string? PageUrl, string? MediaUrl, string? FormatId, string? FormatLabel, string? Title, bool Force = false);

/// <summary>Download Store + Scheduler wiring and the /api/downloads endpoints.</summary>
public static class DownloadEndpoints
{
    public static IServiceCollection AddDownloads(this IServiceCollection services)
    {
        services.AddSingleton<DownloadStore>();
        services.AddSingleton<DownloadScheduler>();
        services.AddSingleton<IFolderOpener, OsFolderOpener>();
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

            var created = scheduler.Create(new NewDownload(
                body.PageUrl, body.MediaUrl, body.FormatId!.Trim(), body.FormatLabel, body.Title, body.Force));
            return created.Duplicate is { } existing
                ? Results.Conflict(new
                {
                    error = "duplicate",
                    message = "This video is already in the Download List",
                    download = existing,
                })
                : Results.Created($"/api/downloads/{created.Download!.Id}", created.Download);
        });

        // Pause / Resume / Retry → 200 + the Download; unknown id → 404; state doesn't allow it → 409.
        app.MapPost("/api/downloads/{id:long}/pause", (long id, DownloadScheduler s) => Transition(id, s.PauseAsync));
        app.MapPost("/api/downloads/{id:long}/resume", (long id, DownloadScheduler s) => Transition(id, s.ResumeAsync));
        app.MapPost("/api/downloads/{id:long}/retry", (long id, DownloadScheduler s) => Transition(id, s.RetryAsync));

        // Delete → 200 {id, fileDeleted}; ?deleteFile=true also removes the file + partials. Unknown id → 404.
        app.MapDelete("/api/downloads/{id:long}", async (long id, bool? deleteFile, DownloadScheduler s) =>
            await s.DeleteAsync(id, deleteFile ?? false) is { } result ? Results.Ok(result) : NotFound(id));

        // Open folder → 204 (OS file manager shows the file). Unknown id → 404; no file yet → 409.
        app.MapPost("/api/downloads/{id:long}/open-folder", (long id, DownloadScheduler s, IFolderOpener opener) =>
        {
            if (s.Get(id) is not { } d) return NotFound(id);
            if (d.FilePath is null || !File.Exists(d.FilePath))
                return Results.Conflict(new { error = "no_file", message = "This Download has no file yet" });
            try
            {
                opener.ShowFile(d.FilePath);
            }
            catch (Exception e)
            {
                // No file manager to launch (e.g. xdg-open missing on a headless Linux): say so instead of a bare 500.
                return Results.Json(new
                {
                    error = "open_failed",
                    message = $"Could not open the folder: {e.Message}",
                }, statusCode: StatusCodes.Status500InternalServerError);
            }
            return Results.NoContent();
        });

        return app;
    }

    static IResult NotFound(long id) => Results.NotFound(new { error = "not_found", message = $"No Download {id}" });

    static async Task<IResult> Transition(long id, Func<long, Task<Download?>> action)
    {
        try
        {
            return await action(id) is { } d
                ? Results.Ok(d)
                : NotFound(id);
        }
        catch (InvalidTransitionException e)
        {
            return Results.Conflict(new { error = "invalid_transition", message = e.Message });
        }
    }
}
