namespace DownloadManager.App.Downloads;

/// <summary>
/// Duplicate key of the "already downloaded" check: the address a Download was asked for (video: page URL,
/// else media URL; File Download: the link Chrome started from, else its URL), trimmed, fragment (#...) dropped.
/// Otherwise exact (case-sensitive).
/// </summary>
public static class HistoryKey
{
    public static string? For(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var s = url.Trim();
        var hash = s.IndexOf('#');
        return hash < 0 ? s : s[..hash];
    }

    /// <summary>Key of an existing row (rows from before the Download History: File Downloads by their URL).</summary>
    public static string? Of(Download d) => For(d.Kind == DownloadKind.File ? d.MediaUrl : d.SourceUrl);
}
