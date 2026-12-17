using DownloadManager.App.Settings;
using System.Text.RegularExpressions;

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
    readonly SitePolicy? sites;

    public YtDlpEngine(SettingsStore store, FileEngine files, SitePolicy? sites = null)
    {
        this.sites = sites;
        settings = store.Current;
        streams = new StreamEngine(files, () => FfmpegExecutable, RemuxToPlayableAsync);
        WorkDir = Path.Combine(Path.GetDirectoryName(store.FilePath)!, "yt-dlp");
        DeleteLeftoverCookieFiles();
    }

    /// <summary>yt-dlp executable to run (resolved on PATH when a bare name).</summary>
    string YtDlp => ToolLocator.Resolve(settings.YtDlpPath) ?? settings.YtDlpPath;

    /// <summary>ffmpeg location passed to yt-dlp via --ffmpeg-location.</summary>
    string Ffmpeg => ToolLocator.Resolve(settings.FfmpegPath) ?? settings.FfmpegPath;

    static readonly string[] SingleAttempt =
        ["--retries", "0", "--fragment-retries", "0", "--extractor-retries", "0", "--abort-on-unavailable-fragments"];

    // Gate every networked invocation, including lookups and fallback. An unrelated worker
    // receiving a stop instruction cancels this process tree via the same permit.
    async Task<ProcessResult> RunNetworkAsync(string url, IEnumerable<string> args, CancellationToken ct,
        Action<string>? output = null, TimeSpan? timeout = null)
    {
        using var permit = sites?.Begin(url, ct);
        using var run = CancellationTokenSource.CreateLinkedTokenSource(permit?.Token ?? ct);
        if (timeout is { } limit) run.CancelAfter(limit);
        var diagnostics = new ToolDiagnostics(sites?.Clock ?? TimeProvider.System);
        bool Inspect(string line)
        {
            var restricted = diagnostics.Restricted;
            diagnostics.Add(line);
            if (restricted || !diagnostics.Restricted) return false;
            permit?.SuspendToolSite();
            return true;
        }
        ProcessResult result;
        try
        {
            run.Token.ThrowIfCancellationRequested();
            result = await ProcessRunner.RunAsync(YtDlp, args, output, run.Token, Inspect);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            if (diagnostics.Restricted || permit?.Token.IsCancellationRequested == true) throw new SiteHeldException();
            throw new EngineException("yt-dlp timed out", transient: true);
        }
        finally
        {
            // The site decision survives cancellation and is independent of the item's outcome.
            if (diagnostics.Restricted) permit?.ReportRestriction(diagnostics);
        }
        var code = diagnostics.StatusCode;
        if (!diagnostics.Restricted)
        {
            if (result.ExitCode == 0) permit?.Report(200);
            else if (code.HasValue) permit?.Report(code.Value);
        }

        if (result.ExitCode == 0) return result;
        if (diagnostics.Stop && code is not (403 or 404)) throw new SiteHeldException();
        throw ToolFailure(result, code);
    }

    [GeneratedRegex(@"\b(?:timed out|connection (?:reset|aborted|refused)|remote end closed connection|incompleteread|temporary failure in name resolution)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ConnectionFailure();
    [GeneratedRegex(@"(https?://[^\s?]+)\?[^\s]+", RegexOptions.IgnoreCase)]
    private static partial Regex QueryString();

    static EngineException ToolFailure(ProcessResult result, int? code)
    {
        var reason = QueryString().Replace(ErrorMessage(result), "$1");
        if (code != null && !ToolDiagnostics.HasHttpError(reason)) reason = $"HTTP {code}: {reason}";
        return new EngineException(reason, statusCode: code, transient: code is null && ConnectionFailure().IsMatch(reason));
    }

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
            return await ProcessRunner.RunAsync(YtDlp, args, null, cts.Token);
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
