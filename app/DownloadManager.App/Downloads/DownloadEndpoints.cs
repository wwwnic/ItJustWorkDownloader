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

            // Check + create under one lock so two identical requests can't both pass the check.
            lock (createGate)
            {
                if (!body.Force && FindDuplicate(scheduler, body.PageUrl, body.MediaUrl) is { } existing)
                    return Results.Conflict(new
                    {
                        error = "duplicate",
                        message = "This video is already in the Download List",
                        download = existing,
                    });

                var d = scheduler.Create(new NewDownload(body.PageUrl, body.MediaUrl, body.FormatId!.Trim(), body.FormatLabel, body.Title));
                return Results.Created($"/api/downloads/{d.Id}", d);
            }
        });

        // Pause / Resume / Retry → 200 + the Download; unknown id → 404; state doesn't allow it → 409.
        app.MapPost("/api/downloads/{id:long}/pause", (long id, DownloadScheduler s) => Transition(id, s.PauseAsync));
        app.MapPost("/api/downloads/{id:long}/resume", (long id, DownloadScheduler s) => Transition(id, s.ResumeAsync));
        app.MapPost("/api/downloads/{id:long}/retry", (long id, DownloadScheduler s) => Transition(id, s.RetryAsync));

        return app;
    }

    static async Task<IResult> Transition(long id, Func<long, Task<Download?>> action)
    {
        try
        {
            return await action(id) is { } d
                ? Results.Ok(d)
                : Results.NotFound(new { error = "not_found", message = $"No Download {id}" });
        }
        catch (InvalidTransitionException e)
        {
            return Results.Conflict(new { error = "invalid_transition", message = e.Message });
        }
    }

    static readonly Lock createGate = new();

    /// <summary>
    /// Same video = same page URL; with no page URL, same media URL. Any state counts.
    /// Newest match wins (List is newest first, with live progress).
    /// </summary>
    static Download? FindDuplicate(DownloadScheduler scheduler, string? pageUrl, string? mediaUrl)
    {
        var page = NormaliseUrl(pageUrl);
        var media = NormaliseUrl(mediaUrl);
        return page is not null
            ? scheduler.List().FirstOrDefault(d => NormaliseUrl(d.PageUrl) == page)
            : scheduler.List().FirstOrDefault(d => NormaliseUrl(d.MediaUrl) == media);
    }

    /// <summary>Duplicate key: trimmed, fragment (#...) dropped. Otherwise exact (case-sensitive).</summary>
    static string? NormaliseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var s = url.Trim();
        var hash = s.IndexOf('#');
        return hash < 0 ? s : s[..hash];
    }
}
