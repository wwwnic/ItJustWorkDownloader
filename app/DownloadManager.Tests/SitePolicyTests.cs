using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DownloadManager.App.Downloads;
using DownloadManager.App.Engine;
using DownloadManager.Tests.Support;
using FakeYtDlp;
using Microsoft.Extensions.DependencyInjection;
using static DownloadManager.Tests.FileDownloadTests;

namespace DownloadManager.Tests;

public class SitePolicyTests
{
    const string Page = "https://Page.test.:8443/video?token=secret";
    const string Media = "https://files.test/track";

    [Fact]
    public async Task A_probe_can_wait_longer_than_its_network_budget_for_the_site_trial()
    {
        await using var server = new FileServer();
        var url = server.Serve("/clip", new ServedFile { Content = [1, 2, 3] });
        var sites = new SitePolicy(TimeProvider.System);
        using var engine = new FileEngine(sites);
        using (var refusal = sites.Begin(url, default)) refusal.Report(429);
        Assert.True(sites.Resume(new Uri(url).Host));
        using var trial = sites.Begin(url, default);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var budget = TimeSpan.FromMilliseconds(500);
        var probe = engine.ProbeAsync(new FileRequest(url, null, null, null), timeout.Token, budget);
        await Task.Delay(budget + TimeSpan.FromMilliseconds(100), timeout.Token);
        Assert.False(probe.IsCompleted);
        Assert.Empty(server.Requests("/clip"));
        trial.Report(200);
        Assert.Equal(3L, (await probe).Size);
        Assert.Single(server.Requests("/clip"));
    }

    [Fact]
    public async Task Both_tracks_wait_for_the_CDN_trial_then_download_once()
    {
        await using var server = new FileServer();
        using var app = new AppFactory();
        var sites = new SitePolicy(TimeProvider.System);
        using var origin = sites.Origin(Page);
        using var files = new FileEngine(sites);
        var streams = new StreamEngine(files, () => throw new InvalidOperationException(), (_, _) => throw new InvalidOperationException());
        StreamTrack Track(string path, TrackContent content)
        {
            var url = server.Serve(path, new ServedFile { Content = [1, 2, 3] });
            return new(path, "dash", url, ".mp4", content, new Dictionary<string, string>(), [new StreamPiece(url, null, 1)]);
        }
        var plan = new StreamPlan([Track("/audio", TrackContent.Audio), Track("/video", TrackContent.Video)], 1);
        using (var refusal = sites.Begin(server.BaseUrl, default)) refusal.Report(429);
        Assert.True(sites.Resume(new Uri(server.BaseUrl).Host));
        using var trial = sites.Begin(server.BaseUrl, default);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var prepare = streams.PrepareAsync(plan, new DownloadRequest(Page, "both", Path.Combine(app.RootDir, "clip")),
            new Progress<DownloadProgress>(), TransferControl.Fixed(3, 3), timeout.Token);
        Assert.False(prepare.IsCompleted);
        Assert.Empty(server.Requests("/audio"));
        Assert.Empty(server.Requests("/video"));
        trial.Report(200);
        Assert.NotNull(await prepare);
        Assert.Single(server.Requests("/audio"));
        Assert.Single(server.Requests("/video"));
        Assert.Empty(sites.Holds());
    }

    [Fact]
    public async Task Waiting_workers_respect_cancellation_and_a_renewed_hold()
    {
        var sites = new SitePolicy(TimeProvider.System);
        using (var refusal = sites.Begin(Media, default)) refusal.Report(429);
        Assert.True(sites.Resume("files.test"));
        using var trial = sites.Begin(Media, default);
        using var cancel = new CancellationTokenSource();
        var canceled = sites.BeginHttpAsync(Media, cancel.Token, Page).AsTask();
        var blocked = sites.BeginHttpAsync(Media, default, Page).AsTask();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);
        Assert.False(trial.Token.IsCancellationRequested);
        Assert.False(blocked.IsCompleted);
        trial.Report(429);
        await Assert.ThrowsAsync<SiteHeldException>(() => blocked.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(sites.GetHold(Page)!.Manual);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("bad header")]
    [InlineData("0")]
    [InlineData("Wed, 21 Oct 2015 07:28:00 GMT")]
    public void Unusable_429_deadlines_require_manual_release_and_one_trial(string? retryAfter)
    {
        var sites = new SitePolicy(TimeProvider.System);
        using var affected = sites.Begin("http://page.test:81/other", default);
        using var unrelated = sites.Begin("https://other.site/file", default);
        using (var scope = sites.Origin(Page))
        using (var refusal = sites.Begin(Media, default))
            refusal.Report(429, retryAfter);
        Assert.True(affected.Token.IsCancellationRequested);
        Assert.False(unrelated.Token.IsCancellationRequested);
        Assert.True(sites.GetHold(Page)!.Manual);
        Assert.Equal(sites.GetHold(Media), sites.GetHold(Page));
        Assert.Throws<SiteHeldException>(() => sites.Begin(Media, default));
        Assert.True(sites.Resume("files.test"));
        using var trial = sites.Begin(Media, default);
        Assert.Throws<SiteHeldException>(() => sites.Begin(Page, default));
        Assert.False(sites.GetHold(Page)!.Manual);
        trial.Report(429);
        Assert.True(sites.GetHold(Page)!.Manual);
        Assert.True(sites.Resume("files.test"));
        using var next = sites.Begin(Media, default);
        next.Report(404);
        Assert.Empty(sites.Holds());
    }

