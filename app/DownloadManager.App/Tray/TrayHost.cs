using DownloadManager.App.Engine;
using DownloadManager.App.Startup;

namespace DownloadManager.App.Tray;

/// <summary>Something that draws the Tray Icon (Windows' notification area, or yad on Linux).</summary>
public interface ITrayIcon : IDisposable
{
    void Start();
}

/// <summary>
/// Shows the Tray Icon once the App answers, and removes it when the App stops. Windows: its own notification-area
/// icon. Linux: yad's icon when yad is installed and there is a display; otherwise no icon (the App still runs in
/// the background, the Extension opens the list, and the log says how to stop it). macOS: no icon yet.
/// Off with configuration <c>Tray=off</c> (the in-process test host).
/// </summary>
public sealed class TrayHost(TrayActions actions, IConfiguration config, ILoggerFactory logs) : IHostedLifecycleService
{
    public const string SwitchKey = "Tray";
    /// <summary>Configuration: the yad executable to use (tests: a fake). Else yad on PATH.</summary>
    public const string YadKey = "TrayYadPath";

    readonly ILogger log = logs.CreateLogger<TrayHost>();
    ITrayIcon? icon;

    public bool Enabled => !string.Equals(config[SwitchKey], "off", StringComparison.OrdinalIgnoreCase);

    /// <summary>The icon in use (tests), or null.</summary>
    public ITrayIcon? Icon => icon;

    public Task StartedAsync(CancellationToken ct)
    {
        if (!Enabled) return Task.CompletedTask;
        try
        {
            icon = Create();
            icon?.Start();
        }
        catch (Exception e)
        {
            log.LogWarning("No tray icon: {Message}", e.Message);
            icon = null;
        }
        return Task.CompletedTask;
    }

    ITrayIcon? Create()
    {
        var startedBy = config[StartedBy.Key];
        if (OperatingSystem.IsWindows()) return new WindowsTrayIcon(actions, startedBy, logs.CreateLogger<WindowsTrayIcon>());
        if (!OperatingSystem.IsLinux()) return null;

        var yad = config[YadKey] is { Length: > 0 } given ? given : ToolLocator.Resolve("yad");
        var display = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        if (yad is null || (!display && config[YadKey] is not { Length: > 0 }))
        {
            log.LogInformation(
                "No tray icon ({Reason}). The App runs in the background: the Extension opens the download list; " +
                "to stop it, run \"Stop Download Manager.sh\" or pkill -f DownloadManager.App.",
                yad is null ? "install yad for one" : "no display");
            return null;
        }
        return new YadTrayIcon(yad, actions, startedBy, logs.CreateLogger<YadTrayIcon>());
    }

    public Task StoppingAsync(CancellationToken ct)
    {
        icon?.Dispose();
        icon = null;
        return Task.CompletedTask;
    }

    public Task StartingAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StartAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken ct) => Task.CompletedTask;
}

public static class TrayServiceExtensions
{
    public static IServiceCollection AddTray(this IServiceCollection services)
    {
        services.AddSingleton<TrayActions>();
        services.AddSingleton<TrayHost>();
        services.AddHostedService(sp => sp.GetRequiredService<TrayHost>());
        return services;
    }
}
