namespace DownloadManager.App.Downloads;

internal sealed class DownloadFileException(string message, int status = StatusCodes.Status409Conflict) : Exception(message)
{
    public int Status { get; } = status;
}

public sealed partial class DownloadScheduler
{
    static readonly StringComparison FilePathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    readonly Dictionary<long, (IReadOnlyList<string> Files, string? PartsDir)> deletingFiles = new();

    internal Download? RenameFile(long id, string? expectedPath, string? name)
    {
        lock (gate)
        {
            if (store.Get(id) is not { } d) return null;
            RequireCurrentFile(d, expectedPath);
            if (d.FilePath is not { } source || !File.Exists(source))
                throw new DownloadFileException("The file is missing. Use Locate file to find it.");

            var target = Path.Combine(Path.GetDirectoryName(source)!, FileNames.RenameWithExtension(name, source));
            if (source == target) return Decorate(d, null);
            RequireUnclaimedPath(id, target);
            if (!string.Equals(source, target, FilePathComparison) && (File.Exists(target) || Directory.Exists(target)))
                throw new DownloadFileException("A file or folder already has that name.");

            try { File.Move(source, target); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log.LogWarning(e, "Could not rename download {Id}", id);
                throw new DownloadFileException("Could not rename the file. Check that the name is free and the file is writable.");
            }
            try { SaveFilePath(d, target); }
            catch
            {
                try { File.Move(target, source); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    log.LogError(e, "Could not restore {Source} after changing it to {Target}", source, target);
                    throw new DownloadFileException("The file was renamed, but the app could not save the change. Use Locate file to reconnect it.",
                        StatusCodes.Status500InternalServerError);
                }
                throw;
            }
            return Decorate(d, null);
        }
    }

    internal async Task<Download?> LocateFileAsync(long id, string? expectedPath, IDownloadFilePicker picker, CancellationToken ct)
    {
        var before = store.Get(id);
        if (before is null) throw new DownloadFileException($"No Download {id}", StatusCodes.Status404NotFound);
        RequireMissingFile(before, expectedPath);
        var folder = Path.GetDirectoryName(before.FilePath) ?? settings.DownloadFolder;
        var selected = await picker.PickAsync(folder, ct);
        if (selected is null) return null;
        lock (gate)
        {
            if (store.Get(id) is not { } d)
                throw new DownloadFileException($"No Download {id}", StatusCodes.Status404NotFound);
            RequireMissingFile(d, expectedPath);
            if (!Path.IsPathFullyQualified(selected) || !File.Exists(selected))
                throw new DownloadFileException("The selected file could not be found.");
            var path = Path.GetFullPath(selected);
            RequireUnclaimedPath(id, path);
            SaveFilePath(d, path);
            return Decorate(d, null);
        }
    }

    static void RequireCurrentFile(Download d, string? expectedPath)
    {
        if (d.State != DownloadState.Done)
            throw new DownloadFileException("This action is available for completed downloads.");
        if (!string.Equals(d.FilePath, expectedPath, StringComparison.Ordinal))
            throw new DownloadFileException("The saved file changed. Open the action again.");
    }

    static void RequireMissingFile(Download d, string? expectedPath)
    {
        RequireCurrentFile(d, expectedPath);
        if (File.Exists(d.FilePath))
            throw new DownloadFileException("The app can still find the file at its saved path.");
    }

    void RequireUnclaimedPath(long id, string path)
    {
        if (deletingFiles.Values.Any(d => d.Files.Contains(path, StringComparer.FromComparison(FilePathComparison))
            || (d.PartsDir is { } dir && IsInside(path, dir))))
            throw new DownloadFileException("That file is still being removed. Try again in a moment.");
        foreach (var other in store.Stems())
        {
            if (other.Kind == DownloadKind.Video && other.OutputStem.Length > 0
                && IsInside(path, Engine.StreamEngine.PartsDir(other.OutputStem)))
                throw new DownloadFileException("Choose a file outside the app’s stream work folders.");
            if (other.Id == id) continue;
            if (string.Equals(path, other.FilePath, FilePathComparison)
                || other.OutputStem.Length > 0 && (other.Kind == DownloadKind.Video
                    ? !other.Done && path.StartsWith(other.OutputStem + ".", FilePathComparison)
                        && string.Equals(Path.GetDirectoryName(path), Path.GetDirectoryName(other.OutputStem), FilePathComparison)
                    : FileDownloadPaths(other.OutputStem, other.FilePath).Contains(path, StringComparer.FromComparison(FilePathComparison))))
                throw new DownloadFileException("Another download already uses that file name.");
        }
    }

    static bool IsInside(string path, string folder) =>
        path.StartsWith(folder + Path.DirectorySeparatorChar, FilePathComparison);

    void SaveFilePath(Download d, string path)
    {
        d.FilePath = path;
        d.FileReassigned = true;
        // Keep a stream's work folder discoverable after restart, even though its final file changed.
        if (d.Kind == DownloadKind.File || !Directory.Exists(Engine.StreamEngine.PartsDir(d.OutputStem)))
            d.OutputStem = "";
        if (d.Kind == DownloadKind.File) d.Title = Path.GetFileName(path);
        store.Update(d);
    }
}
