using System.Text;
using System.Text.RegularExpressions;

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
    public static string Sanitise(string? title) => Sanitise(title, MaxLength);

    internal static string RenameWithExtension(string? name, string currentPath)
    {
        var stem = name?.Trim();
        if (string.IsNullOrEmpty(stem) || stem.EndsWith('.') || stem.Any(ch => char.IsControl(ch) || Invalid.Contains(ch))
            || Reserved.Contains(stem.Split('.')[0].TrimEnd()))
            throw new DownloadFileException("Enter a valid file name without a folder.", StatusCodes.Status400BadRequest);

        var fileName = Path.GetFileName(currentPath);
        var dot = fileName.LastIndexOf('.');
        return stem + (dot > 0 ? fileName[dot..] : "");
    }

    static string Sanitise(string? title, int maxLength)
    {
        var sb = new StringBuilder();
        foreach (var ch in title ?? "")
            sb.Append(char.IsControl(ch) || Invalid.Contains(ch) ? '_' : ch);
        var name = sb.ToString().Trim();
        if (name.Length > maxLength) name = name[..maxLength];
        name = name.TrimEnd('.', ' ').TrimStart(' ');
        if (name.Length == 0) name = Fallback;
        if (Reserved.Contains(name) || Reserved.Contains(name.Split('.')[0])) name = "_" + name;
        return name;
    }

    /// <summary>
    /// Full path without extension for <paramref name="title"/> in <paramref name="folder"/>:
    /// "T", else "T (1)", "T (2)"... A stem is taken when any file "stem.*" or the folder "stem.parts" exists (final file, .part,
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

    /// <summary>
    /// File Download: full target path for <paramref name="fileName"/> in <paramref name="folder"/>:
    /// "name.ext", else "name (1).ext", "name (2).ext"... Taken when the file, its partial files, or another
    /// Download's reservation (<paramref name="takenElsewhere"/>) has that path.
    /// </summary>
    public static string FreeFilePath(string folder, string? fileName, Func<string, bool> takenElsewhere)
    {
        // Extension first, so cutting a long name keeps it.
        var raw = (fileName ?? "").Trim();
        if (raw.Length == 0) raw = "download";
        var ext = Path.GetExtension(raw);
        if (ext.Length is < 2 or > 12 || ext.Any(ch => ch == ' ' || char.IsControl(ch) || Invalid.Contains(ch))) ext = "";
        var rawBare = raw[..^ext.Length];
        if (rawBare.Trim().Length == 0) (rawBare, ext) = (raw, ""); // ".bashrc"
        var bare = Sanitise(rawBare, MaxLength - ext.Length);
        for (int n = 0; ; n++)
        {
            var path = Path.Combine(folder, n == 0 ? bare + ext : $"{bare} ({n}){ext}");
            if (!File.Exists(path)
                && !(Directory.Exists(folder) && Directory.EnumerateFiles(folder, Path.GetFileName(path) + ".*").Any())
                && !takenElsewhere(path))
                return path;
        }
    }

    /// <summary>
    /// After "stem.": what yt-dlp writes for one Download: final "ext", "part", "f&lt;format&gt;.ext" (one
    /// stream; format = digits or a token of this Download's Format id, or any format name when the id is a selector
    /// such as "bv*+ba/b": yt-dlp names the files after the format it chose), "temp.ext" (merge), each
    /// optionally + ".part", ".part-FragN[.part]" or ".ytdl".
    /// </summary>
    static Regex OwnSuffix(string formatId)
    {
        var tokens = formatId.Split(['+', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var formats = tokens.Select(Regex.Escape).Prepend(@"\d+");
        if (IsSelector(formatId, tokens)) formats = formats.Append(@"[\w-]+");
        return new Regex(
            $@"^(?:f(?:{string.Join("|", formats)})\.)?(?:temp\.)?[A-Za-z0-9]{{1,5}}(?:\.part(?:-Frag\d+(?:\.part)?)?|\.ytdl)?$",
            RegexOptions.CultureInvariant);
    }

    static readonly HashSet<string> SelectorWords = ["b", "ba", "bv", "w", "wa", "wv", "best", "bestaudio", "bestvideo", "worst"];

    /// <summary>A yt-dlp format selector (Quick Formats ids, e.g. "bv*[height=720]+ba/b[height=720]"), not concrete ids.</summary>
    static bool IsSelector(string formatId, string[] tokens) =>
        formatId.IndexOfAny(['*', '[', ']', '=', '<', '>']) >= 0 || tokens.Any(SelectorWords.Contains);

    static StringComparison PathCase => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// Files on disk belonging to the Download with <paramref name="stem"/>: its final file plus partials
    /// ("stem." + <see cref="OwnSuffix"/>). Skips anything another Download's longer stem claims
    /// (e.g. "Clip.v2.mp4" when deleting "Clip") and every file in <paramref name="notOurs"/>
    /// (File Downloads' files, e.g. "Clip.zip").
    /// </summary>
    public static IReadOnlyList<string> FilesOf(string stem, string formatId, string? filePath, IEnumerable<string> otherStems,
        IEnumerable<string>? notOurs = null)
    {
        var excluded = new HashSet<string>(notOurs ?? [], StringComparer.FromComparison(PathCase));
        var ownSuffix = OwnSuffix(formatId);
        var folder = Path.GetDirectoryName(stem)!;
        var name = Path.GetFileName(stem);
        var others = otherStems
            .Where(o => string.Equals(Path.GetDirectoryName(o), folder, PathCase))
            .Select(o => Path.GetFileName(o) + ".")
            .Where(o => o.Length > name.Length + 1)
            .ToList();
        var files = new List<string>();
        if (Directory.Exists(folder))
            foreach (var f in Directory.EnumerateFiles(folder, name + ".*"))
            {
                var file = Path.GetFileName(f);
                if (!file.StartsWith(name + ".", PathCase)) continue;
                if (!ownSuffix.IsMatch(file[(name.Length + 1)..])) continue;
                if (others.Any(o => file.StartsWith(o, PathCase))) continue;
                if (excluded.Contains(f)) continue;
                files.Add(f);
            }
        if (filePath is not null && File.Exists(filePath) && !files.Contains(filePath, StringComparer.FromComparison(PathCase)))
            files.Add(filePath);
        return files;
    }

    static bool ExistsOnDisk(string folder, string name) =>
        Directory.Exists(folder) &&
        (File.Exists(Path.Combine(folder, name)) || Directory.Exists(Path.Combine(folder, name + ".parts")) ||
         Directory.EnumerateFiles(folder, name + ".*").Any(f => Path.GetFileName(f).StartsWith(name + ".", StringComparison.OrdinalIgnoreCase)));
}
