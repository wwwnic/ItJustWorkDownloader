using DownloadManager.App.Settings;

namespace DownloadManager.App.Engine;

/// <summary>
/// yt-dlp-backed Engine. Split by operation to keep tickets apart:
/// YtDlpEngine.Formats.cs (list Formats), YtDlpEngine.Download.cs (run a Download).
/// Flags + output shapes are documented in app/FakeYtDlp/README.md.
/// </summary>
public sealed partial class YtDlpEngine(AppSettings settings) : IEngine
{
    /// <summary>yt-dlp executable to run (resolved on PATH when a bare name).</summary>
    string YtDlp => ToolLocator.Resolve(settings.YtDlpPath) ?? settings.YtDlpPath;

    /// <summary>ffmpeg location passed to yt-dlp via --ffmpeg-location.</summary>
    string Ffmpeg => ToolLocator.Resolve(settings.FfmpegPath) ?? settings.FfmpegPath;

    /// <summary>Runs yt-dlp with <paramref name="args"/>. See <see cref="ProcessRunner.RunAsync"/>.</summary>
    Task<ProcessResult> RunYtDlpAsync(IEnumerable<string> args, Action<string>? onStdOutLine, CancellationToken ct) =>
        ProcessRunner.RunAsync(YtDlp, args, onStdOutLine, ct);

    public async Task<string> GetVersionAsync(CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        ProcessResult r;
        try
        {
            r = await RunYtDlpAsync(["--version"], null, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new EngineException("'yt-dlp --version' timed out");
        }
        if (r.ExitCode != 0)
            throw new EngineException($"'yt-dlp --version' exited with code {r.ExitCode}: {r.StdErr.Trim()}");
        return r.StdOut.Trim();
    }
}
