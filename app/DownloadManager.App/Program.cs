using DownloadManager.App.Http;
using DownloadManager.App.Settings;
using DownloadManager.App.Startup;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton(sp =>
    SettingsStore.Load(sp.GetRequiredService<IConfiguration>()[SettingsStore.PathKey]));
builder.Services.AddSingleton(sp => sp.GetRequiredService<SettingsStore>().Current);
builder.Services.AddHostedService<StartupChecks>();

var app = builder.Build();

app.UseTokenAuth();

app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));

app.Run();

public partial class Program;
