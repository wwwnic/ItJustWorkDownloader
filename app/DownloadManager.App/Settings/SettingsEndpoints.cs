using DownloadManager.App.Startup;

namespace DownloadManager.App.Settings;

/// <summary>The settings the web page can change. Null fields are left as they are.</summary>
public sealed record SettingsBody(int? FileConnections, int? StreamConnections, string? VlcPath, bool? StartAtLogin = null);

/// <summary>GET / PUT /api/settings: connections, the VLC location and start at login (the rest stays in the settings file).</summary>
public static class SettingsEndpoints
{
    public static IEndpointRouteBuilder MapSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/settings", (AppSettings s, LoginStart login) => Results.Ok(View(s, login)));

        // PUT → 200 + the settings, saved to the settings file; a number out of 1..16 → 400 and nothing changes.
        // Running Downloads use new connection numbers at once (unless they have their own).
        // Start at login is written or removed first; if that fails → 500 and nothing changes.
        app.MapPut("/api/settings", (SettingsBody body, SettingsStore store, LoginStart login, ILogger<LoginStart> log) =>
        {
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
                // Every Save sends it: only a real off → on change counts as the person turning it on (it clears
                // Task Manager's "Disabled" mark); otherwise Task Manager's choice stays.
                try { login.Apply(atLogin, fromSettings: atLogin && !s.StartAtLogin); }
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
            try { store.Save(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Results.Json(new { error = "save_failed", message = $"Could not save the settings: {e.Message}" },
                    statusCode: StatusCodes.Status500InternalServerError);
            }
            return Results.Ok(View(s, login));
        });
        return app;
    }

    static object View(AppSettings s, LoginStart login) => new
    {
        fileConnections = s.FileConnections,
        streamConnections = s.StreamConnections,
        vlcPath = s.VlcPath,
        minConnections = AppSettings.MinConnections,
        maxConnections = AppSettings.MaxConnections,
        startAtLogin = s.StartAtLogin,
        startAtLoginAvailable = login.Unavailable() is null,
        startAtLoginNote = login.Unavailable(),
        platform = LoginStart.Platform,
    };
}
