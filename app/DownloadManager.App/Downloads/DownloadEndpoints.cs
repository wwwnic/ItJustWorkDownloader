using DownloadManager.App.Engine;
using DownloadManager.App.Settings;

namespace DownloadManager.App.Downloads;

/// <summary>
/// Create Download input. Needs a page or media URL and a Format id. Force skips the duplicate check.
/// Referrer, Origin, UserAgent, Cookies: headers the player sent for the media URL (used when there is no page URL).
/// </summary>
public sealed record CreateDownloadBody(
    string? PageUrl, string? MediaUrl, string? FormatId, string? FormatLabel, string? Title, bool Force = false,
    string? Referrer = null, string? Origin = null, string? UserAgent = null, string? Cookies = null, string? WatchPageUrl = null,
    long? SourceSizeBytes = null, bool SizeIsExact = false, double? DurationSeconds = null);

/// <summary>
/// Create File Download input (Extension, Captured Download). Url is the file's (final) URL; LinkUrl the address
/// Chrome started from, before redirects (the duplicate key). Force skips the duplicate check.
/// </summary>
public sealed record CreateFileDownloadBody(
    string? Url, string? PageUrl, string? Referrer, string? Cookies, string? UserAgent, string? FileName, long? Size,
    string? LinkUrl = null, bool Force = false);

/// <summary>Connections body: 1..16, or null to go back to the Settings' number.</summary>
public sealed record ConnectionsBody(int? Connections);
public sealed record DownloadFileBody(string? ExpectedPath, string? Name);

/// <summary>Download Store + Scheduler wiring and the /api/downloads endpoints.</summary>
public static class DownloadEndpoints
{
    public static IServiceCollection AddDownloads(this IServiceCollection services)
    {
        services.AddSingleton<DownloadStore>();
        services.AddSingleton<DownloadScheduler>();
        services.AddSingleton<IFolderOpener, OsFolderOpener>();
        services.AddSingleton<IDownloadFilePicker, OsDownloadFilePicker>();
        services.AddHostedService(sp => sp.GetRequiredService<DownloadScheduler>());
        return services;
    }

