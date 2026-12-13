namespace DownloadManager.App.Downloads;

/// <summary>
/// Duplicate key of the "already downloaded" check: the address a Download was asked for (video: page URL,
/// else media URL; File Download: the link Chrome started from, else its URL), trimmed, fragment (#...) dropped.
/// Otherwise exact (case-sensitive). Kept on the row (column duplicate_key), so deleting the row forgets it.
/// </summary>
public static class DuplicateKey
{
    public static string? For(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var s = url.Trim();
        var hash = s.IndexOf('#');
        return hash < 0 ? s : s[..hash];
    }

    /// <summary>
    /// Key of an existing row that has none stored (rows from before the check). File Downloads by their URL: the
    /// link wasn't stored then, so the "already downloaded" check also looks up a new file's URL (see CreateFile).
    /// </summary>
    public static string? Of(Download d) => For(d.Kind == DownloadKind.File ? d.MediaUrl : d.SourceUrl);
}
