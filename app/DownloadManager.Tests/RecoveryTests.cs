using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DownloadManager.App.Downloads;
using DownloadManager.App.Engine;
using DownloadManager.Tests.Support;
using FakeYtDlp;
using Microsoft.Extensions.DependencyInjection;
using static DownloadManager.Tests.FileDownloadTests;

namespace DownloadManager.Tests;

public class RecoveryTests
{
    [Fact]
    public async Task A_stalled_transfer_stops_contributing_speed_to_the_summary()
    {
        var clock = new TestClock();
        using var app = new AppFactory { Clock = clock };
        using var client = app.CreateAuthedClient();
        var id = await Video(client, YtDlpFake.UniqueUrl(), new FakeScenario
        {
            Download = new() { StepDelayMs = 60_000 }
        });
        await WaitFor(client, id, d => d["speedBytesPerSecond"] != null, "first speed sample");
        const string poll = "/api/downloads/view/running?state=Failed";
        Assert.Equal(1, (int)(await client.GetFromJsonAsync<JsonNode>(poll))!["summary"]!["reporting"]!);
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Null((await Get(client, id))["speedBytesPerSecond"]);
        var summary = (await client.GetFromJsonAsync<JsonNode>(poll))!["summary"]!;
        Assert.Equal(0, (int)summary["reporting"]!);
        Assert.Equal(0, (double)summary["bytesPerSecond"]!);
    }

