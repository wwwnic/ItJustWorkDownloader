using System.Diagnostics;
using System.Text.Json.Nodes;
using DownloadManager.App.Engine;
using DownloadManager.Tests.Support;
using FakeYtDlp;

namespace DownloadManager.Tests;

/// <summary>
/// Checks the fake yt-dlp itself (Seam B), driven with the flags the Engine uses
/// (see app/FakeYtDlp/README.md), so later tickets can trust it.
/// </summary>
public class FakeYtDlpTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "dm-tests", "fake-" + Guid.NewGuid().ToString("N"));

    public FakeYtDlpTests() => Directory.CreateDirectory(dir);
    public void Dispose() { try { Directory.Delete(dir, true); } catch { } }

    const string ProgressTemplate =
        "download:DMPROG|%(progress.status)s|%(progress.downloaded_bytes)s|%(progress.total_bytes)s|" +
        "%(progress.total_bytes_estimate)s|%(progress.speed)s";

    string[] DownloadArgs(string url, string name = "My Video") =>
    [
        "--newline", "--no-playlist", "--no-warnings", "--continue",
        "--progress", "--progress-template", ProgressTemplate,
        "--print", "after_move:DMFILE|%(filepath)s",
        "--ffmpeg-location", "ffmpeg",
        "-f", "best",
        "-o", Path.Combine(dir, name) + ".%(ext)s",
        "--", url,
    ];

    static async Task<(ProcessResult Result, List<string> Lines)> Run(string[] args, CancellationToken ct = default)
    {
        var lines = new List<string>();
        var r = await ProcessRunner.RunAsync(YtDlpFake.ExecutablePath, args, l => { lock (lines) lines.Add(l); }, ct);
        return (r, lines);
    }

    [Fact]
    public async Task Version()
    {
        var r = await ProcessRunner.RunAsync(YtDlpFake.ExecutablePath, ["--version"]);
        Assert.Equal(0, r.ExitCode);
        Assert.False(string.IsNullOrWhiteSpace(r.StdOut));
    }

    [Fact]
    public async Task Formats_json_is_printed_for_J()
    {
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario
        {
            Info = new JsonObject
            {
                ["title"] = "Héllo wörld",
                ["formats"] = new JsonArray(new JsonObject { ["format_id"] = "18", ["ext"] = "mp4", ["height"] = 360 }),
            },
        });

        var r = await ProcessRunner.RunAsync(YtDlpFake.ExecutablePath, ["-J", "--no-playlist", "--no-warnings", "--", url]);

        Assert.Equal(0, r.ExitCode);
        var json = JsonNode.Parse(r.StdOut)!;
        Assert.Equal("Héllo wörld", json["title"]!.GetValue<string>());
        Assert.Equal("18", json["formats"]![0]!["format_id"]!.GetValue<string>());
        Assert.Single(YtDlpFake.Calls(url));
    }

    [Fact]
    public async Task Unknown_url_fails_like_unsupported()
    {
        var r = await ProcessRunner.RunAsync(YtDlpFake.ExecutablePath, ["-J", "--", YtDlpFake.UniqueUrl()]);
        Assert.NotEqual(0, r.ExitCode);
        Assert.Contains("Unsupported URL", r.StdErr);
    }

    [Fact]
    public async Task Download_prints_progress_then_final_file()
    {
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario
        {
            Download = new FakeDownload { Ext = "webm", TotalBytes = 4000, ProgressSteps = 4, StepDelayMs = 1 },
        });

        var (r, lines) = await Run(DownloadArgs(url));

        Assert.Equal(0, r.ExitCode);
        var progress = lines.Where(l => l.StartsWith("DMPROG|")).ToList();
        Assert.Equal("DMPROG|downloading|1000|4000|NA|500000.5", progress[0]);
        Assert.Equal("DMPROG|finished|4000|4000|NA|500000.5", progress[^1]);
        var expected = Path.Combine(dir, "My Video.webm");
        Assert.Equal("DMFILE|" + expected, lines[^1]);
        Assert.Equal(4000, new FileInfo(expected).Length);
        Assert.False(File.Exists(expected + ".part"));
    }

    [Fact]
    public async Task Download_failure_writes_stderr_and_exits_non_zero()
    {
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario
        {
            Download = new FakeDownload
            {
                StepDelayMs = 1, End = FakeEnd.Failure,
                Failure = new FakeFailure { Stderr = "ERROR: HTTP Error 403: Forbidden", ExitCode = 1 },
            },
        });

        var (r, lines) = await Run(DownloadArgs(url));

        Assert.Equal(1, r.ExitCode);
        Assert.Contains("HTTP Error 403", r.StdErr);
        Assert.DoesNotContain(lines, l => l.StartsWith("DMFILE|"));
        Assert.False(File.Exists(Path.Combine(dir, "My Video.mp4")));
    }

    [Fact]
    public async Task Hang_runs_until_cancelled_and_keeps_partial_file()
    {
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario
        {
            Download = new FakeDownload { TotalBytes = 1000, ProgressSteps = 2, StepDelayMs = 1, End = FakeEnd.Hang },
        });
        using var cts = new CancellationTokenSource();
        var lines = new List<string>();
        var sw = Stopwatch.StartNew();

        var run = ProcessRunner.RunAsync(YtDlpFake.ExecutablePath, DownloadArgs(url), l =>
        {
            lock (lines) lines.Add(l);
            if (lines.Count >= 2) cts.CancelAfter(100);
        }, cts.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20));
        Assert.True(File.Exists(Path.Combine(dir, "My Video.mp4.part")));
    }

    [Fact]
    public async Task Continue_resumes_from_partial_file()
    {
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario
        {
            Download = new FakeDownload { TotalBytes = 1000, ProgressSteps = 2, StepDelayMs = 1 },
        });
        File.WriteAllBytes(Path.Combine(dir, "My Video.mp4.part"), new byte[600]);

        var (r, lines) = await Run(DownloadArgs(url));

        Assert.Equal(0, r.ExitCode);
        Assert.StartsWith("DMPROG|downloading|800|", lines.First(l => l.StartsWith("DMPROG|")));
        Assert.Equal(1000, new FileInfo(Path.Combine(dir, "My Video.mp4")).Length);
    }
}
