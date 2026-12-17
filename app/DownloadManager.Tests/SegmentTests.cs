using DownloadManager.Tests.Support;
using static DownloadManager.Tests.FileDownloadTests;

namespace DownloadManager.Tests;

/// <summary>File Downloads split into small Segments taken in order by several connections (file-downloads 02, watch 01).</summary>
public class SegmentTests
{
    const int MiB = 1024 * 1024;

    /// <summary>Body range requests (not the first-byte probe) as (from, to).</summary>
    internal static List<(long From, long To)> BodyRanges(IEnumerable<SeenRequest> requests) =>
        requests.Where(r => r.Range is { } x && x != "bytes=0-0")
            .Select(r =>
            {
                var p = r.Range!["bytes=".Length..].Split('-');
                return (long.Parse(p[0]), long.Parse(p[1]));
            }).ToList();

    [Fact]
    public async Task Range_support_fetches_small_segments_over_eight_connections()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(8 * MiB + 12345);
        var file = new ServedFile { Content = content, BytesPerSecond = MiB };
        var url = server.Serve("/big.iso", file);
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var id = Id(await CreateFile(client, url));
        var running = await WaitFor(client, id, d => (long)d["downloadedBytes"]! > 0 && d["speedBytesPerSecond"] is not null, "showed speed");
        Assert.Equal("8 connections", (string)running["formatLabel"]!);
        Assert.Equal(8, (int)running["connections"]!);
        Assert.InRange((double)running["progressPercent"]!, 0.0, 99.9);
        Assert.Equal(content.Length, (long)running["totalBytes"]!);

        var done = await WaitSettled(client, id);
        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
        Assert.Equal(8, server.MaxInFlight("/big.iso"));
        var ranges = BodyRanges(server.Requests("/big.iso")).OrderBy(r => r.From).ToList();
        Assert.Equal(9, ranges.Count); // 1 MiB Segments
        Assert.Equal(0, ranges[0].From);
        Assert.Equal(content.Length - 1, ranges[^1].To);
        for (int i = 1; i < ranges.Count; i++) Assert.Equal(ranges[i - 1].To + 1, ranges[i].From); // no gap, no overlap
        Assert.Empty(Directory.GetFiles(app.DownloadFolder, "*.part*"));
    }

    [Fact]
    public async Task Segments_are_fetched_in_order_from_the_start()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(6 * MiB);
        var url = server.Serve("/f.bin", new ServedFile { Content = content, BytesPerSecond = 8 * MiB });
        using var app = new AppFactory(s => s["FileConnections"] = 1);
        using var client = app.CreateAuthedClient();

        var done = await WaitSettled(client, Id(await CreateFile(client, url)));

        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
        var starts = BodyRanges(server.Requests("/f.bin")).Select(r => r.From).ToList();
        Assert.Equal(Enumerable.Range(0, 6).Select(i => (long)i * MiB), starts);
        Assert.Equal(1, server.MaxInFlight("/f.bin"));
        Assert.Equal("1 connection", (string)done["formatLabel"]!);
    }

    [Theory]
    [InlineData(100_000, 1, 1)]
    [InlineData(MiB, 1, 1)]
    [InlineData(MiB + 1, 2, 2)]
    [InlineData(5 * MiB / 2, 3, 3)]
    [InlineData(20 * MiB, 20, 8)]
    [InlineData(64 * MiB, 64, 8)]
    public async Task Segments_are_one_MiB_or_more_and_connections_never_exceed_them(int size, int segments, int connections)
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(size);
        var url = server.Serve("/f.bin", new ServedFile { Content = content });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var done = await WaitSettled(client, Id(await CreateFile(client, url)));

        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
        Assert.Equal(segments, BodyRanges(server.Requests("/f.bin")).Count);
        Assert.InRange(server.MaxInFlight("/f.bin"), 1, connections);
        Assert.Equal(connections == 1 ? "1 connection" : $"{connections} connections", (string)done["formatLabel"]!);
    }

    [Fact]
    public async Task No_range_support_uses_one_connection()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(4 * MiB);
        var url = server.Serve("/f.bin", new ServedFile { Content = content, AcceptRanges = false, BytesPerSecond = 8 * MiB });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var done = await WaitSettled(client, Id(await CreateFile(client, url)));

        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
        Assert.Equal(1, server.MaxInFlight("/f.bin"));
        Assert.Equal("1 connection", (string)done["formatLabel"]!);
    }

    [Theory]
    [InlineData("https://cdn.debrid.it/file.mkv?key=123", true)]
    [InlineData("https://debrid.it/file.mkv", true)]
    [InlineData("https://notdebrid.it/file.mkv", false)]
    [InlineData("https://debrid.it.example.org/file.mkv", false)]
    public void AllDebrid_matches_only_provider_hosts(string url, bool expected)
    {
        Assert.Equal(expected, DownloadManager.App.Engine.FileEngine.IsAllDebrid(url));
    }

    [Fact]
    public async Task AllDebrid_uses_one_continuous_transfer_even_if_only_the_probe_supports_ranges()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(22 * MiB + 17);
        var url = server.Serve("/batch.mkv", new ServedFile { Content = content, RangeOnlyForProbe = true });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var id = Id(await CreateFile(client, url, referrer: "https://alldebrid.com/service/"));
        var done = await WaitSettled(client, id);
        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
        Assert.True((bool)done["usesContinuousTransfer"]!);
        Assert.Null(Assert.Single(server.Requests("/batch.mkv"), r => r.Range != "bytes=0-0").Range);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AllDebrid_recovers_from_a_cut_after_18_MiB(bool ignoresResume)
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(21 * MiB + 101);
        var url = server.Serve("/resume.mkv", new ServedFile {
            Content = content, CutBodyRequests = (1, 18 * MiB), RangeOnlyForProbe = ignoresResume, ETag = "\"stable\""
        });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var id = Id(await CreateFile(client, url, referrer: "https://www.alldebrid.com/"));
        var done = await WaitSettled(client, id);
        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
        Assert.Contains(server.Requests("/resume.mkv"), r => r.Range == $"bytes={18 * MiB}-{content.Length - 1}");
    }

    [Fact]
    public async Task Server_not_sending_the_asked_range_fails_with_a_clear_message()
    {
        await using var server = new FileServer();
        var url = server.Serve("/liar.bin", new ServedFile { Content = FileServer.RandomBytes(3 * MiB), RangeOnlyForProbe = true });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var failed = await WaitSettled(client, Id(await CreateFile(client, url)));

        Assert.Equal("Failed", State(failed));
        Assert.Contains("part of the file", (string)failed["errorMessage"]!);
    }
}