    [Fact]
    public void Later_deadline_survives_other_responses_and_restart_then_one_trial_runs()
    {
        using var app = new AppFactory();
        var path = Path.Combine(app.RootDir, "site-holds.json");
        var clock = new TestClock();
        var sites = new SitePolicy(clock, path);
        var deadline = clock.GetUtcNow().AddSeconds(40);
        using var one = sites.Begin(Page, default);
        using var two = sites.Begin(Page, default);
        using var stale = sites.Begin(Page, default);
        one.Report(503, deadline.ToString("R"));
        two.Report(429, "20");
        stale.Report(200);
        Assert.DoesNotContain("secret", File.ReadAllText(path));
        sites = new SitePolicy(clock, path);
        Assert.Equal(deadline.ToUnixTimeSeconds(), sites.GetHold(Page)!.Until!.Value.ToUnixTimeSeconds());
        Assert.False(sites.Resume("page.test"));
        clock.Advance(TimeSpan.FromSeconds(39));
        Assert.Throws<SiteHeldException>(() => sites.Begin(Page, default));
        clock.Advance(TimeSpan.FromSeconds(1));
        using (var canceled = sites.Begin(Page, default))
            Assert.Throws<SiteHeldException>(() => sites.Begin(Page, default));
        using var retry = sites.Begin(Page, default);
        retry.Report(200);
        Assert.Empty(new SitePolicy(clock, path).Holds());
    }

    [Fact]
    public void Manual_release_never_shortens_a_concurrent_server_delay()
    {
        using var app = new AppFactory();
        var path = Path.Combine(app.RootDir, "site-holds.json");
        var clock = new TestClock();
        var sites = new SitePolicy(clock, path);
        using var one = sites.Begin(Page, default);
        using var two = sites.Begin(Page, default);
        one.Report(403, "60");
        two.Report(403, stop: true);
        sites = new SitePolicy(clock, path);
        Assert.True(sites.GetHold(Page)!.Manual);
        Assert.True(sites.Resume("page.test"));
        Assert.False(sites.GetHold(Page)!.Manual);
        Assert.Throws<SiteHeldException>(() => sites.Begin(Page, default));
        clock.Advance(TimeSpan.FromSeconds(60));
        using var retry = sites.Begin(Page, default);
        retry.Report(200);
        Assert.Empty(sites.Holds());
    }

    [Theory]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task Refused_redirect_stops_new_requests_to_both_sites_and_preserves_the_item_status(int status)
    {
        await using var server = new FileServer();
        var target = server.Serve("/target", new ServedFile { Status = status, RetryAfter = "30" });
        var url = server.Serve("/start", new ServedFile { RedirectTo = target }).Replace("127.0.0.1", "localhost");
        var clock = new TestClock();
        var sites = new SitePolicy(clock);
        using var engine = new FileEngine(sites);
        Task Probe(string address) => engine.ProbeAsync(new FileRequest(address, null, null, null));
        var error = await Assert.ThrowsAsync<EngineException>(() => Probe(url));
        Assert.Equal(status, error.StatusCode);
        Assert.Equal(clock.GetUtcNow().AddSeconds(30), sites.GetHold(url)?.Until);
        await Assert.ThrowsAsync<SiteHeldException>(() => Probe(url));
        await Assert.ThrowsAsync<SiteHeldException>(() => Probe(target));
        Assert.Single(server.Requests("/start"));
        Assert.Single(server.Requests("/target"));
    }

