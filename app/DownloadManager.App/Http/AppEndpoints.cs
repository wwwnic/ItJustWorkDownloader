namespace DownloadManager.App.Http;

/// <summary>The App itself: quit (Tray Icon, the build script, tests).</summary>
public static class AppEndpoints
{
    public static IEndpointRouteBuilder MapAppEndpoints(this IEndpointRouteBuilder app)
    {
        // Stops the App as closing it does: running Downloads come back Paused on the next start.
        // The stop starts once the reply is sent, so the caller always gets its 202.
        app.MapPost("/api/app/quit", (HttpContext ctx, IHostApplicationLifetime lifetime) =>
        {
            ctx.Response.OnCompleted(() =>
            {
                lifetime.StopApplication();
                return Task.CompletedTask;
            });
            return Results.Accepted();
        });
        return app;
    }
}
