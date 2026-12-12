namespace DownloadManager.App.Settings;

/// <summary>The settings the web page can change. Null fields are left as they are.</summary>
public sealed record SettingsBody(int? FileConnections, int? StreamConnections, string? VlcPath);

/// <summary>GET / PUT /api/settings: connections and the VLC location (the rest stays in the settings file).</summary>
public static class SettingsEndpoints
{
    public static IEndpointRouteBuilder MapSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/settings", (AppSettings s) => Results.Ok(View(s)));

        // PUT → 200 + the settings, saved to the settings file; a number out of 1..16 → 400 and nothing changes.
        // Running Downloads use new connection numbers at once (unless they have their own).
        app.MapPut("/api/settings", (SettingsBody body, SettingsStore store) =>
        {
            foreach (var n in new[] { body.FileConnections, body.StreamConnections })
                if (n is { } v && (v < AppSettings.MinConnections || v > AppSettings.MaxConnections))
                    return Results.BadRequest(new
                    {
                        error = "bad_request",
                        message = $"connections must be {AppSettings.MinConnections} to {AppSettings.MaxConnections}",
                    });
            var s = store.Current;
            if (body.FileConnections is { } f) s.FileConnections = f;
            if (body.StreamConnections is { } st) s.StreamConnections = st;
            if (body.VlcPath is not null) s.VlcPath = body.VlcPath.Trim();
            try { store.Save(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Results.Json(new { error = "save_failed", message = $"Could not save the settings: {e.Message}" },
                    statusCode: StatusCodes.Status500InternalServerError);
            }
            return Results.Ok(View(s));
        });
        return app;
    }

    static object View(AppSettings s) => new
    {
        fileConnections = s.FileConnections,
        streamConnections = s.StreamConnections,
        vlcPath = s.VlcPath,
        minConnections = AppSettings.MinConnections,
        maxConnections = AppSettings.MaxConnections,
    };
}
