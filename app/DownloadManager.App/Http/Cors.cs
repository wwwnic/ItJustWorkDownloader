namespace DownloadManager.App.Http;

/// <summary>
/// CORS: allows chrome-extension:// origins and the App's own page (http://127.0.0.1 / localhost).
/// Must run before token auth so preflights pass and 401s stay readable by the Extension.
/// </summary>
public static class Cors
{
    public const string Policy = "extension-and-own-page";

    public static IServiceCollection AddAppCors(this IServiceCollection services) =>
        services.AddCors(o => o.AddPolicy(Policy, p => p
            .SetIsOriginAllowed(IsAllowedOrigin)
            .WithHeaders(TokenAuth.Header, "Content-Type")
            .AllowAnyMethod()));

    public static bool IsAllowedOrigin(string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme == "chrome-extension") return true;
        return uri.Scheme == "http" && (uri.Host == "127.0.0.1" || uri.Host == "localhost");
    }
}
