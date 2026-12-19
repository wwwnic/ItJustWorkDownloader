using System.Net;
using DownloadManager.App.Downloads;
using DownloadManager.App.Engine;
using DownloadManager.App.Http;
using DownloadManager.App.Logging;
using DownloadManager.App.Playback;
using DownloadManager.App.Settings;
using DownloadManager.App.Startup;
using DownloadManager.App.Tray;

// Started by Chrome for the Extension (Native Host): start the App in the background if needed, answer, exit.
if (NativeHost.IsChromeLaunch(args)) return await NativeHost.RunAsync(args);

// Windows: the App is a GUI program (no console window). Started from a terminal, it still logs there.
if (OperatingSystem.IsWindows()) WindowsUi.AttachToParentConsole();

// Started at login: Windows' Run key gives no working folder, and it's where a built-from-source App finds its web page.
if (StartedBy.IsLoginStart(args))
{
    try { Directory.SetCurrentDirectory(AppLauncher.WorkingFolder(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))); }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the exe's folder then; logged as a missing page */ }
}

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton(sp =>
    SettingsStore.Load(sp.GetRequiredService<IConfiguration>()[SettingsStore.PathKey]));
builder.Services.AddSingleton(sp => sp.GetRequiredService<SettingsStore>().Current);
// The log file next to the settings file (with no console, it's where the App's messages go).
builder.Services.AddSingleton(sp =>
    new FileLoggerProvider(FileLoggerProvider.PathFor(sp.GetRequiredService<IConfiguration>()[SettingsStore.PathKey])));
builder.Services.AddSingleton<ILoggerProvider>(sp => sp.GetRequiredService<FileLoggerProvider>());
builder.Services.AddSingleton<IShellOpener, OsShellOpener>();
builder.Services.AddSingleton<IEngine, YtDlpEngine>();
builder.Services.AddSingleton<FileEngine>();
builder.Services.AddSingleton<IFileEngine>(sp => sp.GetRequiredService<FileEngine>());
builder.Services.AddSingleton<QuickFormats>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp => new SitePolicy(sp.GetRequiredService<TimeProvider>(),
    Path.Combine(Path.GetDirectoryName(sp.GetRequiredService<SettingsStore>().FilePath)!, "site-holds.json")));
builder.Services.AddSingleton<SiteVerdicts>();
builder.Services.AddSingleton<FormatLister>();
builder.Services.AddHostedService<StartupChecks>();
builder.Services.AddSingleton<ChromeRegistration>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ChromeRegistration>());
builder.Services.AddSingleton<LoginStart>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<LoginStart>());
builder.Services.AddAppCors();
builder.Services.AddDownloads();
builder.Services.AddPlayback();
builder.Services.AddTray();

// 127.0.0.1 only, port from Settings (resolved lazily so test-host overrides apply).
builder.Services.AddOptions<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions>()
    .Configure<AppSettings>((kestrel, settings) => kestrel.Listen(IPAddress.Loopback, settings.Port));

var app = builder.Build();

// One App at a time, taken before anything opens the settings or the Download List (services are created
// lazily, when the host starts). A second App, e.g. started by Chrome while this one was slow to answer, would
// otherwise pause this one's running Downloads and delete its files before failing on the port.
var settingsPath = app.Configuration[SettingsStore.PathKey];
var startedBy = app.Configuration[StartedBy.Key];
using var instance = InstanceLock.TakeOrWait(InstanceLock.PathFor(settingsPath));
if (instance is null)
{
    Console.Error.WriteLine("Download Manager is already running.");
    // Started again from Explorer or the Start menu: what the person wants is the running App's list.
    if (StartedBy.SecondLaunchOpensList(startedBy)) await SecondLaunch.OpenListAsync(settingsPath, new OsShellOpener());
    return InstanceLock.AlreadyRunningExitCode;
}

app.UseCors(Cors.Policy); // before auth: preflights pass, 401s carry CORS headers
app.UseTokenAuth();
app.UseExtensionLearning();

app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));
app.MapFormatsEndpoint();
app.MapGet("/api/sites/holds", (SitePolicy sites) => Results.Ok(sites.Holds()));
app.MapPost("/api/sites/resume", (ResumeSiteBody body, SitePolicy sites) =>
    sites.Resume(body.Site) ? Results.NoContent() : Results.Conflict(new { message = "This site is not paused manually." }));
var downloads = app.MapGroup("").AddEndpointFilter(CollectionEndpoints.Errors);
downloads.MapDownloadEndpoints();
downloads.MapListEndpoints();
downloads.MapCollectionEndpoints();
app.MapSettingsEndpoints();
app.MapPlaybackEndpoints();
app.MapAppEndpoints();
app.UseWebPage();

var throwStartupErrors = app.Configuration.GetValue<bool>("ThrowStartupErrors"); // read before the host is disposed
try
{
    app.Run();
    return 0;
}
// Clear message + exit code 1 instead of a stack trace. The in-process test host sets
// ThrowStartupErrors so the exception reaches it (a normal return would just dispose the host).
catch (StartupException e) when (!throwStartupErrors)
{
    Console.Error.WriteLine(e.Message);
    NativeHost.WriteStartError(settingsPath, e.Message); // the Native Host shows it in the popup
    FileLoggerProvider.WriteNow(settingsPath, LogLevel.Error, "Startup", e.Message);
    StartErrorNotice.Show(startedBy, e.Message); // started by a person: there's no console to read it in
    return 1;
}
catch (Exception e) when (!throwStartupErrors)
{
    NativeHost.WriteStartError(settingsPath, e.Message);
    FileLoggerProvider.WriteNow(settingsPath, LogLevel.Critical, "Startup", "The App stopped.", e);
    StartErrorNotice.Show(startedBy, $"The App stopped: {e.Message}");
    throw;
}

public partial class Program;
public sealed record ResumeSiteBody(string? Site);
