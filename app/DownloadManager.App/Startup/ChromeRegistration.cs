using System.Text.Json;
using System.Text.RegularExpressions;
using DownloadManager.App.Settings;

namespace DownloadManager.App.Startup;

/// <summary>
/// Registers the App's exe with Chrome as the Native Host (<see cref="NativeHost.Name"/>) so the Extension can
/// have Chrome start the App. Runs on every normal start; also when a new Extension id is learned
/// (<see cref="Learn"/>): Chrome only lets the origins in the manifest's allowed_origins start it.
/// Problems are logged, never fatal.
/// </summary>
public sealed partial class ChromeRegistration(
    SettingsStore store, IConfiguration config, ILogger<ChromeRegistration> log) : IHostedService
{
    /// <summary>Configuration: "off" turns registration off (the in-process test host).</summary>
    public const string SwitchKey = "ChromeHosts";
    /// <summary>Configuration: write the manifest only into this folder (a Chrome profile's NativeMessagingHosts).</summary>
    public const string DirKey = "ChromeHostsDir";
    /// <summary>Configuration: the exe Chrome starts, instead of the App's own (tests).</summary>
    public const string ExeKey = "NativeHostPath";

    /// <summary>Header in which the Extension sends its id (Chrome sends no Origin on the Extension's GET requests).</summary>
    public const string ExtensionHeader = "X-Extension";

    /// <summary>Most Extension ids kept (an unpacked Extension gets a new id when loaded from another folder).</summary>
    public const int MaxExtensions = 10;

    /// <summary>
    /// Our Extension's id, fixed by the public <c>key</c> in extension/manifest.json (the same from any folder, on
    /// any PC). Always allowed to start the App and to pair (Native Host <c>pair</c>), from the App's first start.
    /// A test checks it matches the key.
    /// </summary>
    public static readonly IReadOnlyList<string> BuiltInExtensionIds = ["hnpnenekjhbndncnjlblfndiincggdai"];

    /// <summary>Every Extension id Chrome may let in: the built-in ones, then those that paired with the token.</summary>
    public static IReadOnlyList<string> AllowedIds(IEnumerable<string> learned) =>
        [.. BuiltInExtensionIds.Concat(learned).Distinct()];

    const string RegistryKey = @"Software\Google\Chrome\NativeMessagingHosts\" + NativeHost.Name;
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    readonly Lock gate = new();

    bool Enabled => !string.Equals(config[SwitchKey], "off", StringComparison.OrdinalIgnoreCase);

    public Task StartAsync(CancellationToken ct)
    {
        if (Enabled) Write();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

    [GeneratedRegex("^chrome-extension://([a-p]{32})/?$")]
    private static partial Regex ExtensionOrigin();

    [GeneratedRegex("^[a-p]{32}$")]
    private static partial Regex ExtensionIdShape();

    /// <summary>The Extension id of an Origin header (<c>chrome-extension://&lt;32 letters a-p&gt;</c>), else null.</summary>
    public static string? ExtensionId(string? origin) =>
        origin is not null && ExtensionOrigin().Match(origin) is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>The Extension's id from its <see cref="ExtensionHeader"/>, else from the Origin header; null if neither is one.</summary>
    public static string? ExtensionId(HttpRequest request) =>
        request.Headers[ExtensionHeader].ToString() is var id && ExtensionIdShape().IsMatch(id) ? id : ExtensionId(request.Headers.Origin.ToString());

    /// <summary>An authorised request came from this Extension: remember it and let it start the App.</summary>
    public void Learn(string id)
    {
        lock (gate)
        {
            var known = store.Current.ChromeExtensions;
            if (known.Contains(id) || BuiltInExtensionIds.Contains(id)) return;
            // A new list, never a change to the old one: a settings save (PUT /api/settings) may be writing it.
            store.Current.ChromeExtensions = [.. known.Append(id).TakeLast(MaxExtensions)];
            try { store.Save(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log.LogWarning("Could not save the Extension id: {Message}", e.Message);
            }
        }
        log.LogInformation("Extension {Id} may now start the App from Chrome.", id);
        if (Enabled) Write();
    }

    /// <summary>The manifest Chrome reads (null when there's no exe to point at).</summary>
    public object? Manifest()
    {
        var exe = config[ExeKey] is { Length: > 0 } given ? Path.GetFullPath(given) : AppLauncher.OwnExe();
        if (exe is null) return null;
        string[] origins;
        lock (gate) origins = AllowedIds(store.Current.ChromeExtensions).Select(id => $"chrome-extension://{id}/").ToArray();
        return new Dictionary<string, object>
        {
            ["name"] = NativeHost.Name,
            ["description"] = "Download Manager App: starts the App when the Extension needs it",
            ["path"] = exe,
            ["type"] = "stdio",
            ["allowed_origins"] = origins,
        };
    }

    /// <summary>(Re)writes the manifest where Chrome looks, and on Windows the registry key pointing at it.</summary>
    public void Write()
    {
        var manifest = Manifest();
        if (manifest is null)
        {
            log.LogInformation("Not registered with Chrome: no App exe in {Dir} (run the built exe for Chrome to start it).", AppContext.BaseDirectory);
            return;
        }
        var json = JsonSerializer.Serialize(manifest, Indented);
        lock (gate)
        {
            foreach (var dir in ManifestDirs())
            {
                try
                {
                    var path = Path.Combine(dir, NativeHost.Name + ".json");
                    Directory.CreateDirectory(dir);
                    if (!File.Exists(path) || File.ReadAllText(path) != json) File.WriteAllText(path, json);
                    if (OperatingSystem.IsWindows() && config[DirKey] is not { Length: > 0 }) PointRegistryAt(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    log.LogWarning("Could not register with Chrome in {Dir}: {Message}", dir, e.Message);
                }
            }
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static void PointRegistryAt(string manifestPath)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegistryKey);
        if (key.GetValue("") as string != manifestPath) key.SetValue("", manifestPath);
    }

    IEnumerable<string> ManifestDirs()
    {
        if (config[DirKey] is { Length: > 0 } only) return [Path.GetFullPath(only)];
        if (OperatingSystem.IsWindows()) return [Path.GetDirectoryName(store.FilePath)!]; // the registry points here
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS())
            return [Path.Combine(home, "Library", "Application Support", "Google", "Chrome", "NativeMessagingHosts")];
        var dirs = new List<string> { Path.Combine(home, ".config", "google-chrome", "NativeMessagingHosts") };
        var chromium = Path.Combine(home, ".config", "chromium");
        if (Directory.Exists(chromium)) dirs.Add(Path.Combine(chromium, "NativeMessagingHosts"));
        return dirs;
    }
}

public static class ChromeRegistrationExtensions
{
    /// <summary>
    /// After token auth: an authorised /api request from an Extension (its X-Extension header, or Origin
    /// chrome-extension://id) teaches the App that id. Holding the token is what lets an Extension have Chrome start the App.
    /// </summary>
    public static IApplicationBuilder UseExtensionLearning(this IApplicationBuilder app) => app.Use(async (ctx, next) =>
    {
        if (ctx.Request.Path.StartsWithSegments("/api") && ChromeRegistration.ExtensionId(ctx.Request) is { } id)
            ctx.RequestServices.GetRequiredService<ChromeRegistration>().Learn(id);
        await next();
    });
}
