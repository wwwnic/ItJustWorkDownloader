// Fake yt-dlp for tests (Seam B). See README.md for supported flags and output shapes.
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FakeYtDlp;

Console.OutputEncoding = new UTF8Encoding(false);
var stdout = Console.Out;
var stderr = Console.Error;

// Helper child (see FakeDownload.LingerAfterExitMs): holds the inherited stdout/stderr open, then exits.
if (args is ["--fake-linger", var lingerMs])
{
    Thread.Sleep(int.Parse(lingerMs));
    return 0;
}

var cli = Cli.Parse(args);

if (cli.Version)
{
    stdout.WriteLine("2099.01.01-fake");
    return 0;
}

if (cli.Url is null)
{
    stderr.WriteLine("ERROR: You must provide at least one URL.");
    return 2;
}

var dir = Environment.GetEnvironmentVariable(ScenarioStore.DirEnvVar);
FakeScenario? scenario = null;
if (!string.IsNullOrEmpty(dir))
{
    File.AppendAllText(ScenarioStore.CallsPath(dir, cli.Url), JsonSerializer.Serialize(args) + "\n");
    if (cli.Cookies is { } cookieFile)
        File.AppendAllText(ScenarioStore.CookiesPath(dir, cli.Url), File.Exists(cookieFile) ? File.ReadAllText(cookieFile) : "(missing)\n");
    var path = ScenarioStore.ScenarioPath(dir, cli.Url);
    if (File.Exists(path))
        scenario = JsonSerializer.Deserialize<FakeScenario>(File.ReadAllText(path), ScenarioStore.Json);
}
scenario ??= new FakeScenario();

if (cli.DumpJson && cli.Format is not null)
{
    // The App asking where the streams of the chosen Format are (info dict of that Format).
    if (scenario.ResolveFailure is { } failure) return Fail(failure);
    if (scenario.ResolveWarning is { } warning && !args.Contains("--no-warnings"))
    {
        stderr.WriteLine("WARNING: " + warning);
        stderr.Flush();
        if (scenario.AfterWarningDelayMs > 0) Thread.Sleep(scenario.AfterWarningDelayMs);
    }
    stdout.WriteLine(scenario.Resolved?.ToJsonString() ?? "{}");
    return 0;
}

if (cli.DumpJson)
{
    if (scenario.InfoDelayMs > 0) Thread.Sleep(scenario.InfoDelayMs);
    // Only yt-dlp's generic extractor knows this URL: without it there is no extractor at all.
    var noGeneric = cli.UseExtractors?.Split(',').Any(e => e.Trim() == "-generic") == true;
    if (noGeneric && (scenario.GenericOnly || (scenario.Info is null && !scenario.HasExtractor)))
        return Fail(new FakeFailure { Stderr = "ERROR: No suitable extractor found for URL {url}" });
    if (scenario.Info is null) return Fail(scenario.InfoFailure);
    stdout.WriteLine(scenario.Info.ToJsonString());
    return 0;
}

// ---- download mode ----
var dl = scenario.Download;
if (dl is null) return Fail(new FakeFailure { Stderr = "ERROR: no download scripted for {url}" });

var title = dl.Title ?? scenario.Info?["title"]?.GetValue<string>() ?? "Fake Video";
var info = new Dictionary<string, string?>
{
    ["title"] = title,
    ["id"] = dl.Id,
    ["ext"] = dl.Ext,
};
var finalPath = Template.Render(cli.Output ?? "%(title)s [%(id)s].%(ext)s", info);
info["filepath"] = Path.GetFullPath(finalPath);
var partPath = finalPath + ".part";
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(finalPath))!);

foreach (var p in cli.Prints.Where(p => p.Stage is "video" or "before_dl"))
    stdout.WriteLine(Template.Render(p.Template, info));

int steps = Math.Max(1, dl.ProgressSteps);
int streams = Math.Max(1, dl.Streams);
long lastStreamTotal = dl.TotalBytes;

// downloaded / total are per stream, like real yt-dlp.
void Progress(string status, long downloaded, long total)
{
    var fields = new Dictionary<string, string?>(info.Select(kv => KeyValuePair.Create("info." + kv.Key, kv.Value)))
    {
        ["progress.status"] = status,
        ["progress.downloaded_bytes"] = downloaded.ToString(),
        ["progress.total_bytes"] = dl.TotalKnown ? total.ToString() : null,
        // Real yt-dlp (2026.10.21): estimate is NA when the total is known; speed is a float, also on "finished".
        ["progress.total_bytes_estimate"] = dl.TotalKnown ? null : total.ToString(),
        ["progress.speed"] = dl.SpeedBytesPerSecond.ToString() + ".5",
        ["progress.eta"] = status == "downloading" ? "1" : null,
        ["progress.filename"] = partPath,
    };
    if (cli.ProgressTemplate is { } tpl)
        stdout.WriteLine(Template.Render(tpl, fields));
    else
        stdout.WriteLine($"[download] {100.0 * downloaded / Math.Max(1, total):0.0}% of {total}B");
    stdout.Flush();
}

