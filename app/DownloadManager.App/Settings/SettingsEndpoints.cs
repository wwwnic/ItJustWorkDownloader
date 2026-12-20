using DownloadManager.App.Startup;

namespace DownloadManager.App.Settings;

/// <summary>The settings the web page can change. Null fields are left as they are.</summary>
public sealed record SettingsBody(int? FileConnections, int? StreamConnections, string? VlcPath, bool? StartAtLogin = null, int? MaxDownloads = null, bool? MarkWatchedOnPlay = null, bool? TrackPlayback = null, int? ResumeRewindSeconds = null);

/// <summary>GET / PUT /api/settings: connections, the VLC location and start at login (the rest stays in the settings file).</summary>
public static class SettingsEndpoints
{
    public static IEndpointRouteBuilder MapSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/settings", (AppSettings s, LoginStart login) => Results.Ok(View(s, login)));

        // PUT → 200 + the settings, saved to the settings file; a number out of 1..16 → 400 and nothing changes.
        // Running Downloads use new connection numbers at once (unless they have their own).
        // Start at login is written or removed first; if that fails → 500 and nothing changes.
        app.MapPut("/api/settings", (SettingsBody body, SettingsStore store, LoginStart login, ILogger<LoginStart> log, Downloads.DownloadScheduler scheduler) =>
        {
            if (body.ResumeRewindSeconds is int seconds && !AppSettings.RewindChoices.Contains(seconds))
                return Results.BadRequest(new { error = "bad_request", message = "Choose a listed rewind duration." });
            if (body.MaxDownloads is < 1 or > AppSettings.DownloadLimit)
                return Results.BadRequest(new { error = "bad_request", message = $"Maximum downloads must be 1 to {AppSettings.DownloadLimit}." });
            foreach (var n in new[] { body.FileConnections, body.StreamConnections })
                if (n is { } v && (v < AppSettings.MinConnections || v > AppSettings.MaxConnections))
                    return Results.BadRequest(new
                    {
                        error = "bad_request",
                        message = $"connections must be {AppSettings.MinConnections} to {AppSettings.MaxConnections}",
                    });
            var s = store.Current;
            if (body.StartAtLogin is { } atLogin)
            {
                // Turning it on when it was off (in the App, or in Task Manager / the desktop's startup settings)
                // is the person turning it on: Task Manager's "Disabled" mark is cleared too. Otherwise their
                // choice there stays.
                try { login.Apply(atLogin, fromSettings: atLogin && (!s.StartAtLogin || login.TurnedOffOutside())); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    log.LogWarning("Could not change the start at login: {Message}", e.Message);
                    return Results.Json(new { error = "login_start_failed", message = $"Could not change the start at login: {e.Message}" },
                        statusCode: StatusCodes.Status500InternalServerError);
                }
                s.StartAtLogin = atLogin;
            }
            if (body.FileConnections is { } f) s.FileConnections = f;
            if (body.StreamConnections is { } st) s.StreamConnections = st;
            if (body.VlcPath is not null) s.VlcPath = body.VlcPath.Trim();
            var previousRewind = s.ResumeRewindSeconds;
            if (body.ResumeRewindSeconds is int rewind) s.ResumeRewindSeconds = rewind;
            var previousTracking = s.TrackPlayback;
            if (body.TrackPlayback is { } tracking) s.TrackPlayback = tracking;
            var previousMark = s.MarkWatchedOnPlay;
            if (body.MarkWatchedOnPlay is { } mark) s.MarkWatchedOnPlay = mark;
            var previousLimit = s.MaxDownloads;
            if (body.MaxDownloads is { } limit) s.MaxDownloads = limit;
            try { store.Save(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                s.MaxDownloads = previousLimit;
                s.MarkWatchedOnPlay = previousMark;
                s.ResumeRewindSeconds = previousRewind;
                s.TrackPlayback = previousTracking;
                return Results.Json(new { error = "save_failed", message = $"Could not save the settings: {e.Message}" },
                    statusCode: StatusCodes.Status500InternalServerError);
            }
            if (s.MaxDownloads > previousLimit) scheduler.StartWaiting();
            return Results.Ok(View(s, login));
        });
        return app;
    }

    static object View(AppSettings s, LoginStart login) => new
    {
        maxDownloads = s.MaxDownloads,
        downloadLimit = AppSettings.DownloadLimit,
        fileConnections = s.FileConnections,
        streamConnections = s.StreamConnections,
        vlcPath = s.VlcPath,
        markWatchedOnPlay = s.MarkWatchedOnPlay,
        trackPlayback = s.TrackPlayback,
        resumeRewindSeconds = s.ResumeRewindSeconds,
        rewindChoices = AppSettings.RewindChoices,
        minConnections = AppSettings.MinConnections,
        maxConnections = AppSettings.MaxConnections,
        // What really happens at login: off when Task Manager or the desktop turned it off.
        startAtLogin = s.StartAtLogin && !login.TurnedOffOutside(),
        startAtLoginAvailable = login.Unavailable() is null,
        startAtLoginNote = login.Unavailable(),
        platform = LoginStart.Platform,
    };
}
