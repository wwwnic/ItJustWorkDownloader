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
    public async Task Fifteen_links_share_three_slots_and_start_in_paste_order()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(8 * 1024 * 1024);
        var urls = Enumerable.Range(1, 15).Select(i => server.Serve($"/clip{i}.bin",
            new ServedFile { Content = content, BytesPerSecond = 64 * 1024 })).ToArray();
        using var app = new AppFactory(settings => settings["FileConnections"] = 2);
        using var client = app.CreateAuthedClient();

        var added = await Add(client, urls);
        Assert.Equal(15, added.Length);
        Assert.All(added, r => Assert.Equal("added", r.Status));
        var rows = (await List(client)).Select(x => x!.AsObject()).OrderBy(Id).ToArray();
        Assert.Equal(urls, rows.Select(d => (string)d["mediaUrl"]!));
        Assert.All(rows.Take(3), row => Assert.Equal("Downloading", State(row)));
        Assert.All(rows.Skip(3), row => Assert.Equal("Waiting", State(row)));
        await WaitFor(client, Id(rows[0]), d => (int?)d["connections"] == 2, "using two connections");
        (await client.PostAsync($"/api/downloads/{Id(rows[0])}/pause", null)).EnsureSuccessStatusCode();
        await WaitFor(client, Id(rows[3]), d => State(d) == "Downloading", "next in line");
        Assert.Equal("Waiting", State(await Get(client, Id(rows[4]))));
    }

    [Fact]
    public async Task Invalid_repeated_and_unreachable_links_do_not_stop_the_batch()
    {
        await using var server = new FileServer();
        var url = server.Serve("/download", new ServedFile { Content = [4, 5, 6] });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var rows = await Add(client, [" ", "file:///C:/bad", url, " " + url, server.BaseUrl + "/missing", url + "?v=2"], "file");
        Assert.Equal([2, 3, 4, 5, 6], rows.Select(r => r.Line));
        Assert.Equal(["invalid", "added", "repeated", "failed", "added"], rows.Select(r => r.Status));
        Assert.Equal("duplicate", (await Add(client, [url], "file"))[0].Status);
        Assert.Equal("added", (await Add(client, [url], "file", true))[0].Status);
    }

    [Fact]
    public async Task Video_pages_pick_the_best_format_and_keep_duplicate_hints()
    {
        using var app = new AppFactory();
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
        Assert.Equal(["added", "duplicate"], rows.Select(r => r.Status));
        var first = await Get(client, rows[0].Id!.Value);
        Assert.Equal("high", (string)first["formatId"]!);
        Assert.Equal("A mountain walk", (string)first["title"]!);
        Assert.Equal(600, (double)first["durationSeconds"]!);
        Assert.True((bool)first["sizeIsExact"]!);
    }
}