    public static IEndpointRouteBuilder MapDownloadEndpoints(this IEndpointRouteBuilder app)
    {
        // List Downloads: the whole Download List, newest first.
        app.MapGet("/api/downloads", (DownloadScheduler scheduler) => Results.Ok(scheduler.List()));
        app.MapPost("/api/downloads/batch", BatchDownloads.Add);

        // One entry per detected video, in popup order. Never return source URLs or playback links.
        app.MapPost("/api/downloads/saved", (string[] urls, DownloadStore store, Settings.AppSettings settings) =>
        {
            if (urls.Length > 50 || urls.Any(string.IsNullOrWhiteSpace)) return Results.BadRequest();
            return Results.Ok(urls.Select(url => store.SavedVideo(url) is { } d
                ? new { d.Id, d.Title, d.FormatLabel, d.TotalBytes, d.CreatedAt, d.WatchedAt, d.ResumeSeconds, d.PlaybackLength, settings.TrackPlayback }
                : null).ToArray());
        });

        // Create Download → 201 + the new Download.
        app.MapPost("/api/downloads", (CreateDownloadBody body, DownloadScheduler scheduler) =>
        {
            // Same 400 shape as List Formats.
            if (string.IsNullOrWhiteSpace(body.PageUrl) && string.IsNullOrWhiteSpace(body.MediaUrl))
                return Results.BadRequest(new { error = "bad_request", message = "pageUrl or mediaUrl is required" });
            if (string.IsNullOrWhiteSpace(body.FormatId))
                return Results.BadRequest(new { error = "bad_request", message = "formatId is required" });

            var created = scheduler.Create(new NewDownload(
                body.PageUrl, body.MediaUrl, body.FormatId!.Trim(), body.FormatLabel, body.Title, body.Force,
                RequestHeaders.From(body.Referrer, body.Origin, body.UserAgent, body.Cookies), body.WatchPageUrl,
                body.SourceSizeBytes, body.SizeIsExact, body.DurationSeconds));
            return Answer(created);
        });

        // Create File Download → probe first: 201 + the new File Download; can't fetch → 422 unreachable
        // (the Extension then gives the download back to Chrome); bad URL → 400.
        app.MapPost("/api/downloads/file", async (CreateFileDownloadBody body, IFileEngine files, DownloadScheduler scheduler, SitePolicy sites,
            CancellationToken ct) =>
        {
            if (!Uri.TryCreate(body.Url?.Trim(), UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
                return Results.BadRequest(new { error = "bad_request", message = "url must be an http or https address" });
            var request = new FileRequest(url.AbsoluteUri, body.Referrer, body.Cookies, body.UserAgent);
            var link = Uri.TryCreate(body.LinkUrl?.Trim(), UriKind.Absolute, out var l) && l.Scheme is "http" or "https"
                ? body.LinkUrl!.Trim() : null;
            if (!body.Force && scheduler.AlreadyDownloadedFile(link, request.Url) is { } previous)
                return Answer(new CreateResult(null, previous));
            using var origin = sites.Origin(link ?? request.Url);
            FileProbe probe;
            try { probe = await files.ProbeAsync(request, ct); }
            catch (EngineException e)
            {
                return Results.UnprocessableEntity(new { error = "unreachable", message = e.Message });
            }
            return Answer(scheduler.CreateFile(new NewFileDownload(request, body.PageUrl, body.FileName, probe, link, body.Force)));
        });

        // Pause / Resume / Retry → 200 + the Download; unknown id → 404; state doesn't allow it → 409.
        app.MapPost("/api/downloads/{id:long}/pause", (long id, DownloadScheduler s) => Transition(id, s.PauseAsync));
        app.MapPost("/api/downloads/{id:long}/resume", (long id, DownloadScheduler s) => Transition(id, s.ResumeAsync));
        app.MapPost("/api/downloads/{id:long}/retry", (long id, DownloadScheduler s) => Transition(id, s.RetryAsync));
        app.MapPost("/api/downloads/{id:long}/force", (long id, DownloadScheduler s) => Transition(id, s.ForceAsync));

        app.MapPost("/api/downloads/{id:long}/rename-file", (long id, DownloadFileBody body, DownloadScheduler s) =>
            FileAction(() => Task.FromResult(s.RenameFile(id, body.ExpectedPath, body.Name)), NotFound(id)));
        app.MapPost("/api/downloads/{id:long}/locate-file", (long id, DownloadFileBody body, DownloadScheduler s,
            IDownloadFilePicker picker, CancellationToken ct) =>
            FileAction(() => s.LocateFileAsync(id, body.ExpectedPath, picker, ct), Results.NoContent()));

        // Delete → 200 {id, fileDeleted}; ?deleteFile=true also removes the file + partials. Unknown id → 404.
        app.MapDelete("/api/downloads/{id:long}", async Task<IResult> (long id, bool? deleteFile, string? expectedPath, DownloadScheduler s) =>
        {
            try { return await s.DeleteAsync(id, deleteFile ?? false, expectedPath) is { } result ? Results.Ok(result) : NotFound(id); }
            catch (DownloadFileException e) { return Results.Json(new { message = e.Message }, statusCode: e.Status); }
        });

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

        // Connections → 200 + the Download (a running one uses the new number at once); out of 1..16 → 400.
        app.MapPost("/api/downloads/{id:long}/connections", (long id, ConnectionsBody body, DownloadScheduler s) =>
        {
            try
            {
                return s.SetConnections(id, body.Connections) is { } d ? Results.Ok(d) : NotFound(id);
            }
            catch (ArgumentOutOfRangeException)
            {
                return Results.BadRequest(new
                {
                    error = "bad_request",
                    message = $"connections must be {AppSettings.MinConnections} to {AppSettings.MaxConnections}, or null",
                });
            }
        });

        return app;
    }

    /// <summary>
    /// 201 + the new Download, or 409 "duplicate" (the one "already downloaded" check): a row in the Download List you
    /// still have. previous = its title, date and file; download = the row itself.
    /// </summary>
    static IResult Answer(CreateResult created) =>
        created.Duplicate is { } previous
            ? Results.Conflict(new
            {
                error = "duplicate",
                message = previous.Possible ? "You may already have this video"
                    : previous.Download?.State == DownloadState.Done ? "You already have this" : "This is already in the Download List",
                download = previous.Download,
                previous,
            })
            : Results.Created($"/api/downloads/{created.Download!.Id}", created.Download);

    static IResult NotFound(long id) => Results.NotFound(new { error = "not_found", message = $"No Download {id}" });

    static async Task<IResult> FileAction(Func<Task<Download?>> action, IResult whenEmpty)
    {
        try { return await action() is { } d ? Results.Ok(d) : whenEmpty; }
        catch (DownloadFileException e) { return Results.Json(new { message = e.Message }, statusCode: e.Status); }
    }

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
