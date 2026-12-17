using System.Text.RegularExpressions;

namespace DownloadManager.App.Engine;

/// <summary>Keep the item's terminal error separate from restrictions on any request the tool made.</summary>
internal sealed partial class ToolDiagnostics(TimeProvider clock)
{
    int? lastCode, terminalCode;
    bool awaitingHeader, currentUndated429, earlierUndated429;

    public int? StatusCode => terminalCode is 403 or 404 ? terminalCode : RateLimited ? 429 : lastCode;
    public bool RateLimited { get; private set; }
    public bool Restricted => RateLimited || Stop || Until.HasValue;
    public bool Stop { get; private set; }
    public bool Undated429 => earlierUndated429 || currentUndated429;
    public DateTimeOffset? Until { get; private set; }

    public void Add(string line)
    {
        line = QueryString().Replace(line, "$1").TrimStart();
        Stop |= SitePolicy.IsStopInstruction(line);
        var error = line.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase);
        var match = HttpError().Match(line);
        if (!match.Success)
        {
            if (awaitingHeader && line.StartsWith("Retry-After:", StringComparison.OrdinalIgnoreCase))
                ReadDelay(line);
            else
                awaitingHeader = false;
            return;
        }

        while (match.Success)
        {
            // A later refusal's header can never release a previous undated 429.
            earlierUndated429 |= currentUndated429;
            lastCode = int.Parse(match.Groups["code"].Value);
            if (error) terminalCode = lastCode;
            currentUndated429 = lastCode == 429;
            RateLimited |= currentUndated429;
            awaitingHeader = true;
            var next = match.NextMatch();
            var end = next.Success ? next.Index : line.Length;
            ReadDelay(line[(match.Index + match.Length)..end]);
            match = next;
        }
    }

    void ReadDelay(string text)
    {
        var header = RetryAfter().Match(text);
        if (!header.Success) return;
        var value = header.Groups[1].Value.TrimEnd(' ', '\t', ')', ']', ';', ',');
        if (SitePolicy.Deadline(clock, value) is not { } until) return;
        currentUndated429 = false;
        if (Until is null || until > Until) Until = until;
    }

    internal static bool HasHttpError(string text) => HttpError().IsMatch(QueryString().Replace(text, "$1"));

    [GeneratedRegex(@"\bHTTP(?:/\d(?:\.\d)?)?(?: Error| status(?: code)?)?[: ]+\b(?<code>[45][0-9]{2})\b|\b(?<code>403|404|429) (?:Forbidden|Not Found|Too Many Requests)\b", RegexOptions.IgnoreCase)]
    private static partial Regex HttpError();
    [GeneratedRegex(@"\bRetry-After:\s*([^\r\n]+)", RegexOptions.IgnoreCase)]
    private static partial Regex RetryAfter();
    [GeneratedRegex(@"(https?://[^\s?]+)\?[^\s]+", RegexOptions.IgnoreCase)]
    private static partial Regex QueryString();
}
