using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using DownloadManager.App.Engine;

namespace DownloadManager.App.Downloads;

public interface IDownloadFilePicker
{
    Task<string?> PickAsync(string folder, CancellationToken ct);
}

sealed class OsDownloadFilePicker(ILogger<OsDownloadFilePicker> log) : IDownloadFilePicker
{
    int picking;

    public async Task<string?> PickAsync(string folder, CancellationToken ct)
    {
        if (Interlocked.Exchange(ref picking, 1) != 0)
            throw new DownloadFileException("A Locate file window is already open.");
        try
        {
            var start = StartInfo(Directory.Exists(folder) ? folder : "");
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            start.StandardOutputEncoding = Encoding.UTF8;
            using var process = Process.Start(start) ?? throw new InvalidOperationException("File picker did not start.");
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(ct);
                var errors = process.StandardError.ReadToEndAsync(ct);
                await process.WaitForExitAsync(ct);
                var error = await errors;
                var path = await output;
                // yad and osascript append a newline. Strip only that separator.
                if (!OperatingSystem.IsWindows() && path.EndsWith('\n')) path = path[..^1];
                if (process.ExitCode == 0) return path.Length == 0 ? null : path;
                if (OperatingSystem.IsLinux() && (process.ExitCode == 252 || process.ExitCode == 1 && error.Length == 0))
                    return null;
                throw new InvalidOperationException($"File picker exited with code {process.ExitCode}: {error}");
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (InvalidOperationException) { }
                throw;
            }
        }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException)
        {
            log.LogWarning(e, "Could not open the Locate file window");
            throw new DownloadFileException("Could not open the system file picker.", StatusCodes.Status500InternalServerError);
        }
        finally { Volatile.Write(ref picking, 0); }
    }

    static ProcessStartInfo StartInfo(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            const string script = """
                $ErrorActionPreference = 'Stop'
                [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
                Add-Type -AssemblyName System.Windows.Forms
                $picker = [Windows.Forms.OpenFileDialog]::new()
                $owner = [Windows.Forms.Form]::new()
                try {
                    $owner.TopMost = $true
                    $picker.Title = 'Locate downloaded file'
                    $picker.InitialDirectory = $env:DM_LOCATE_FOLDER
                    $picker.Filter = 'All files|*.*'
                    if ($picker.ShowDialog($owner) -eq [Windows.Forms.DialogResult]::OK) {
                        [Console]::Write($picker.FileName)
                    }
                } finally {
                    $picker.Dispose()
                    $owner.Dispose()
                }
                """;
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.System);
            var powershell = Path.Combine(windows, "WindowsPowerShell", "v1.0", "powershell.exe");
            var start = new ProcessStartInfo(powershell, ["-NoProfile", "-NonInteractive", "-STA", "-Command", script]);
            start.Environment["DM_LOCATE_FOLDER"] = folder;
            return start;
        }

        if (OperatingSystem.IsMacOS())
            return new ProcessStartInfo("/usr/bin/osascript", ["-e", "try", "-e",
                "return POSIX path of (choose file with prompt \"Locate downloaded file\")", "-e", "on error number -128", "-e", "end try"]);

        var yad = ToolLocator.Resolve("yad")
            ?? throw new DownloadFileException("Locate file requires yad. Install it with your package manager and try again.",
                StatusCodes.Status503ServiceUnavailable);
        var linux = new ProcessStartInfo(yad, ["--file-selection", "--title=Locate downloaded file"]);
        if (folder.Length > 0) linux.ArgumentList.Add("--filename=" + Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar);
        return linux;
    }
}
