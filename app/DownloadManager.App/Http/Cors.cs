using DownloadManager.App.Settings;
using DownloadManager.App.Startup;
using Microsoft.AspNetCore.Cors.Infrastructure;

namespace DownloadManager.App.Http;

/// <summary>
/// CORS: allows chrome-extension:// origins and the App's own page (http://127.0.0.1 / localhost on the
/// App's port). Must run before token auth so preflights pass and 401s stay readable by the Extension.
/// </summary>
public static class Cors
{
    public const string Policy = "extension-and-own-page";

    public static IServiceCollection AddAppCors(this IServiceCollection services)
    {
        services.AddCors();
        // Port from Settings, resolved lazily so test-host overrides apply.
        services.AddOptions<CorsOptions>().Configure<AppSettings>((o, settings) => o.AddPolicy(Policy, p => p
            .SetIsOriginAllowed(origin => IsAllowedOrigin(origin, settings.Port))
            .WithHeaders(TokenAuth.Header, "Content-Type", ChromeRegistration.ExtensionHeader)
            .AllowAnyMethod()));
        return services;
    }

    static bool IsAllowedOrigin(string origin, int appPort)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme == "chrome-extension") return true;
        return uri.Scheme == "http" && (uri.Host is "127.0.0.1" or "localhost") &&uri.Port == appPort;
    }
}
