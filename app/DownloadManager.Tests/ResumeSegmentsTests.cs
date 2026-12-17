using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DownloadManager.Tests.Support;
using DownloadManager.App.Downloads;
using DownloadManager.App.Engine;
using Microsoft.Extensions.DependencyInjection;
using static DownloadManager.Tests.FileDownloadTests;
using static DownloadManager.Tests.SegmentTests;

namespace DownloadManager.Tests;

/// <summary>Segments continue after pause, retry and App restart; changed files start over; Segment retries (file-downloads 03).</summary>
public class ResumeSegmentsTests
{
    const int MiB = 1024 * 1024;

    static long Requested(IEnumerable<(long From, long To)> ranges) => ranges.Sum(r => r.To - r.From + 1);

    static async Task ExhaustRetries(HttpClient client, long id, TestClock clock)
    {
        var attempt = 0;
        foreach (var seconds in new[] { 5, 15, 60 })
        {
            ++attempt;
            var waiting = await WaitFor(client, id, d => (string?)d["waitReason"] == $"Retry {attempt} of 3", "waiting to retry");
            Assert.Equal(clock.GetUtcNow().AddSeconds(seconds), (DateTimeOffset)waiting["retryAt"]!);
            clock.Advance(TimeSpan.FromSeconds(seconds));
        }
    }

    [Fact]
    public async Task Pause_then_resume_fetches_only_the_missing_bytes()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(8 * MiB);
        var file = new ServedFile { Content = content, BytesPerSecond = 256 * 1024, ETag = "\"v1\"" };
        var url = server.Serve("/big.bin", file);
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var id = Id(await CreateFile(client, url));
        await WaitFor(client, id, d => (long)d["downloadedBytes"]! > MiB, "fetched 1 MiB");
        var response = await client.PostAsync($"/api/downloads/{id}/pause", null);
        var paused = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("Paused", State(paused));
        var downloadedAtPause = (long)paused["downloadedBytes"]!;
        Assert.InRange(downloadedAtPause, MiB, content.Length - 1);
        var before = server.Requests("/big.bin").Count;

