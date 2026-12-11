using DownloadManager.Tests.Support;

namespace DownloadManager.Tests;

public class StartupCheckTests
{
    static Exception StartupFailure(AppFactory app)
    {
        var ex = Record.Exception(() => app.CreateClient());
        Assert.NotNull(ex);
        return ex;
    }

    [Fact]
    public void Missing_ytdlp_path_fails_startup_naming_ytdlp()
    {
        var missing = Path.Combine(Path.GetTempPath(), "nowhere-" + Guid.NewGuid().ToString("N"), "yt-dlp");
        using var app = new AppFactory(s => s["YtDlpPath"] = missing);

        var ex = StartupFailure(app);

        Assert.Contains("yt-dlp", ex.ToString());
        Assert.Contains(missing, ex.ToString());
    }

    [Fact]
    public void Ytdlp_not_on_path_fails_startup_naming_ytdlp()
    {
        using var app = new AppFactory(s => s["YtDlpPath"] = "no-such-yt-dlp-" + Guid.NewGuid().ToString("N"));

        var ex = StartupFailure(app);

        Assert.Contains("yt-dlp not found", ex.ToString());
    }

    [Fact]
    public void Missing_ffmpeg_fails_startup_naming_ffmpeg()
    {
        var missing = Path.Combine(Path.GetTempPath(), "nowhere-" + Guid.NewGuid().ToString("N"), "ffmpeg");
        using var app = new AppFactory(s => s["FfmpegPath"] = missing);

        var ex = StartupFailure(app);

        Assert.Contains("ffmpeg not found", ex.ToString());
        Assert.Contains(missing, ex.ToString());
    }

    [Fact]
    public void Ytdlp_that_does_not_run_fails_startup()
    {
        using var app = new AppFactory();
        // An existing file that is not a runnable program.
        var bogus = Path.Combine(app.RootDir, OperatingSystem.IsWindows() ? "yt-dlp.exe" : "yt-dlp");
        File.WriteAllText(bogus, "not a program");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(bogus, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var settings = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(app.SettingsPath))!;
        settings["YtDlpPath"] = bogus;
        File.WriteAllText(app.SettingsPath, settings.ToJsonString());

        var ex = StartupFailure(app);

        Assert.Contains("yt-dlp", ex.ToString());
        Assert.Contains(bogus, ex.ToString());
    }
}
