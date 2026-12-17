using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DownloadManager.App.Playback;
using DownloadManager.Tests.Support;
using static DownloadManager.Tests.FileDownloadTests;
using static DownloadManager.Tests.SegmentTests;

namespace DownloadManager.Tests;

/// <summary>Watching a File Download while it downloads (watch-while-downloading 02).</summary>
public class PlaybackTests
{
    const int MiB = 1024 * 1024;

    static async Task<byte[]> GetRange(HttpClient client, string url, long from, long? to, HttpStatusCode expect = HttpStatusCode.PartialContent,
        TimeSpan? timeout = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Range = new RangeHeaderValue(from, to);
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(30));
        using var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        Assert.Equal(expect, response.StatusCode);
        return await response.Content.ReadAsByteArrayAsync(cts.Token);
    }

    static byte[] Slice(byte[] content, long from, long to) => content.AsSpan((int)from, (int)(to - from + 1)).ToArray();

    [Fact]
    public async Task A_video_file_can_be_read_while_it_downloads()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(8 * MiB);
        var file = new ServedFile { Content = content, BytesPerSecond = MiB };
        var url = server.Serve("/movie.mp4", file);
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var id = Id(await CreateFile(client, url, fileName: "movie.mp4"));

        var running = await WaitFor(client, id, d => d["playable"]?.GetValue<bool>() == true, "playable");
        Assert.Equal("Downloading", State(running));
        var playUrl = (string)running["playUrl"]!;
        Assert.Matches(@"^/play/[0-9a-f]{32}/\d+/file/movie\.mp4$", playUrl);
        Assert.Contains("play", running["actions"]!.AsArray().Select(a => (string)a!));

        using var player = app.CreateClient(); // no token: players can't send it
        var first = await GetRange(player, playUrl, 0, 1023);
        Assert.Equal(Slice(content, 0, 1023), first);

        // The whole file, as a player reads it from the start: waits for each byte to arrive.
        using var whole = new HttpRequestMessage(HttpMethod.Get, playUrl);
        using var response = await player.SendAsync(whole, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(content.Length, response.Content.Headers.ContentLength);
        Assert.Equal("video/mp4", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("bytes", response.Headers.AcceptRanges.Single());
        Assert.Equal(content, await response.Content.ReadAsByteArrayAsync());

        var buffered = (await Get(client, id))["buffered"]!.AsArray();
        Assert.NotEmpty(buffered);
        Assert.Equal(0.0, (double)buffered[0]![0]!);
    }

    [Fact]
    public async Task Reading_far_ahead_moves_the_connections_there_then_the_rest_is_filled()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(16 * MiB);
        var file = new ServedFile { Content = content, BytesPerSecond = 256 * 1024 };
        var url = server.Serve("/movie.mkv", file);
        using var app = new AppFactory(s => s["FileConnections"] = 2);
        using var client = app.CreateAuthedClient();
        var id = Id(await CreateFile(client, url, fileName: "movie.mkv"));
        var playUrl = (string)(await WaitFor(client, id, d => d["playable"]?.GetValue<bool>() == true, "playable"))["playUrl"]!;
        using var player = app.CreateClient();

        var jump = 12L * MiB;
        var started = server.Requests("/movie.mkv").Count;
        var ahead = await GetRange(player, playUrl, jump, jump + 300_000, timeout: TimeSpan.FromSeconds(20));
        Assert.Equal(Slice(content, jump, jump + 300_000), ahead);
        var afterJump = BodyRanges(server.Requests("/movie.mkv").Skip(started)).Select(r => r.From).ToList();
        // The piece the player wants is among the first asked after the jump (two connections take pieces at once).
        Assert.Contains(jump, afterJump.Take(2));
        var buffered = (await Get(client, id))["buffered"]!.AsArray().Select(r => ((double)r![0]!, (double)r[1]!)).ToList();
        Assert.Contains(buffered, r => r.Item1 <= 0.75 && r.Item2 > 0.75); // 12/16 is on disk
        Assert.True(buffered.Count >= 2, "a gap between the start and the jump");

        file.BytesPerSecond = null;
        var done = await WaitSettled(client, id);
        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
    }

    [Fact]
    public async Task A_finished_download_is_served_from_its_file_with_ranges()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(3 * MiB);
        var url = server.Serve("/song.mp3", new ServedFile { Content = content });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var done = await WaitSettled(client, Id(await CreateFile(client, url, fileName: "song.mp3")));
        Assert.True((bool)done["playable"]!);
        Assert.Equal(1.0, (double)done["buffered"]![0]![1]!);
        using var player = app.CreateClient();

        var tail = await GetRange(player, (string)done["playUrl"]!, 2 * MiB, null);

        Assert.Equal(Slice(content, 2 * MiB, content.Length - 1), tail);
    }

    [Fact]
    public async Task A_wrong_key_or_another_downloads_key_is_404()
    {
        await using var server = new FileServer();
        var url = server.Serve("/a.mp4", new ServedFile { Content = FileServer.RandomBytes(1000) });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var a = await WaitSettled(client, Id(await CreateFile(client, url, fileName: "a.mp4")));
        var b = await WaitSettled(client, Id(await CreateFile(client, url, fileName: "b.mp4", force: true)));
        using var player = app.CreateClient();
        var aUrl = (string)a["playUrl"]!;
        var bId = (long)b["id"]!;

        Assert.Equal(HttpStatusCode.OK, (await player.GetAsync(aUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync(aUrl.Replace($"/{(long)a["id"]!}/", $"/{bId}/"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync("/play/00000000000000000000000000000000/" + (long)a["id"]! + "/file/a.mp4")).StatusCode);
    }

    [Fact]
    public async Task Play_opens_the_finished_file_directly()
    {
        await using var server = new FileServer();
        var url = server.Serve("/clip.mp4", new ServedFile { Content = FileServer.RandomBytes(MiB) });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var id = Id(await CreateFile(client, url, fileName: "My clip.mp4"));
        var done = await WaitSettled(client, id);
        Assert.Equal("Done", State(done));

        var response = await client.PostAsync($"/api/downloads/{id}/play", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var opened = Assert.Single(app.Player.Opened);
        Assert.Null(opened.Slave);
        Assert.Null(opened.Title);
        Assert.Equal((string)done["filePath"]!, opened.Url);
    }

    [Fact]
    public async Task Play_starts_vlc_on_the_link()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(4 * MiB);
        var url = server.Serve("/clip.webm", new ServedFile { Content = content, BytesPerSecond = MiB });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var created = await CreateFile(client, url, fileName: "clip.webm");

        var response = await client.PostAsync($"/api/downloads/{Id(created)}/play", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        var opened = Assert.Single(app.Player.Opened);
        Assert.Equal((string)body["playUrl"]!, opened.Url);
        Assert.Matches(@"^http://127\.0\.0\.1(:\d+)?/play/[0-9a-f]{32}/\d+/file/clip\.webm$", opened.Url);
        Assert.Null(opened.Slave);
    }

    [Fact]
    public async Task Play_respects_the_download_limit()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(4 * MiB);
        var url = server.Serve("/clip.mp4", new ServedFile { Content = content, BytesPerSecond = 512 * 1024 });
        var hang = server.Serve("/hang.bin", new ServedFile { Content = FileServer.RandomBytes(64 * MiB), BytesPerSecond = 1024 });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var id = Id(await CreateFile(client, url, fileName: "clip.mp4"));
        await WaitFor(client, id, d => State(d) == "Downloading", "started");
        await client.PostAsync($"/api/downloads/{id}/pause", null);
        for (int i = 0; i < 3; i++) await CreateFile(client, hang, fileName: $"busy{i}.bin", force: true); // every slot taken

        var response = await client.PostAsync($"/api/downloads/{id}/play", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("Paused", State(await Get(client, id)));
        Assert.Empty(app.Player.Opened);
        await client.PutAsJsonAsync("/api/settings", new { maxDownloads = 4 });
        response = await client.PostAsync($"/api/downloads/{id}/play", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Downloading", State(await Get(client, id)));
        Assert.Single(app.Player.Opened);
    }

    [Fact]
    public async Task Play_without_vlc_says_so_and_gives_the_link()
    {
        await using var server = new FileServer();
        var url = server.Serve("/clip.mp4", new ServedFile { Content = FileServer.RandomBytes(1000) });
        using var app = new AppFactory();
        app.Player.Installed = false;
        using var client = app.CreateAuthedClient();
        var done = await WaitSettled(client, Id(await CreateFile(client, url, fileName: "clip.mp4")));

        var response = await client.PostAsync($"/api/downloads/{Id(done)}/play", null);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("vlc_not_found", (string)body["error"]!);
        Assert.EndsWith((string)done["playUrl"]!, (string)body["playUrl"]!);
        Assert.Empty(app.Player.Opened);
    }

    [Fact]
    public async Task Files_that_are_not_media_have_no_play()
    {
        await using var server = new FileServer();
        var url = server.Serve("/a.zip", new ServedFile { Content = FileServer.RandomBytes(1000) });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var done = await WaitSettled(client, Id(await CreateFile(client, url, fileName: "a.zip")));

        Assert.False((bool)done["playable"]!);
        Assert.DoesNotContain("play", done["actions"]!.AsArray().Select(a => (string)a!));
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/downloads/{Id(done)}/play", null)).StatusCode);
    }

    [Fact]
    public async Task Play_of_an_unknown_download_is_404()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/downloads/424242/play", null)).StatusCode);
    }

    [Theory]
    [InlineData("", 100, 0, 99, false)]
    [InlineData("bytes=10-19", 100, 10, 19, true)]
    [InlineData("bytes=90-", 100, 90, 99, true)]
    [InlineData("bytes=-5", 100, 95, 99, true)]
    [InlineData("bytes=50-500", 100, 50, 99, true)]
    [InlineData("bytes=100-", 100, -1, -1, true)]
    [InlineData("bytes=1-2,5-6", 100, 0, 99, false)]
    public void Range_headers(string header, long size, long from, long to, bool partial)
    {
        Assert.Equal((from, to, partial), PlaybackEndpoints.ParseRange(header, size));
    }
}
