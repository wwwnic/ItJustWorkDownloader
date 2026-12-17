using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace FakeYtDlp;

// Shared with the test project (linked source). Tests build these, the fake reads them.
// Add new knobs here as data; keep the fake's flow in Program.cs generic.

/// <summary>What the fake does for one URL.</summary>
public sealed class FakeScenario
{
    /// <summary>
    /// yt-dlp info dict printed for <c>-J</c> (title, formats[...] etc., real yt-dlp field names).
    /// Null → <c>-J</c> fails with <see cref="InfoFailure"/>.
    /// </summary>
    public JsonObject? Info { get; set; }

    /// <summary>
    /// Info dict printed for <c>-J -f FORMAT</c> (the chosen Format's streams: requested_formats or url/protocol).
    /// Null → valid metadata without a direct stream, so the App lets yt-dlp download the Format.
    /// </summary>
    public JsonObject? Resolved { get; set; }
    public FakeFailure? ResolveFailure { get; set; }
    public string? ResolveWarning { get; set; }
    public int AfterWarningDelayMs { get; set; }

    /// <summary>
    /// Only yt-dlp's generic extractor handles this URL (a web page with a plain video, a media URL): with
    /// <c>--use-extractors default,-generic</c> the listing fails with "No suitable extractor found".
    /// </summary>
    public bool GenericOnly { get; set; }

    /// <summary>
    /// A real extractor matches this URL even with generic excluded: when <see cref="Info"/> is null the listing fails with
    /// <see cref="InfoFailure"/> (a private video, a rate limit) instead of "No suitable extractor found".
    /// </summary>
    public bool HasExtractor { get; set; }

    /// <summary>Milliseconds the listing (<c>-J</c> without <c>-f</c>) takes before it answers.</summary>
    public int InfoDelayMs { get; set; }

    /// <summary>How <c>-J</c> fails when <see cref="Info"/> is null.</summary>
    public FakeFailure InfoFailure { get; set; } = new();

    /// <summary>Download behaviour. Null → download fails with a generic error.</summary>
    public FakeDownload? Download { get; set; }
}

public sealed class FakeFailure
{
    /// <summary>Written to stderr. <c>{url}</c> is replaced by the URL.</summary>
    public string Stderr { get; set; } = "ERROR: Unsupported URL: {url}";
    public int ExitCode { get; set; } = 1;
}

public enum FakeEnd
{
    /// <summary>Rename .part to the final file, run --print after_move, exit 0.</summary>
    Success,
    /// <summary>Write <see cref="FakeDownload.Failure"/> to stderr and exit non-zero (keeps .part).</summary>
    Failure,
    /// <summary>Sleep forever after the progress steps (until killed). Keeps .part.</summary>
    Hang,
}

public sealed class FakeDownload
{
    /// <summary>%(title)s. Null → Info.title, else "Fake Video".</summary>
    public string? Title { get; set; }
    public string Id { get; set; } = "fakeid";
    public string Ext { get; set; } = "mp4";

    /// <summary>Final file size. Also %(progress.total_bytes)s unless <see cref="TotalKnown"/> is false.</summary>
    public long TotalBytes { get; set; } = 1000;
    /// <summary>False → total_bytes is NA and total_bytes_estimate is used instead.</summary>
    public bool TotalKnown { get; set; } = true;

    /// <summary>Number of "downloading" progress lines.</summary>
    public int ProgressSteps { get; set; } = 4;
    public int StepDelayMs { get; set; } = 10;
    public long SpeedBytesPerSecond { get; set; } = 500_000;

    public FakeEnd End { get; set; } = FakeEnd.Success;
    public FakeFailure Failure { get; set; } = new() { Stderr = "ERROR: fake download failure" };

    /// <summary>
    /// Streams fetched one after another (real yt-dlp for "video+audio" Formats): each gets its own
    /// ProgressSteps run ending in "finished", sized TotalBytes / Streams. End applies to the last one.
    /// </summary>
    public int Streams { get; set; } = 1;

    /// <summary>
    /// On success: exit 0 at once, but a helper child keeps stdout/stderr open this long (like a lingering
    /// ffmpeg). The Engine sees the clean exit before the output ends. 0 = off.
    /// </summary>
    public int LingerAfterExitMs { get; set; }

    /// <summary>On success: the final file gets this file's bytes (e.g. a real MPEG-TS) instead of zeros. Null = zeros.</summary>
    public string? ContentFrom { get; set; }
}

public static class ScenarioStore
{
    /// <summary>Env var: directory holding scenario files. Set once per test run, constant.</summary>
    public const string DirEnvVar = "FAKE_YTDLP_SCENARIOS";

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Key(string url) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..32].ToLowerInvariant();

    public static string ScenarioPath(string dir, string url) => Path.Combine(dir, Key(url) + ".json");

    /// <summary>One JSON array of argv per line, appended on every call for that URL.</summary>
    public static string CallsPath(string dir, string url) => Path.Combine(dir, Key(url) + ".calls.jsonl");

    /// <summary>Contents of the --cookies file of each call for that URL, appended (the App deletes the file afterwards).</summary>
    public static string CookiesPath(string dir, string url) => Path.Combine(dir, Key(url) + ".cookies.txt");
}
