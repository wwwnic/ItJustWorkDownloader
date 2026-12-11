using System.Security.Cryptography;
using System.Text;
using DownloadManager.App.Settings;

namespace DownloadManager.App.Http;

/// <summary>Rejects /api requests whose X-Token header doesn't match the pairing token (401).</summary>
public static class TokenAuth
{
    public const string Header = "X-Token";

    public static IApplicationBuilder UseTokenAuth(this IApplicationBuilder app) => app.Use(async (ctx, next) =>
    {
        if (ctx.Request.Path.StartsWithSegments("/api"))
        {
            var expected = ctx.RequestServices.GetRequiredService<AppSettings>().Token;
            var given = ctx.Request.Headers[Header].ToString();
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(expected)))
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await ctx.Response.WriteAsJsonAsync(new { error = "missing or wrong token" });
                return;
            }
        }
        await next();
    });
}