    [Fact]
    public async Task A_flushed_warning_stops_a_hanging_tool_and_blocks_the_next_lookup()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        var id = await Video(client, url, new FakeScenario
        {
            ResolveWarning = "HTTP Error 429: Too Many Requests",
            AfterWarningDelayMs = 60_000
        });
        await WaitFor(client, id, d => d["heldSite"] != null, "tool stopped before exit", 5);
        var sites = app.Services.GetRequiredService<SitePolicy>();
        Assert.True(Assert.Single(sites.Holds()).Manual);
        var next = YtDlpFake.UniqueUrl();
        var second = await Video(client, next, new FakeScenario { Download = new() });
        Assert.NotNull((await Get(client, second))["heldSite"]);
        Assert.Empty(YtDlpFake.ResolveCalls(next));
        Assert.Empty(YtDlpFake.Calls(url));
    }

    [Theory]
    [InlineData("WARNING: HTTP Error 503\nERROR: HTTP Error 403: Forbidden", 0, false, true)]
    [InlineData("WARNING: HTTP Error 503\nRetry-After: 5\nERROR: HTTP Error 429", 5, true, false)]
    [InlineData("WARNING: HTTP Error 429\nRetry-After: 5\nERROR: HTTP Error 429\nRetry-After: 60", 60, false, false)]
    [InlineData("WARNING: HTTP Error 429\nRetry-After: 30\nERROR: HTTP Error 404: Not Found", 30, false, true)]
    public async Task Mixed_tool_responses_preserve_item_failure_and_site_limits(string output, int seconds, bool manual, bool failed)
    {
        var clock = new TestClock();
        using var app = new AppFactory { Clock = clock };
        using var client = app.CreateAuthedClient();
        var id = await Video(client, YtDlpFake.UniqueUrl(), new FakeScenario
        {
            ResolveFailure = new() { Stderr = output }
        });
        if (failed) Assert.Equal("Failed", State(await WaitSettled(client, id)));
        else await WaitFor(client, id, d => d["heldSite"] != null, "site restriction");
        var sites = app.Services.GetRequiredService<SitePolicy>();
        if (seconds == 0) { Assert.Empty(sites.Holds()); return; }
        var hold = Assert.Single(sites.Holds());
        Assert.Equal(manual, hold.Manual);
        Assert.Equal(clock.GetUtcNow().AddSeconds(seconds), hold.Until);
    }

    [Fact]
    public async Task A_site_warning_survives_output_larger_than_the_stderr_tail()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        var id = await Video(client, url, new FakeScenario
        {
            ResolveWarning = "HTTP Error 429\n" + new string('x', 80_000)
        });
        await WaitFor(client, id, d => d["heldSite"] != null, "rate limit");
        Assert.True(Assert.Single(app.Services.GetRequiredService<SitePolicy>().Holds()).Manual);
        Assert.Empty(YtDlpFake.Calls(url));
    }

    [Theory]
    [InlineData("HTTP Error 429: Too Many Requests", true)]
    [InlineData("HTTP Error 500\nERROR: HTTP Error 429: Too Many Requests", false)]
    [InlineData("Please stop making requests", false)]
    public async Task Tool_restrictions_block_further_work_even_after_success_or_multiple_errors(string message, bool success)
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        var id = await Video(client, url, new FakeScenario
        {
            ResolveWarning = success ? message : null,
            ResolveFailure = success ? null : new() { Stderr = "ERROR: " + message },
            Download = new()
        });
        await WaitFor(client, id, d => d["heldSite"] != null, "manual hold");
        var sites = app.Services.GetRequiredService<SitePolicy>();
        Assert.True(Assert.Single(sites.Holds()).Manual);
        Assert.Empty(YtDlpFake.Calls(url));
        Assert.Single(YtDlpFake.ResolveCalls(url));
    }

    [Fact]
    public async Task Short_rate_limit_expiring_during_cleanup_still_allows_a_trial()
    {
        var clock = new TestClock();
        using var app = new AppFactory { Clock = clock };
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        var sites = app.Services.GetRequiredService<SitePolicy>();
        void Expire()
        {
            sites.Changed -= Expire;
            YtDlpFake.Register(url, new FakeScenario { Download = new() });
            clock.Advance(TimeSpan.FromSeconds(2));
        }
        sites.Changed += Expire;
        var id = await Video(client, url, new FakeScenario
        {
            ResolveFailure = new() { Stderr = "ERROR: HTTP Error 429\nRetry-After: 1" }
        });
        Assert.Equal("Done", State(await WaitSettled(client, id)));
        Assert.Equal(2, YtDlpFake.ResolveCalls(url).Count);
        Assert.Empty(sites.Holds());
    }

    [Fact]
    public async Task Unchecked_links_on_different_hosts_reconnect_gradually()
    {
        await using var server = new FileServer();
        var first = server.Serve("/first.bin", new ServedFile { Status = 404 });
        var second = server.Serve("/second.bin", new ServedFile { Status = 404 }).Replace("127.0.0.1", "localhost");
        var clock = new TestClock();
        using var app = new AppFactory { Clock = clock };
        using var client = app.CreateAuthedClient();
        var scheduler = app.Services.GetRequiredService<DownloadScheduler>();
        scheduler.SetOnline(false);
        var response = await client.PostAsJsonAsync("/api/downloads/batch", new { urls = new[] { first, second }, mode = "file" });
        response.EnsureSuccessStatusCode();
        var rows = (await response.Content.ReadFromJsonAsync<JsonObject[]>())!;
        scheduler.SetOnline(true);
        Assert.Equal("Failed", State(await WaitSettled(client, Id(rows[0]))));
        clock.Advance(TimeSpan.FromMilliseconds(1999));
        Assert.Equal("Waiting to check", (string?)(await Get(client, Id(rows[1])))["waitReason"]);
        Assert.Empty(server.Requests("/second.bin"));
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal("Failed", State(await WaitSettled(client, Id(rows[1]))));
        Assert.Single(server.Requests("/second.bin"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_site_delay_blocks_an_earlier_batch_retry_then_both_files_finish(bool advanceDuringArm)
    {
        await using var server = new FileServer();
        var first = new ServedFile { Content = [1], Status = 503 };
        var second = new ServedFile { Content = [2], Status = 429, RetryAfter = "30" };
        var urls = new[] { server.Serve("/one.bin", first), server.Serve("/two.bin", second) };
        var clock = new TestClock();
        var spacing = TimeSpan.FromSeconds(2);
        if (advanceDuringArm)
            clock.BeforeTimerChange = delay =>
            {
                if (delay != spacing) return;
                clock.BeforeTimerChange = null;
                clock.Advance(spacing);
            };
        using var app = new AppFactory(s => s["MaxDownloads"] = 1) { Clock = clock };
        using var client = app.CreateAuthedClient();
        var response = await client.PostAsJsonAsync("/api/downloads/batch", new { urls, mode = "file" });
        response.EnsureSuccessStatusCode();
        var rows = (await response.Content.ReadFromJsonAsync<JsonObject[]>())!;
        var one = Id(rows[0]);
        var two = Id(rows[1]);
        if (!advanceDuringArm)
        {
            await Retry(client, one);
            Assert.Empty(server.Requests("/two.bin"));
            clock.Advance(spacing);
        }
        await WaitFor(client, two, d => d["heldSite"] != null, "site delay");
        first.Status = second.Status = null;
        second.RetryAfter = null;
        clock.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal("127.0.0.1", (string?)(await Get(client, one))["heldSite"]);
        Assert.Single(server.Requests("/one.bin"));
        Assert.Single(server.Requests("/two.bin"));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("Done", State(await WaitSettled(client, one)));
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal("Done", State(await WaitSettled(client, two)));
    }

    static async Task<long> Video(HttpClient client, string url, FakeScenario scenario)
    {
        YtDlpFake.Register(url, scenario);
        var response = await client.PostAsJsonAsync("/api/downloads", new { pageUrl = url, formatId = "18", title = "Clip" });
        response.EnsureSuccessStatusCode();
        return Id((await response.Content.ReadFromJsonAsync<JsonObject>())!);
    }

    static Task<JsonObject> Retry(HttpClient client, long id, int number = 1) =>
        WaitFor(client, id, d => (string?)d["waitReason"] == $"Retry {number} of 3", $"waiting for retry {number}", 8);

    static void NoToolRetries(string[] args)
    {
        foreach (var flag in new[] { "--retries", "--fragment-retries", "--extractor-retries" })
        {
            Assert.Contains(flag, args);
            Assert.Equal("0", args[Array.IndexOf(args, flag) + 1]);
        }
        Assert.Contains("--abort-on-unavailable-fragments", args);
    }

    [Fact]
    public async Task A_video_wait_releases_its_slot_and_must_reacquire_it()
    {
        var clock = new TestClock();
        using var app = new AppFactory(s => s["MaxDownloads"] = 1) { Clock = clock };
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        var id = await Video(client, url, new FakeScenario
        {
            Download = new FakeDownload { End = FakeEnd.Failure, Failure = new() { Stderr = "ERROR: HTTP Error 503: Service Unavailable" } },
        });
        await Retry(client, id);
        NoToolRetries(Assert.Single(YtDlpFake.ResolveCalls(url)));
        NoToolRetries(Assert.Single(YtDlpFake.Calls(url)));

        var other = await Video(client, YtDlpFake.UniqueUrl(), new FakeScenario { Download = new() { End = FakeEnd.Hang } });
        await WaitFor(client, other, d => (long)d["downloadedBytes"]! > 0, "using the slot");
        YtDlpFake.Register(url, new FakeScenario { Download = new() });
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal("Waiting", State(await Get(client, id)));
        Assert.Single(YtDlpFake.Calls(url));
        (await client.PostAsync($"/api/downloads/{other}/pause", null)).EnsureSuccessStatusCode();
        var done = await WaitSettled(client, id);
        Assert.Equal("Done", State(done));
        Assert.Equal(1000, new FileInfo((string)done["filePath"]!).Length);
        Assert.Equal(2, YtDlpFake.Calls(url).Count);
    }

    [Fact]
    public async Task Offline_waits_do_not_spend_attempts_or_restart_paused_or_deleted_rows()
    {
        var clock = new TestClock();
        using var app = new AppFactory { Clock = clock };
        using var client = app.CreateAuthedClient();
        var scheduler = app.Services.GetRequiredService<DownloadScheduler>();
        var urls = Enumerable.Range(0, 4).Select(_ => YtDlpFake.UniqueUrl()).ToArray();
        var ids = new List<long>();
        foreach (var url in urls)
        {
            var id = await Video(client, url, new FakeScenario { ResolveFailure = new() { Stderr = "ERROR: connection reset by peer" } });
            ids.Add(id);
            await Retry(client, id);
        }
        (await client.PostAsync($"/api/downloads/{ids[2]}/pause", null)).EnsureSuccessStatusCode();
        (await client.DeleteAsync($"/api/downloads/{ids[3]}")).EnsureSuccessStatusCode();
        scheduler.SetOnline(false);
        clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal("Offline", (string?)(await Get(client, ids[0]))["waitReason"]);
        Assert.All(urls, url => Assert.Single(YtDlpFake.ResolveCalls(url)));
        scheduler.SetOnline(true);
        await Retry(client, ids[0], 2);
        clock.Advance(TimeSpan.FromMilliseconds(1999));
        Assert.Single(YtDlpFake.ResolveCalls(urls[1]));
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await Retry(client, ids[1], 2);
        Assert.Equal("Paused", State(await Get(client, ids[2])));
        Assert.Null(scheduler.Get(ids[3]));
        Assert.All(urls.Skip(2), url => Assert.Single(YtDlpFake.ResolveCalls(url)));
        Assert.All(urls, url => Assert.Empty(YtDlpFake.Calls(url)));
    }

    [Fact]
    public async Task Going_offline_cancels_a_running_tool_and_rechecks_a_pending_lookup_on_reconnect()
    {
        var clock = new TestClock();
        using var app = new AppFactory { Clock = clock };
        using var client = app.CreateAuthedClient();
        var scheduler = app.Services.GetRequiredService<DownloadScheduler>();
        var running = YtDlpFake.UniqueUrl();
        var checking = YtDlpFake.UniqueUrl();
        var first = await Video(client, running, new FakeScenario { Download = new() { End = FakeEnd.Hang } });
        await WaitFor(client, first, d => (long)d["downloadedBytes"]! > 0, "external download in progress");
        YtDlpFake.Register(checking, new FakeScenario { InfoDelayMs = 60_000 });
        var response = await client.PostAsJsonAsync("/api/downloads/batch", new { urls = new[] { checking } });
        response.EnsureSuccessStatusCode();
        var second = Id(Assert.Single((await response.Content.ReadFromJsonAsync<JsonObject[]>())!));
        await WaitFor(client, second, _ => YtDlpFake.Calls(checking).Count == 1, "format lookup started");
        scheduler.SetOnline(false);
        foreach (var id in new[] { first, second })
            await WaitFor(client, id, d => (string?)d["waitReason"] == "Offline", "waiting for connectivity", 8);

        var fail = new FakeFailure { Stderr = "ERROR: HTTP Error 503: Service Unavailable" };
        YtDlpFake.Register(running, new FakeScenario { ResolveFailure = fail });
        YtDlpFake.Register(checking, new FakeScenario { InfoFailure = fail });
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Single(YtDlpFake.Calls(checking));
        Assert.Single(YtDlpFake.ResolveCalls(running));
        scheduler.SetOnline(true);
        await Retry(client, first);
        clock.Advance(TimeSpan.FromSeconds(2));
        await Retry(client, second);
        Assert.Equal(2, YtDlpFake.Calls(checking).Count);
        Assert.Equal(2, YtDlpFake.ResolveCalls(running).Count);
    }

    [Fact]
    public async Task A_temporary_error_during_format_lookup_retries_before_any_download()
    {
        var clock = new TestClock();
        using var app = new AppFactory { Clock = clock };
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario { InfoFailure = new() { Stderr = "ERROR: HTTP Error 502: Bad Gateway" } });
        var response = await client.PostAsJsonAsync("/api/downloads/batch", new { urls = new[] { url } });
        response.EnsureSuccessStatusCode();
        var id = Id(Assert.Single((await response.Content.ReadFromJsonAsync<JsonObject[]>())!));
        await Retry(client, id);
        clock.Advance(TimeSpan.FromMilliseconds(4999));
        NoToolRetries(Assert.Single(YtDlpFake.Calls(url)));
        Assert.Empty(YtDlpFake.ResolveCalls(url));
        YtDlpFake.Register(url, new FakeScenario
        {
            Info = new JsonObject { ["title"] = "Found", ["format_id"] = "18", ["ext"] = "mp4" },
            Download = new(),
        });
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal("Done", State(await WaitSettled(client, id)));
        Assert.Equal(3, YtDlpFake.Calls(url).Count);
    }

    [Theory]
    [InlineData("HTTP Error 403: Forbidden")]
    [InlineData("HTTP Error 404: Not Found")]
    [InlineData("unable to extract the stream")]
    public async Task Refusals_and_opaque_errors_do_not_retry_or_use_an_alternate_route(string error)
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl() + "?token=private";
        var id = await Video(client, url, new FakeScenario
        {
            ResolveFailure = new() { Stderr = "ERROR: " + error + " for {url}" },
            Download = new(),
        });
        var failed = await WaitSettled(client, id);
        Assert.Equal("Failed", State(failed));
        Assert.Contains(error, (string?)failed["errorMessage"]);
        Assert.DoesNotContain("private", (string?)failed["errorMessage"]);
        Assert.Single(YtDlpFake.ResolveCalls(url));
        Assert.Empty(YtDlpFake.Calls(url));
    }

    [Fact]
    public void A_disk_error_or_an_unclassified_error_is_terminal()
    {
        Assert.False(RetryPolicy.IsTransient(new IOException("Disk full")));
        Assert.False(RetryPolicy.IsTransient(new EngineException("Could not write", new IOException())));
        Assert.False(RetryPolicy.IsTransient(new EngineException("Unexpected tool error")));
        var denied = new EngineException("Forbidden", statusCode: 403);
        var unavailable = new EngineException("Unavailable", statusCode: 503);
        Assert.Same(denied, RetryPolicy.Prefer(denied, unavailable));
        Assert.Same(denied, RetryPolicy.Prefer(unavailable, denied));
    }
}
