namespace DownloadManager.App.Engine;

/// <summary>Turns a tool setting (path, or bare name on PATH) into an existing file path.</summary>
public static class ToolLocator
{
    /// <returns>Full path of the executable, or null if it can't be found.</returns>
    public static string? Resolve(string pathOrName)
    {
        if (string.IsNullOrWhiteSpace(pathOrName)) return null;

        bool hasDir = pathOrName.Contains('/') || pathOrName.Contains('\\') || Path.IsPathRooted(pathOrName);
        if (hasDir) return FirstExisting(Path.GetFullPath(pathOrName));

        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var dir in dirs)
        {
            string candidate;
            try { candidate = Path.Combine(dir.Trim('"'), pathOrName); }
            catch (ArgumentException) { continue; }
            if (FirstExisting(candidate) is { } found) return found;
        }
        return null;
    }

    static string? FirstExisting(string path)
    {
        if (File.Exists(path)) return path;
        if (OperatingSystem.IsWindows() && !Path.HasExtension(path))
        {
            var exts = (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT;.COM")
                .Split(';', StringSplitOptions.RemoveEmptyEntries);
            foreach (var ext in exts)
                if (File.Exists(path + ext)) return path + ext;
        }
        return null;
    }
}