        file.BytesPerSecond = null;
        await client.PostAsync($"/api/downloads/{id}/resume", null);
        var done = await WaitSettled(client, id);

        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
        var after = BodyRanges(server.Requests("/big.bin").Skip(before));
        Assert.Equal(content.Length - downloadedAtPause, Requested(after));
        Assert.DoesNotContain(after, r => r.From == 0);
    }

    [Fact]
    public async Task Retry_after_failure_continues_the_segments()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(8 * MiB);
        var file = new ServedFile { Content = content, BytesPerSecond = 256 * 1024, ETag = "\"stable\"" };
        var url = server.Serve("/big.bin", file);
        var clock = new TestClock();
        using var app = new AppFactory { Clock = clock };
        using var client = app.CreateAuthedClient();

        var id = Id(await CreateFile(client, url));
        await WaitFor(client, id, d => (long)d["downloadedBytes"]! > MiB, "fetched 1 MiB");
        file.FailBodyRequests = (10_000, 503);
        file.DropConnections();
        await ExhaustRetries(client, id, clock);
        var failed = await WaitSettled(client, id);
        Assert.Equal("Failed", State(failed));
        Assert.Contains("503", (string)failed["errorMessage"]!);
        var downloadedAtFailure = (long)failed["downloadedBytes"]!;
        Assert.True(downloadedAtFailure > MiB);

        file.FailBodyRequests = null;
        file.BytesPerSecond = null;
        var before = server.Requests("/big.bin").Count;
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/downloads/{id}/retry", null)).StatusCode);
        var done = await WaitSettled(client, id);

        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
        Assert.Equal(content.Length - downloadedAtFailure, Requested(BodyRanges(server.Requests("/big.bin").Skip(before))));
    }

    [Fact]
    public async Task App_restart_then_resume_continues_the_segments()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(8 * MiB);
        var file = new ServedFile { Content = content, BytesPerSecond = 256 * 1024, ETag = "\"v1\"", LastModified = DateTimeOffset.UtcNow.AddDays(-1) };
        var url = server.Serve("/big.bin", file);
        var root = Path.Combine(Path.GetTempPath(), "dm-tests", Guid.NewGuid().ToString("N"));
        try
        {
            long id;
            using (var first = new AppFactory(rootDir: root))
            using (var client = first.CreateAuthedClient())
            {
                id = Id(await CreateFile(client, url));
                await WaitFor(client, id, d => (long)d["downloadedBytes"]! > MiB, "fetched 1 MiB");
            }

            file.BytesPerSecond = null;
            var before = server.Requests("/big.bin").Count;
            using var second = new AppFactory(writeSettings: false, rootDir: root);
            using var client2 = second.CreateAuthedClient();
            var paused = await Get(client2, id);
            Assert.Equal("Paused", State(paused));
            await client2.PostAsync($"/api/downloads/{id}/resume", null);
            var done = await WaitSettled(client2, id);

            Assert.Equal("Done", State(done));
            Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
            var after = BodyRanges(server.Requests("/big.bin").Skip(before));
            // The stored count may lag the bytes on disk a little: never more than the stored gap is fetched.
            Assert.InRange(Requested(after), 1, content.Length - (long)paused["downloadedBytes"]!);
            Assert.True(Requested(after) < content.Length - MiB);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public async Task Progress_saved_by_the_previous_version_is_kept()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(8 * MiB);
        var file = new ServedFile { Content = content, BytesPerSecond = 128 * 1024, ETag = "\"v1\"" };
        var url = server.Serve("/old.bin", file);
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var id = Id(await CreateFile(client, url));
        await WaitFor(client, id, d => (long)d["downloadedBytes"]! > 0, "started");
        await client.PostAsync($"/api/downloads/{id}/pause", null);

        // What the previous version left: two big Segments, the first with 3 MiB on disk, the second with 1 MiB.
        var part = Directory.GetFiles(app.DownloadFolder, "*.part").Single();
        var half = content.Length / 2;
        var bytes = new byte[content.Length];
        Array.Copy(content, 0, bytes, 0, 3 * MiB);
        Array.Copy(content, half, bytes, half, MiB);
        await File.WriteAllBytesAsync(part, bytes);
        await File.WriteAllTextAsync(part + ".ctrl", System.Text.Json.JsonSerializer.Serialize(new
        {
            Url = url, Size = (long)content.Length, ETag = "\"v1\"", LastModified = (string?)null,
            Segments = new[]
            {
                new { Start = 0L, End = (long)half - 1, Done = 3L * MiB },
                new { Start = (long)half, End = (long)content.Length - 1, Done = (long)MiB },
            },
        }));

        file.BytesPerSecond = null;
        var before = server.Requests("/old.bin").Count;
        await client.PostAsync($"/api/downloads/{id}/resume", null);
        var done = await WaitSettled(client, id);

        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
        var after = BodyRanges(server.Requests("/old.bin").Skip(before));
        Assert.Equal(content.Length - 4L * MiB, Requested(after));
        Assert.DoesNotContain(after, r => r.From < 3 * MiB || (r.From >= half && r.From < half + MiB));
    }

    [Fact]
    public async Task File_changed_on_the_server_starts_over()
    {
        await using var server = new FileServer();
        var oldContent = FileServer.RandomBytes(4 * MiB, seed: 1);
        var newContent = FileServer.RandomBytes(4 * MiB, seed: 2);
        var file = new ServedFile { Content = oldContent, BytesPerSecond = 256 * 1024, ETag = "\"v1\"" };
        var url = server.Serve("/f.bin", file);
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var id = Id(await CreateFile(client, url));
        await WaitFor(client, id, d => (long)d["downloadedBytes"]! > MiB / 2, "made progress");
        await client.PostAsync($"/api/downloads/{id}/pause", null);

        file.Content = newContent;
        file.ETag = "\"v2\"";
        file.BytesPerSecond = null;
        var before = server.Requests("/f.bin").Count;
        await client.PostAsync($"/api/downloads/{id}/resume", null);
        var done = await WaitSettled(client, id);

        Assert.Equal("Done", State(done));
        Assert.Equal(newContent, await File.ReadAllBytesAsync((string)done["filePath"]!));
        Assert.Equal(newContent.Length, Requested(BodyRanges(server.Requests("/f.bin").Skip(before))));
    }

    [Fact]
    public async Task File_of_another_size_on_the_server_starts_over_even_without_validators()
    {
        await using var server = new FileServer();
        var file = new ServedFile { Content = FileServer.RandomBytes(4 * MiB, seed: 1), BytesPerSecond = 256 * 1024 };
        var url = server.Serve("/f.bin", file);
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var id = Id(await CreateFile(client, url));
        await WaitFor(client, id, d => (long)d["downloadedBytes"]! > MiB / 2, "made progress");
        await client.PostAsync($"/api/downloads/{id}/pause", null);

        var newContent = FileServer.RandomBytes(3 * MiB, seed: 3);
        file.Content = newContent;
        file.BytesPerSecond = null;
        await client.PostAsync($"/api/downloads/{id}/resume", null);
        var done = await WaitSettled(client, id);

        Assert.Equal("Done", State(done));
        Assert.Equal(newContent, await File.ReadAllBytesAsync((string)done["filePath"]!));
    }

    [Fact]
    public async Task A_few_server_errors_are_retried_and_the_file_completes()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(4 * MiB);
        var file = new ServedFile { Content = content, FailBodyRequests = (10_000, 503) };
        var url = server.Serve("/f.bin", file);
        var clock = new TestClock();
        using var app = new AppFactory { Clock = clock };
        using var client = app.CreateAuthedClient();

        var id = Id(await CreateFile(client, url));
        await WaitFor(client, id, d => (string?)d["waitReason"] == "Retry 1 of 3", "waiting to retry");
        file.FailBodyRequests = null;
        clock.Advance(TimeSpan.FromSeconds(5));
        var done = await WaitSettled(client, id);

        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
    }

    [Fact]
    public async Task Dropped_connections_are_retried_from_where_they_stopped()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(3 * MiB);
        var url = server.Serve("/f.bin", new ServedFile { Content = content, CutBodyRequests = (3, 300_000), ETag = "\"stable\"" });
        var clock = new TestClock();
        using var app = new AppFactory(s => s["FileConnections"] = 3) { Clock = clock };
        using var client = app.CreateAuthedClient();

        var id = Id(await CreateFile(client, url));
        await WaitFor(client, id, d => (string?)d["waitReason"] == "Retry 1 of 3", "waiting to retry");
        clock.Advance(TimeSpan.FromSeconds(5));
        var done = await WaitSettled(client, id);

        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
        var ranges = BodyRanges(server.Requests("/f.bin"));
        Assert.Equal(3 + 3, ranges.Count);
        Assert.Equal(2L * content.Length - 3 * 300_000, Requested(ranges));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("W/\"weak\"", false)]
    [InlineData(null, true)]
    public async Task Same_size_replacement_without_a_reliable_validator_restarts(string? tag, bool sameSecond)
    {
        await using var server = new FileServer();
        var file = new ServedFile { Content = FileServer.RandomBytes(2 * MiB), ETag = tag, FailRangesFrom = (MiB, 503) };
        if (sameSecond) file.LastModified = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        var url = server.Serve("/replace.bin", file);
        var clock = new TestClock();
        using var app = new AppFactory(s => s["FileConnections"] = 1) { Clock = clock };
        using var client = app.CreateAuthedClient();
        var id = Id(await CreateFile(client, url));
        var waiting = await WaitFor(client, id, d => (string?)d["waitReason"] == "Retry 1 of 3", "first retry");
        Assert.Equal(MiB, (long)waiting["downloadedBytes"]!);
        file.Content = FileServer.RandomBytes(2 * MiB, seed: 4);
        if (sameSecond) file.LastModified = file.LastModified!.Value.AddMilliseconds(700);
        file.FailRangesFrom = null;
        clock.Advance(TimeSpan.FromSeconds(5));
        var done = await WaitSettled(client, id);
        Assert.Equal("Done", State(done));
        Assert.Equal(file.Content, await File.ReadAllBytesAsync((string)done["filePath"]!));
    }

    [Fact]
    public async Task A_changed_redirect_target_restarts_even_when_the_new_resource_uses_the_same_tag()
    {
        await using var server = new FileServer();
        var old = new ServedFile { Content = FileServer.RandomBytes(2 * MiB), ETag = "\"1\"", FailRangesFrom = (MiB, 503) };
        var replacement = new ServedFile { Content = FileServer.RandomBytes(2 * MiB, seed: 5), ETag = "\"1\"" };
        var link = new ServedFile { RedirectTo = server.Serve("/old", old) };
        var url = server.Serve("/latest.bin", link);
        var clock = new TestClock();
        using var app = new AppFactory(s => s["FileConnections"] = 1) { Clock = clock };
        using var client = app.CreateAuthedClient();
        var id = Id(await CreateFile(client, url));
        await WaitFor(client, id, d => (string?)d["waitReason"] == "Retry 1 of 3", "first retry");
        link.RedirectTo = server.Serve("/new", replacement);
        clock.Advance(TimeSpan.FromSeconds(5));
        var done = await WaitSettled(client, id);
        Assert.Equal("Done", State(done));
        Assert.Equal(replacement.Content, await File.ReadAllBytesAsync((string)done["filePath"]!));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Progress_on_last_retry_counts_across_a_site_hold_or_offline_pause(bool offline)
    {
        await using var server = new FileServer();
        var file = new ServedFile { Content = FileServer.RandomBytes(2 * MiB), ETag = "\"v1\"", FailRangesFrom = (0, 503) };
        var url = server.Serve("/hold.bin", file);
        var clock = new TestClock();
        using var app = new AppFactory(s => s["FileConnections"] = 1) { Clock = clock };
        using var client = app.CreateAuthedClient();
        var scheduler = app.Services.GetRequiredService<DownloadScheduler>();
        var id = Id(await CreateFile(client, url));
        var attempt = 0;
        foreach (var seconds in new[] { 5, 15, 60 })
        {
            ++attempt;
            await WaitFor(client, id, d => (string?)d["waitReason"] == $"Retry {attempt} of 3", "retry");
            if (attempt == 3)
            {
                file.FailRangesFrom = offline ? null : (MiB, 429);
                if (offline) file.BytesPerSecond = MiB;
            }
            clock.Advance(TimeSpan.FromSeconds(seconds));
        }
        if (offline)
        {
            await WaitFor(client, id, d => (long)d["downloadedBytes"]! > MiB, "progress beyond first segment");
            scheduler.SetOnline(false);
        }
        var held = await WaitFor(client, id, d => offline ? (string?)d["waitReason"] == "Offline" : d["heldSite"] != null, "held");
        Assert.True((long)held["downloadedBytes"]! >= MiB);
        file.FailRangesFrom = (MiB, 503);
        if (offline) scheduler.SetOnline(true);
        else Assert.True(app.Services.GetRequiredService<SitePolicy>().Resume(new Uri(url).Host));
        var result = await WaitFor(client, id, d => State(d) == "Failed" || (string?)d["waitReason"] == "Retry 1 of 3", "new retry");
        Assert.Equal("Retry 1 of 3", (string?)result["waitReason"]);
        Assert.Equal(clock.GetUtcNow().AddSeconds(5), (DateTimeOffset)result["retryAt"]!);
    }

    [Fact]
    public async Task Repeated_prefix_does_not_reset_retries_but_advancing_does()
    {
        await using var server = new FileServer();
        var file = new ServedFile { Content = FileServer.RandomBytes(3 * MiB), FailRangesFrom = (MiB, 503) };
        var url = server.Serve("/repeat.bin", file);
        var clock = new TestClock();
        using var app = new AppFactory(s => s["FileConnections"] = 1) { Clock = clock };
        using var client = app.CreateAuthedClient();
        var id = Id(await CreateFile(client, url));
        var best = new[] { 1, 1, 2, 2, 2 };
        var attempts = new[] { 1, 2, 1, 2, 3 };
        var delays = new[] { 5, 15, 5, 15, 60 };
        for (int i = 0; i < attempts.Length; i++)
        {
            var waiting = await WaitFor(client, id, d => (string?)d["waitReason"] == $"Retry {attempts[i]} of 3", "retry");
            Assert.Equal(best[i] * MiB, (long)waiting["downloadedBytes"]!);
            Assert.Equal(clock.GetUtcNow().AddSeconds(delays[i]), (DateTimeOffset)waiting["retryAt"]!);
            file.ETag = $"\"v{i}\"";
            if (i == 1) file.FailRangesFrom = (2 * MiB, 503);
            clock.Advance(TimeSpan.FromSeconds(delays[i]));
        }
        Assert.Equal("Failed", State(await WaitSettled(client, id)));
        Assert.Equal(6, server.Requests("/repeat.bin").Count(r => r.Range == "bytes=0-1048575"));
    }

    [Fact]
    public async Task Persistent_server_errors_fail_with_a_readable_reason()
    {
        await using var server = new FileServer();
        var url = server.Serve("/f.bin", new ServedFile { Content = FileServer.RandomBytes(2 * MiB), FailBodyRequests = (10_000, 500) });
        var clock = new TestClock();
        using var app = new AppFactory { Clock = clock };
        using var client = app.CreateAuthedClient();

        var id = Id(await CreateFile(client, url));
        await ExhaustRetries(client, id, clock);
        var failed = await WaitSettled(client, id);
        clock.Advance(TimeSpan.FromHours(1));
        // One initial probe from the create endpoint, then four transfer attempts.
        Assert.Equal(5, server.Requests("/f.bin").Count(r => r.Range == "bytes=0-0"));

        Assert.Equal("Failed", State(failed));
        Assert.Contains("500", (string)failed["errorMessage"]!);
    }

    [Fact]
    public async Task Deleting_a_paused_segmented_download_with_file_leaves_nothing_on_disk()
    {
        await using var server = new FileServer();
        var url = server.Serve("/f.bin", new ServedFile { Content = FileServer.RandomBytes(4 * MiB), BytesPerSecond = 256 * 1024 });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var id = Id(await CreateFile(client, url));
        await WaitFor(client, id, d => (long)d["downloadedBytes"]! > 0, "made progress");
        await client.PostAsync($"/api/downloads/{id}/pause", null);
        Assert.NotEmpty(Directory.GetFiles(app.DownloadFolder, "f.bin.part*"));

        var deleted = await client.DeleteAsync($"/api/downloads/{id}?deleteFile=true");

        Assert.True((bool)(await deleted.Content.ReadFromJsonAsync<JsonObject>())!["fileDeleted"]!);
        Assert.Empty(Directory.GetFiles(app.DownloadFolder));
    }
}