// One .part holds all streams back to back; its length is where --continue resumes.
using (var part = new FileStream(partPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
{
    for (int s = 0; s < streams; s++)
    {
        long streamStart = dl.TotalBytes * s / streams, streamEnd = dl.TotalBytes * (s + 1) / streams;
        bool last = s == streams - 1;
        long from = part.Length;
        if (!last && from >= streamEnd) continue; // already fetched
        lastStreamTotal = streamEnd - streamStart;
        for (int i = 1; i <= steps; i++)
        {
            long target = from + (streamEnd - from) * i / steps;
            if (last && dl.End != FakeEnd.Success && i == steps) target = from + (streamEnd - from) * (steps - 1) / steps; // never complete
            long chunk = target - part.Length;
            if (chunk > 0) { part.Write(new byte[chunk]); part.Flush(); }
            Progress("downloading", part.Length - streamStart, lastStreamTotal);
            Thread.Sleep(dl.StepDelayMs);
        }
        if (!last) Progress("finished", lastStreamTotal, lastStreamTotal);
    }
}

switch (dl.End)
{
    case FakeEnd.Failure:
        return Fail(dl.Failure);
    case FakeEnd.Hang:
        Thread.Sleep(Timeout.Infinite);
        return 0;
}

Progress("finished", lastStreamTotal, lastStreamTotal);
File.Move(partPath, finalPath, overwrite: true);
if (dl.ContentFrom is { } content) File.Copy(content, finalPath, overwrite: true);
foreach (var p in cli.Prints.Where(p => p.Stage is "post_process" or "after_move" or "after_video"))
    stdout.WriteLine(Template.Render(p.Template, info));
stdout.Flush();
if (dl.LingerAfterExitMs > 0)
    // Not redirected → the child inherits our stdout/stderr, so they stay open after we exit.
    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!)
    {
        UseShellExecute = false,
        ArgumentList = { "--fake-linger", dl.LingerAfterExitMs.ToString() },
    })!.Dispose();
return 0;

int Fail(FakeFailure f)
{
    stderr.WriteLine(f.Stderr.Replace("{url}", cli.Url));
    return f.ExitCode;
}

sealed record PrintSpec(string Stage, string Template);

sealed class Cli
{
    static readonly HashSet<string> WithValue = new(StringComparer.Ordinal)
    {
        "-o", "--output", "-f", "--format", "--progress-template", "--print", "-O",
        "--ffmpeg-location", "-P", "--paths", "--encoding", "-N", "--concurrent-fragments",
        "--referer", "--user-agent", "--add-headers", "--cookies", "--plugin-dirs", "--use-extractors",
        "--retries", "--fragment-retries", "--extractor-retries",
    };
    static readonly HashSet<string> Stages = new(StringComparer.Ordinal)
    {
        "video", "pre_process", "after_filter", "before_dl", "post_process", "after_move", "after_video", "playlist",
    };

    public bool Version, DumpJson;
    public string? Url, Output, Format, ProgressTemplate, FfmpegLocation, Cookies, UseExtractors;
    public List<PrintSpec> Prints = [];

    public static Cli Parse(string[] args)
    {
        var c = new Cli();
        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a == "--version") { c.Version = true; continue; }
            if (a is "-J" or "--dump-single-json") { c.DumpJson = true; continue; }
            if (WithValue.Contains(a) && i + 1 < args.Length)
            {
                var v = args[++i];
                switch (a)
                {
                    case "-o" or "--output": c.Output = v; break;
                    case "-f" or "--format": c.Format = v; break;
                    case "--ffmpeg-location": c.FfmpegLocation = v; break;
                    case "--cookies": c.Cookies = v; break;
                    case "--use-extractors": c.UseExtractors = v; break;
                    case "--progress-template":
                        // [TYPES:]TEMPLATE — only the download type is emitted by the fake.
                        if (v.StartsWith("download:", StringComparison.Ordinal)) c.ProgressTemplate = v["download:".Length..];
                        else if (!Regex.IsMatch(v, @"^[a-z_\-]+:")) c.ProgressTemplate = v;
                        break;
                    case "--print" or "-O":
                        var colon = v.IndexOf(':');
                        var spec = colon > 0 && Stages.Contains(v[..colon])
                            ? new PrintSpec(v[..colon], v[(colon + 1)..])
                            : new PrintSpec("video", v);
                        // A bare field name means %(field)s, like real yt-dlp.
                        if (Regex.IsMatch(spec.Template, @"^[\w.]+$")) spec = spec with { Template = $"%({spec.Template})s" };
                        c.Prints.Add(spec);
                        break;
                }
                continue;
            }
            if (a.StartsWith('-')) continue; // boolean flag we don't care about
            c.Url = a;
        }
        return c;
    }
}

static class Template
{
    static readonly Regex Field = new(@"%%|%\((?<k>[^)]+)\)(?<f>[sd])", RegexOptions.Compiled);

    /// <summary>yt-dlp output-template subset: %(field)s / %(field)d, missing → "NA", %% → %.</summary>
    public static string Render(string template, IReadOnlyDictionary<string, string?> fields) =>
        Field.Replace(template, m => m.Value == "%%" ? "%"
            : fields.TryGetValue(m.Groups["k"].Value, out var v) && v is not null ? v : "NA");
}
