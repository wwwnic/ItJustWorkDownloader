using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DownloadManager.Tests.Support;
using FakeYtDlp;
using static DownloadManager.Tests.FileDownloadTests;

namespace DownloadManager.Tests;

public class BatchDownloadsTests
{
    sealed record Result(int Line, string Status, long? Id);

    static async Task<Result[]> Add(HttpClient client, string[] urls, string mode = "auto", bool force = false)
    {
        var response = await client.PostAsJsonAsync("/api/downloads/batch", new { urls, mode, force });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Result[]>())!;
    }

    [Fact]
    public async Task Thirty_links_share_three_slots_and_prepare_only_three_ahead_across_pastes()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(8 * 1024 * 1024);
        var urls = Enumerable.Range(1, 30).Select(i => server.Serve($"/clip{i}.bin",
            new ServedFile { Content = content, BytesPerSecond = 64 * 1024 })).ToArray();
        const int slots = 3;
        var clock = new TestClock();
        using var app = new AppFactory(settings => settings["FileConnections"] = 2) { Clock = clock };
        using var client = app.CreateAuthedClient();

        var added = (await Add(client, urls[..2])).Concat(await Add(client, urls[2..])).ToArray();
        Assert.Equal(30, added.Length);
        Assert.All(added, r => Assert.Equal("added", r.Status));
        var rows = (await List(client)).Select(x => x!.AsObject()).OrderBy(Id).ToArray();
        Assert.Equal(urls, rows.Select(d => (string)d["mediaUrl"]!));
        for (int i = 0; i < 2 * slots; i++)
        {
            if (i > 0)
            {
                clock.Advance(TimeSpan.FromMilliseconds(1999));
                Assert.Equal("Waiting to check", (string)(await Get(client, Id(rows[i])))["waitReason"]!);
                Assert.Empty(server.Requests($"/clip{i + 1}.bin"));
                clock.Advance(TimeSpan.FromMilliseconds(1));
            }
            await WaitFor(client, Id(rows[i]), row => i < slots ? State(row) == "Downloading" :
                (string?)row["waitReason"] == "Ready", "admitted in paste order");
        }
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Empty(server.Requests("/clip7.bin"));
        Assert.Equal(3, (await List(client)).Count(row => (string?)row!["state"] == "Downloading"));
        await WaitFor(client, Id(rows[0]), d => (int?)d["connections"] == 2, "using two connections");
        (await client.PostAsync($"/api/downloads/{Id(rows[0])}/pause", null)).EnsureSuccessStatusCode();
        await WaitFor(client, Id(rows[3]), d => State(d) == "Downloading", "next in line");
        await WaitFor(client, Id(rows[6]), row => (string?)row["waitReason"] == "Ready", "seventh probe after a slot opened");

        (await client.PutAsJsonAsync("/api/settings", new { maxDownloads = 1 })).EnsureSuccessStatusCode();
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Empty(server.Requests("/clip8.bin"));
        (await client.PutAsJsonAsync("/api/settings", new { maxDownloads = 5 })).EnsureSuccessStatusCode();
        await WaitFor(client, Id(rows[7]), row => (string?)row["waitReason"] == "Ready", "lookahead grew");
        Assert.Equal(5, (await List(client)).Count(row => (string?)row!["state"] == "Downloading"));
    }

    [Fact]
    public async Task A_slow_check_does_not_block_acceptance_or_other_sites_and_can_be_cancelled()
    {
        await using var server = new FileServer();
        var direct = server.Serve("/fast.bin", new ServedFile { Content = [1, 2, 3] });
        var slow = YtDlpFake.UniqueUrl() + "?token=secret";
        var queued = YtDlpFake.UniqueUrl().Replace("fake.test", "fake.test:8443");
        YtDlpFake.Register(slow, new FakeScenario { InfoDelayMs = 60_000 });
        var clock = new TestClock();
        using var app = new AppFactory { Clock = clock };
        Result[] rows;
        using (var first = app.CreateAuthedClient())
            rows = await Add(first, [slow, queued, direct]).WaitAsync(TimeSpan.FromSeconds(10));
        using var client = app.CreateAuthedClient();
        Assert.Equal(3, (await List(client)).Count);
        await WaitFor(client, rows[2].Id!.Value, d => (string?)d["waitReason"] == "Ready", "waiting for earlier lookup");
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal("Done", State(await WaitSettled(client, rows[2].Id!.Value)));
        var checking = await Get(client, rows[0].Id!.Value);
        Assert.Equal("Checking", (string)checking["waitReason"]!);
        Assert.DoesNotContain("secret", (string)checking["title"]!);
        Assert.Equal("duplicate", (await Add(client, [slow])).Single().Status);
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal("Waiting to check", (string)(await Get(client, rows[1].Id!.Value))["waitReason"]!);
        (await client.DeleteAsync($"/api/downloads/{rows[1].Id}?deleteFile=true")).EnsureSuccessStatusCode();
        (await client.PostAsync($"/api/downloads/{rows[0].Id}/pause", null)).EnsureSuccessStatusCode();
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Empty(YtDlpFake.Calls(queued));
        Assert.Equal("Paused", State(await Get(client, rows[0].Id!.Value)));
        Assert.Equal(2, (await List(client)).Count);
    }

    [Fact]
    public async Task Thirty_direct_files_complete_with_intact_ranges()
    {
        await using var server = new FileServer();
        var bytes = FileServer.RandomBytes(3 * 1024 * 1024);
        var urls = Enumerable.Range(1, 30).Select(i => server.Serve($"/file{i}.bin",
            new ServedFile { Content = bytes })).ToArray();
        var clock = new TestClock();
        using var app = new AppFactory(settings => settings["FileConnections"] = 3) { Clock = clock };
        using var client = app.CreateAuthedClient();
        var accepted = await Add(client, urls);
        Assert.Equal(30, accepted.Length);
        foreach (var item in accepted)
        {
            var done = await WaitSettled(client, item.Id!.Value);
            Assert.Equal("Done", State(done));
            Assert.True(bytes.AsSpan().SequenceEqual(File.ReadAllBytes((string)done["filePath"]!)));
            Assert.Contains(server.Requests($"/file{item.Line}.bin"), r => r.Range?.StartsWith("bytes=2097152-") == true);
            clock.Advance(TimeSpan.FromSeconds(2));
        }
    }

    [Fact]
    public async Task Unchecked_direct_file_is_paused_at_restart_and_uses_saved_mode_on_resume()
    {
        await using var server = new FileServer();
        var first = server.Serve("/first", new ServedFile { Content = [1] });
        var second = server.Serve("/second", new ServedFile { Content = [2] });
        using var folder = new AppFactory();
        long id;
        using (var app = new AppFactory(writeSettings: false, rootDir: folder.RootDir) { Clock = new TestClock() })
        using (var client = app.CreateAuthedClient())
        {
            var rows = await Add(client, [first, second], "file");
            id = rows[1].Id!.Value;
            Assert.Equal("Done", State(await WaitSettled(client, rows[0].Id!.Value)));
        }
        using var restarted = new AppFactory(writeSettings: false, rootDir: folder.RootDir);
        using var after = restarted.CreateAuthedClient();
        Assert.Equal("Paused", State(await Get(after, id)));
        Assert.Empty(server.Requests("/second"));
        (await after.PostAsync($"/api/downloads/{id}/resume", null)).EnsureSuccessStatusCode();
        Assert.Equal("Done", State(await WaitSettled(after, id)));
        Assert.Equal(new byte[] { 2 }, await File.ReadAllBytesAsync(Path.Combine(folder.DownloadFolder, "second")));
    }

    [Fact]
    public async Task Invalid_repeated_and_unreachable_links_do_not_stop_the_batch()
    {
        await using var server = new FileServer();
        var url = server.Serve("/download", new ServedFile { Content = [4, 5, 6] });
        var clock = new TestClock();
        using var app = new AppFactory { Clock = clock };
        using var client = app.CreateAuthedClient();
        var rows = await Add(client, [" ", "file:///C:/bad", url, " " + url, server.BaseUrl + "/missing", url + "?v=2"], "file");
        Assert.Equal([2, 3, 4, 5, 6], rows.Select(r => r.Line));
        Assert.Equal(["invalid", "added", "repeated", "added", "added"], rows.Select(r => r.Status));
        Assert.Equal("Done", State(await WaitSettled(client, rows[1].Id!.Value)));
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal("Failed", State(await WaitSettled(client, rows[3].Id!.Value)));
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal("Done", State(await WaitSettled(client, rows[4].Id!.Value)));
        Assert.Equal("duplicate", (await Add(client, [url], "file"))[0].Status);
        Assert.Equal("added", (await Add(client, [url], "file", true))[0].Status);
    }

    [Fact]
    public async Task Video_pages_pick_the_best_format_and_keep_duplicate_hints()
    {
        var clock = new TestClock();
        using var app = new AppFactory { Clock = clock };
        using var client = app.CreateAuthedClient();
        var links = new[] { YtDlpFake.UniqueUrl(), YtDlpFake.UniqueUrl() };
        foreach (var url in links)
            YtDlpFake.Register(url, new FakeScenario
            {
                Info = JsonNode.Parse("""
                    {"title":"A mountain walk","duration":600,"formats":[
                      {"format_id":"low","height":360},
                      {"format_id":"high","height":1080,"filesize":1234567}]}
                    """)!.AsObject(),
                Download = new FakeDownload { End = FakeEnd.Hang }
            });
        var rows = await Add(client, links);
        Assert.Equal(["added", "added"], rows.Select(r => r.Status));
        var first = await WaitFor(client, rows[0].Id!.Value, d => State(d) == "Downloading", "started");
        clock.Advance(TimeSpan.FromSeconds(2));
        var warning = await WaitSettled(client, rows[1].Id!.Value);
        Assert.True((bool)warning["duplicateWarning"]!);
        Assert.Contains("Possible duplicate", (string)warning["errorMessage"]!);
        (await client.PostAsync($"/api/downloads/{Id(warning)}/force", null)).EnsureSuccessStatusCode();
        await WaitFor(client, Id(warning), d => State(d) == "Downloading", "forced without a second check");
        Assert.Equal("high", (string)first["formatId"]!);
        Assert.Equal("A mountain walk", (string)first["title"]!);
        Assert.Equal(600, (double)first["durationSeconds"]!);
        Assert.True((bool)first["sizeIsExact"]!);
    }
}
