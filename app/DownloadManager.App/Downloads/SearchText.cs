using System.Globalization;
using System.Text;

namespace DownloadManager.App.Downloads;

/// <summary>
/// The Search's text rules: one normalising function for what is stored (<c>search_text</c>) and for what the user
/// types, so "Épisode" finds "episode" and "Show S01" finds "Show.Name.S01E02.mkv".
/// </summary>
public static class SearchText
{
    /// <summary>Most words of a search that are used; the rest are ignored.</summary>
    public const int MaxWords = 10;

    /// <summary>
    /// Lower case, accents removed (œ → oe, æ → ae, ß → ss), every character that isn't a letter or digit
    /// turned into a space, spaces collapsed. Null or blank → "".
    /// </summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new StringBuilder(text.Length);
        var space = true; // no leading space
        void Add(string s)
        {
            sb.Append(s);
            space = false;
        }
        foreach (var ch in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark) continue;
            var c = char.ToLowerInvariant(ch);
            switch (c)
            {
                case 'œ': Add("oe"); continue;
                case 'æ': Add("ae"); continue;
                case 'ß': Add("ss"); continue;
                case 'ø': Add("o"); continue;
                case 'đ': Add("d"); continue;
                case 'ł': Add("l"); continue;
            }
            if (char.IsLetterOrDigit(c)) Add(c.ToString());
            else if (!space)
            {
                sb.Append(' ');
                space = true;
            }
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>The words of a search (normalised, no repeats, at most <see cref="MaxWords"/>).</summary>
    public static IReadOnlyList<string> Words(string? query) =>
        Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct().Take(MaxWords).ToList();

    /// <summary>What the Search looks at for one Download: its title, file name and site, normalised.</summary>
    public static string Of(Download d) =>
        Normalize(string.Join(' ', d.Title, FileName(d), SiteOf(d)));

    static string? FileName(Download d)
    {
        var path = d.FilePath ?? d.OutputStem;
        return string.IsNullOrEmpty(path) ? null : Path.GetFileName(path);
    }

    /// <summary>
    /// The Download's site: the host of its watch page, else its page URL, else its media URL, else its referrer; lower case, without a
    /// leading "www.". Null when none of them is an http(s) address.
    /// </summary>
    public static string? SiteOf(Download d)
    {
        foreach (var url in new[] { d.WatchPageUrl, d.PageUrl, d.MediaUrl, d.Referrer })
            if (Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.Host.Length > 0)
                return Host(u.Host);
        return null;
    }

    /// <summary>A host as the Site filter knows it: lower case, no trailing dot, no leading "www.".</summary>
    public static string Host(string host)
    {
        host = host.Trim().ToLowerInvariant().TrimEnd('.');
        return host.StartsWith("www.", StringComparison.Ordinal) && host.Length > 4 ? host[4..] : host;
    }

    /// <summary>Characters of the search text a by-name position keeps (cursors stay short in any address).</summary>
    public const int NameKeyLength = 200;

    /// <summary>The by-name sort key: the start of the search text (SQL: substr(search_text, 1, 200)).</summary>
    public static string NameKey(string searchText)
    {
        var runes = 0;
        var end = 0;
        foreach (var r in searchText.EnumerateRunes()) // SQLite counts characters, not UTF-16 units
        {
            if (runes++ == NameKeyLength) break;
            end += r.Utf16SequenceLength;
        }
        return searchText[..end];
    }
}

/// <summary>Search and quick filters, shared by every Download List view query. Null / empty parts filter nothing.</summary>
public sealed record ListFilter(
    string? Query = null, IReadOnlyList<DownloadState>? States = null, string? Site = null, DateTimeOffset? Since = null,
    bool ByName = false, long? Location = null, bool? Watched = null, bool InProgress = false)
{
    // Omitted means All downloads. SQLite assigns only positive Collection IDs.
    public const long Uncategorized = 0;
    public static readonly ListFilter None = new();

    /// <summary>Downloading and Waiting: the Running block, always on top and never paged.</summary>
    public static readonly DownloadState[] RunningStates = [DownloadState.Downloading, DownloadState.Waiting];

    /// <summary>Paused, Done and Failed: the paged part of the list.</summary>
    public static readonly DownloadState[] ListedStates = [DownloadState.Paused, DownloadState.Done, DownloadState.Failed];

    /// <summary>The states this filter lets through among <paramref name="among"/>.</summary>
    public IReadOnlyList<DownloadState> StatesAmong(IReadOnlyList<DownloadState> among) =>
        States is { Count: > 0 } s ? among.Where(s.Contains).ToList() : among;
}

/// <summary>
/// Keyset paging position: a row's creation stamp and id (newest first), or "n:" and its search text and id (by name).
/// Opaque to the page (base64url of "stamp|id").
/// </summary>
public sealed record ListCursor(string Stamp, long Id)
{
    const string NamePrefix = "n:";

    public static ListCursor ForName(string searchText, long id) => new(NamePrefix + searchText, id);

    /// <summary>A position in the list by name (else newest first).</summary>
    public bool ByName => Stamp.StartsWith(NamePrefix, StringComparison.Ordinal);

    /// <summary>The value compared in SQL: creation stamp, or search text.</summary>
    public string Key => ByName ? Stamp[NamePrefix.Length..] : Stamp;

    public string Encode() =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Stamp}|{Id}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static bool TryDecode(string? text, out ListCursor? cursor)
    {
        cursor = null;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 4000) return false;
        try
        {
            var b64 = text.Replace('-', '+').Replace('_', '/');
            b64 += new string('=', (4 - b64.Length % 4) % 4);
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(b64)).Split('|');
            if (parts.Length != 2 || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                return false;
            if (!parts[0].StartsWith(NamePrefix, StringComparison.Ordinal)
                && !DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _))
                return false;
            cursor = new ListCursor(parts[0], id);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

/// <summary>A page of the Download List: rows, and where the next page starts (null at the end).</summary>
/// <summary>A page of rows; Next: where the following page starts (null at the end); Last: the last row's position.</summary>
public sealed record ListPage(IReadOnlyList<Download> Items, ListCursor? Next, ListCursor? Last = null);
