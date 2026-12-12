using System.Net;
using DownloadManager.App.Settings;
using Microsoft.Extensions.FileProviders;

namespace DownloadManager.App.Http;

/// <summary>
/// Serves the built React page (web/ → wwwroot). index.html gets the token injected
/// into <c>&lt;meta name="dm-token"&gt;</c> so the App's own page can call /api.
/// </summary>
public static class WebPage
{
    public const string DirKey = "WebPageDir";
    public const string TokenPlaceholder = "__DM_TOKEN__";

    public static WebApplication UseWebPage(this WebApplication app)
    {
        var dir = app.Configuration[DirKey] ?? Path.Combine(app.Environment.ContentRootPath, "wwwroot");

        // Only /assets is served raw; index.html always goes through ServeIndex.
        // Created if missing so a build made after the App started is served without restart.
        var assets = Directory.CreateDirectory(Path.Combine(dir, "assets")).FullName;
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(assets),
            RequestPath = "/assets",
        });

        app.MapGet("/", (HttpContext ctx, AppSettings settings) => ServeIndex(ctx, settings, dir));
        app.MapGet("/index.html", (HttpContext ctx, AppSettings settings) => ServeIndex(ctx, settings, dir));
        return app;
    }

    static IResult ServeIndex(HttpContext ctx, AppSettings settings, string dir)
    {
        if (!IsOwnPageRequest(ctx.Request))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var path = Path.Combine(dir, "index.html");
        if (!File.Exists(path))
            return Results.NotFound("Web page not built. Run `npm install && npm run build` in /web.");

        var html = File.ReadAllText(path).Replace(TokenPlaceholder, WebUtility.HtmlEncode(settings.Token));
        ctx.Response.Headers.CacheControl = "no-store";
        return Results.Content(html, "text/html; charset=utf-8");
    }

    /// <summary>
    /// The token-bearing page is only for a browser tab opened on the App itself.
    /// Host must be loopback (blocks DNS rebinding); a fetch from any other page (e.g. the
    /// Extension, which CORS lets through) is refused via Sec-Fetch-Site / Origin.
    /// A top-level navigation started elsewhere is allowed: the Extension's "Open download list"
    /// opens the tab through Chrome's tabs API, which Chrome reports as cross-site. The page then
    /// loads in its own tab and the page that started the navigation can't read it; frames
    /// (Sec-Fetch-Dest iframe) and fetches stay refused.
    /// </summary>
    static bool IsOwnPageRequest(HttpRequest req)
    {
        if (req.Host.Host is not ("127.0.0.1" or "localhost" or "[::1]")) return false;

        var site = req.Headers["Sec-Fetch-Site"].ToString();
        var topLevelNavigation = req.Headers["Sec-Fetch-Mode"] == "navigate" && req.Headers["Sec-Fetch-Dest"] == "document";
        if (site.Length > 0 && site is not ("none" or "same-origin") && !topLevelNavigation) return false;

        var origin = req.Headers.Origin.ToString();
        if (origin.Length > 0 && origin != $"{req.Scheme}://{req.Host}") return false;

        return true;
    }
}
