using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace DownloadManager.App.Engine;

/// <param name="StdOut">Whole stdout, only when no line callback was given.</param>
/// <param name="StdErr">Tail of stderr (last ~64 KB).</param>
public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr);

/// <summary>
/// Runs a child process: argument list (no shell quoting), UTF-8 both ways, stdout + stderr read
/// concurrently, cancel kills the whole process tree.
/// </summary>
public static class ProcessRunner
{
    const int StdErrTailChars = 64 * 1024;

    /// <param name="onStdOutLine">Called per stdout line as it arrives. Null → stdout collected into the result.</param>
    /// <param name="stopOnErrorLine">Inspect stderr as it arrives. True stops the process tree.
    /// Continue draining buffered lines so a following Retry-After is recorded.</param>
    /// <exception cref="EngineException">The program can't be started.</exception>
    /// <exception cref="OperationCanceledException">Cancelled; the process tree has been killed. Not thrown when the
    /// process had already exited with code 0: then its result is returned.</exception>
    public static async Task<ProcessResult> RunAsync(
        string fileName, IEnumerable<string> args, Action<string>? onStdOutLine = null, CancellationToken ct = default,
        Func<string, bool>? stopOnErrorLine = null)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["PYTHONIOENCODING"] = "utf-8"; // real yt-dlp on Windows
        psi.Environment["PYTHONUTF8"] = "1";

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start()) throw new EngineException($"could not start '{fileName}'");
        }
        catch (Win32Exception e)
        {
            throw new EngineException($"could not start '{fileName}': {e.Message}", e);
        }

        var collected = onStdOutLine is null ? new StringBuilder() : null;
        var stdoutTask = Task.Run(async () =>
        {
            while (await process.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line)
            {
                if (collected is not null) collected.AppendLine(line);
                else onStdOutLine!(line);
            }
        }, CancellationToken.None);
        var stderr = new StringBuilder();
        var stderrTask = Task.Run(async () =>
        {
            var buffer = new char[4096];
            var line = new StringBuilder();
            var stopped = false;
            void Emit()
            {
                if (line.Length == 0) return;
                if (stopOnErrorLine!(line.ToString()) && !stopped)
                {
                    stopped = true;
                    Kill(process);
                }
                line.Clear();
            }
            int n;
            while ((n = await process.StandardError.ReadAsync(buffer, CancellationToken.None)) > 0)
            {
                stderr.Append(buffer, 0, n);
                if (stderr.Length > StdErrTailChars * 2) stderr.Remove(0, stderr.Length - StdErrTailChars);
                if (stopOnErrorLine is null) continue;
                for (int i = 0; i < n; i++)
                {
                    if (buffer[i] is '\r' or '\n') Emit();
                    else if (line.Append(buffer[i]).Length == StdErrTailChars) Emit();
                }
            }
            Emit();
        }, CancellationToken.None);

        using (ct.Register(() => Kill(process)))
        {
            await process.WaitForExitAsync(CancellationToken.None);
            await Task.WhenAll(stdoutTask, stderrTask);
        }
        // A clean exit wins over a late cancel (e.g. pause just as it finished): the work is done.
        // A killed process never exits 0.
        if (process.ExitCode != 0) ct.ThrowIfCancellationRequested();

        var err = stderr.Length > StdErrTailChars ? stderr.ToString(stderr.Length - StdErrTailChars, StdErrTailChars) : stderr.ToString();
        return new ProcessResult(process.ExitCode, collected?.ToString() ?? "", err);
    }

    static void Kill(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { /* already gone */ }
        catch (Win32Exception) { /* exiting */ }
    }
}
