namespace DownloadManager.App.Engine;

public sealed partial class YtDlpEngine
{
    /// <summary>Containers that many players handle poorly (seeking, recognition): remuxed after the download.</summary>
    static readonly HashSet<string> RemuxedExtensions = new(StringComparer.OrdinalIgnoreCase) { ".ts", ".m2ts", ".mts", ".flv", ".f4v" };

    /// <summary>Target containers, in order: MP4, then MKV (holds any codec).</summary>
    static readonly (string Ext, string Muxer, string[] Extra)[] RemuxTargets =
    [
        (".mp4", "mp4", ["-movflags", "+faststart"]),
        (".mkv", "matroska", []),
    ];

    /// <summary>
    /// MPEG-TS / FLV result → the same streams in "stem.mp4", else "stem.mkv" (stream copy, no re-encoding); the
    /// source is deleted once the new file is complete. Any other file, or both remuxes failing (e.g. ffmpeg can't
    /// run, or a pause or App stop cuts it short), → <paramref name="file"/> unchanged: a finished download is never lost.
    /// </summary>
    async Task<string> RemuxToPlayableAsync(string file, CancellationToken ct)
    {
        if (!RemuxedExtensions.Contains(Path.GetExtension(file))) return file;
        var stem = Path.Combine(Path.GetDirectoryName(file)!, Path.GetFileNameWithoutExtension(file));
        foreach (var (ext, muxer, extra) in RemuxTargets)
        {
            var target = stem + ext;
            var part = target + ".part";
            try
            {
                var r = await ProcessRunner.RunAsync(FfmpegExecutable,
                    ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-i", file,
                     "-map", "0:v?", "-map", "0:a?", "-c", "copy", .. extra, "-f", muxer, part], null, ct);
                if (r.ExitCode == 0 && File.Exists(part) && new FileInfo(part).Length > 0)
                {
                    File.Move(part, target, overwrite: true);
                    TryDelete(file);
                    return target;
                }
            }
            // Pause or App stop during the remux: the download itself is complete, and resuming it would need the
            // media URL again (hosting sites' links expire). Keep the original file; the Download ends Done.
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return file; }
            catch (EngineException) { /* ffmpeg can't run: keep the original */ }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally { TryDelete(part); }
        }
        return file;
    }

    /// <summary>ffmpeg executable: the setting may also name the folder holding it (as --ffmpeg-location allows).</summary>
    string FfmpegExecutable => Directory.Exists(Ffmpeg)
        ? Path.Combine(Ffmpeg, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg")
        : Ffmpeg;

    static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
