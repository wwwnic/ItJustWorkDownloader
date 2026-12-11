using System.Text;

namespace DownloadManager.App.Downloads;

/// <summary>Turns a title into a file name safe on Windows and Linux, and picks a free one.</summary>
public static class FileNames
{
    const int MaxLength = 150;
    const string Fallback = "video";

    // Explicit set: Path.GetInvalidFileNameChars() is only '/' and NUL on Linux.
    static readonly HashSet<char> Invalid = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>Invalid / control characters → '_', trimmed, no trailing dots, no reserved device names.</summary>
    public static string Sanitise(string? title)
    {
        var sb = new StringBuilder();
        foreach (var ch in title ?? "")
            sb.Append(char.IsControl(ch) || Invalid.Contains(ch) ? '_' : ch);
        var name = sb.ToString().Trim();
        if (name.Length > MaxLength) name = name[..MaxLength];
        name = name.TrimEnd('.', ' ').TrimStart(' ');
        if (name.Length == 0) name = Fallback;
        if (Reserved.Contains(name) || Reserved.Contains(name.Split('.')[0])) name = "_" + name;
        return name;
    }

    /// <summary>
    /// Full path without extension for <paramref name="title"/> in <paramref name="folder"/>:
    /// "T", else "T (1)", "T (2)"... A stem is taken when any file "stem.*" exists (final file, .part,
    /// .fNNN.ext partials) or <paramref name="takenElsewhere"/> says another Download reserved it.
    /// </summary>
    public static string FreeStem(string folder, string? title, Func<string, bool> takenElsewhere)
    {
        var name = Sanitise(title);
        for (int n = 0; ; n++)
        {
            var stem = Path.Combine(folder, n == 0 ? name : $"{name} ({n})");
            if (!ExistsOnDisk(folder, Path.GetFileName(stem)) && !takenElsewhere(stem)) return stem;
        }
    }

    static bool ExistsOnDisk(string folder, string name) =>
        Directory.Exists(folder) &&
        (File.Exists(Path.Combine(folder, name)) ||
         Directory.EnumerateFiles(folder, name + ".*").Any(f => Path.GetFileName(f).StartsWith(name + ".", StringComparison.OrdinalIgnoreCase)));
}
