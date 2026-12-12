using DownloadManager.App.Settings;

namespace DownloadManager.App.Engine;

/// <summary>
/// yt-dlp-backed Engine. Split by operation to keep tickets apart:
/// YtDlpEngine.Formats.cs (list Formats), YtDlpEngine.Download.cs (run a Download).
/// Flags + output shapes are documented in app/FakeYtDlp/README.md.
/// </summary>
public sealed partial class YtDlpEngine : IEngine
{
    readonly AppSettings settings;
    readonly StreamEngine streams;

    public YtDlpEngine(SettingsStore store, FileEngine files)
    {
        settings = store.Current;
        streams = new StreamEngine(files, () => FfmpegExecutable, RemuxToPlayableAsync);
        WorkDir = Path.Combine(Path.GetDirectoryName(store.FilePath)!, "yt-dlp");
        DeleteLeftoverCookieFiles();
    }

    /// <summary>yt-dlp executable to run (resolved on PATH when a bare name).</summary>
    string YtDlp => ToolLocator.Resolve(settings.YtDlpPath) ?? settings.YtDlpPath;

    /// <summary>ffmpeg location passed to yt-dlp via --ffmpeg-location.</summary>
    string Ffmpeg => ToolLocator.Resolve(settings.FfmpegPath) ?? settings.FfmpegPath;

    /// <summary>Runs yt-dlp with <paramref name="args"/>. See <see cref="ProcessRunner.RunAsync"/>.</summary>
    Task<ProcessResult> RunYtDlpAsync(IEnumerable<string> args, Action<string>? onStdOutLine, CancellationToken ct) =>
        ProcessRunner.RunAsync(YtDlp, args, onStdOutLine, ct);

    /// <summary>
    /// Runs yt-dlp collecting stdout, killed after <paramref name="timeout"/>.
    /// </summary>
    /// <exception cref="EngineException">Timed out (<paramref name="timeoutMessage"/>) or couldn't start.</exception>
    async Task<ProcessResult> RunYtDlpAsync(IEnumerable<string> args, TimeSpan timeout, string timeoutMessage, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            return await RunYtDlpAsync(args, null, cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new EngineException(timeoutMessage);
        }
    }

    /// <summary>
    /// User-readable reason a yt-dlp run failed: last "ERROR:" line of stderr (prefix removed), else its
    /// last line, else the exit code.
    /// </summary>
    static string ErrorMessage(ProcessResult r)
    {
        var lines = r.StdErr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var error = lines.LastOrDefault(l => l.StartsWith("ERROR:", StringComparison.Ordinal));
        if (error is not null) return error["ERROR:".Length..].Trim();
        return lines.Length > 0 ? lines[^1] : $"yt-dlp exited with code {r.ExitCode}";
    }

    public async Task<string> GetVersionAsync(CancellationToken ct = default)
    {
        var r = await RunYtDlpAsync(["--version"], TimeSpan.FromSeconds(30), "'yt-dlp --version' timed out", ct);
        if (r.ExitCode != 0)
            throw new EngineException($"'yt-dlp --version' exited with code {r.ExitCode}: {r.StdErr.Trim()}");
        return r.StdOut.Trim();
    }
}