    [Fact]
    public void Successful_redirect_does_not_open_a_refusing_cdn_to_parallel_trials()
    {
        var sites = new SitePolicy(TimeProvider.System);
        using (var refusal = sites.Begin(Media, default, Page)) refusal.Report(429);
        Assert.True(sites.Resume("files.test"));
        using (var redirect = sites.Begin(Page, default)) redirect.Report(302);
        using var trial = sites.Begin(Media, default, Page);
        Assert.Throws<SiteHeldException>(() => sites.Begin(Media, default));
        trial.Report(429);
        Assert.True(sites.GetHold(Page)!.Manual);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("60")]
    public async Task Held_batch_survives_restart_allows_other_sites_and_leaves_paused_items_alone(string? delay)
    {
        await using var server = new FileServer();
        var file = new ServedFile { Content = [1, 2, 3], Status = 429, RetryAfter = delay };
        var url = server.Serve("/limited.bin", file);
        var paused = server.Serve("/paused.bin", new ServedFile { Content = [1] });
        var other = server.Serve("/other.bin", new ServedFile { Content = [2] }).Replace("127.0.0.1", "localhost");
        var clock = new TestClock();
        using var folder = new AppFactory();
        long limitedId, pausedId;
        using (var app = new AppFactory(rootDir: folder.RootDir) { Clock = clock })
        using (var client = app.CreateAuthedClient())
        {
            var result = await client.PostAsJsonAsync("/api/downloads/batch", new { urls = new[] { url, paused, other }, mode = "file" });
            result.EnsureSuccessStatusCode();
            var rows = (await result.Content.ReadFromJsonAsync<JsonObject[]>())!;
            limitedId = Id(rows[0]);
            pausedId = Id(rows[1]);
            await WaitFor(client, limitedId, d => d["heldSite"] != null, "held");
            Assert.Equal("Done", State(await WaitSettled(client, Id(rows[2]))));
            (await client.PostAsync($"/api/downloads/{pausedId}/pause", null)).EnsureSuccessStatusCode();
        }
        file.Status = null;
        file.RetryAfter = null;
        using var restarted = new AppFactory(rootDir: folder.RootDir, writeSettings: false) { Clock = clock };
        using var second = restarted.CreateAuthedClient();
        Assert.Equal("Paused", State(await Get(second, limitedId)));
        (await second.PostAsync($"/api/downloads/{limitedId}/resume", null)).EnsureSuccessStatusCode();
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal("127.0.0.1", (string?)(await Get(second, limitedId))["heldSite"]);
        Assert.Single(server.Requests("/limited.bin"));
        var resume = await second.PostAsJsonAsync("/api/sites/resume", new { site = "127.0.0.1" });
        Assert.Equal(delay is null ? HttpStatusCode.NoContent : HttpStatusCode.Conflict, resume.StatusCode);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("Done", State(await WaitSettled(second, limitedId)));
        Assert.Equal("Paused", State(await Get(second, pausedId)));
        Assert.Empty(server.Requests("/paused.bin"));
    }

    [Fact]
    public async Task Tool_refusal_stops_active_video_and_blocks_play_and_extension_checks()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var active = YtDlpFake.UniqueUrl();
        var limited = YtDlpFake.UniqueUrl();
        var check = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(active, new FakeScenario { Download = new() { End = FakeEnd.Hang } });
        YtDlpFake.Register(limited, new FakeScenario { ResolveFailure = new() { Stderr = "ERROR: HTTP Error 429: Too Many Requests" } });
        async Task<long> Add(string pageUrl)
        {
            var response = await client.PostAsJsonAsync("/api/downloads", new { pageUrl, formatId = "18", title = "Clip" });
            response.EnsureSuccessStatusCode();
            return Id((await response.Content.ReadFromJsonAsync<JsonObject>())!);
        }
        var first = await Add(active);
        await WaitFor(client, first, d => (long)d["downloadedBytes"]! > 0, "downloading");
        var second = await Add(limited);
        await WaitFor(client, second, d => d["heldSite"] != null, "held");
        await WaitFor(client, first, d => d["heldSite"] != null, "suspended");
        var scheduler = app.Services.GetRequiredService<DownloadScheduler>();
        Assert.Equal(DownloadState.Waiting, scheduler.StartForPlay(first)!.State);
        var listing = await client.PostAsJsonAsync("/api/formats", new { pageUrl = check });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, listing.StatusCode);
        Assert.Empty(YtDlpFake.Calls(check));
        Assert.Single(YtDlpFake.ResolveCalls(limited));
        Assert.Empty(YtDlpFake.Calls(limited));
        Assert.Single(YtDlpFake.Calls(active));
    }

    [Fact]
    public async Task Captured_file_probe_honors_holds_even_when_forced_and_resume_is_explicit()
    {
        await using var server = new FileServer();
        var url = server.Serve("/file", new ServedFile { Status = 429 });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var body = new { url, linkUrl = Page, force = true };
        for (int i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync("/api/downloads/file", body)).StatusCode);
        Assert.Single(server.Requests("/file"));
        var hold = Assert.Single((await client.GetFromJsonAsync<SiteHold[]>("/api/sites/holds"))!);
        Assert.True(hold.Manual);
        var sites = app.Services.GetRequiredService<SitePolicy>();
        Assert.Equal(hold, sites.GetHold(Page));
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/sites/resume", new { hold.Site })).StatusCode);
        Assert.Null(sites.GetHold(Page));
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/sites/resume", new { hold.Site })).StatusCode);
    }
}
