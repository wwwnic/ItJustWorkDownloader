using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using DownloadManager.Tests.Support;
using FakeYtDlp;
using static DownloadManager.Tests.FileDownloadTests;

namespace DownloadManager.Tests;

/// <summary>Connection settings and a Download's own number (watch-while-downloading 01).</summary>
public class ConnectionsTests
{
    const int MiB = 1024 * 1024;

    static async Task<JsonObject> GetSettings(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonObject>("/api/settings"))!;

    [Fact]
    public async Task Settings_start_at_eight_for_files_and_three_for_streams()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var s = await GetSettings(client);

        Assert.Equal(8, (int)s["fileConnections"]!);
        Assert.Equal(3, (int)s["streamConnections"]!);
        Assert.Equal("", (string)s["vlcPath"]!);
        Assert.Equal(1, (int)s["minConnections"]!);
        Assert.Equal(16, (int)s["maxConnections"]!);
    }

    [Fact]
    public async Task Changed_settings_are_saved_and_survive_a_restart()
    {
        var root = Path.Combine(Path.GetTempPath(), "dm-tests", Guid.NewGuid().ToString("N"));
        try
        {
            using (var first = new AppFactory(rootDir: root))
            using (var client = first.CreateAuthedClient())
            {
                var response = await client.PutAsJsonAsync("/api/settings", new { fileConnections = 12, streamConnections = 6, vlcPath = " C:\\VLC\\vlc.exe " });
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var saved = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
                Assert.Equal(12, (int)saved["fileConnections"]!);
                Assert.Equal("C:\\VLC\\vlc.exe", (string)saved["vlcPath"]!);
                using var doc = JsonDocument.Parse(File.ReadAllText(first.SettingsPath));
                Assert.Equal(6, doc.RootElement.GetProperty("StreamConnections").GetInt32());
                Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("Token").GetString()));
            }

            using var second = new AppFactory(writeSettings: false, rootDir: root);
            using var again = second.CreateAuthedClient();
            var s = await GetSettings(again);
            Assert.Equal(12, (int)s["fileConnections"]!);
            Assert.Equal(6, (int)s["streamConnections"]!);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(17)]
    public async Task Settings_outside_one_to_sixteen_are_refused(int n)
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var response = await client.PutAsJsonAsync("/api/settings", new { fileConnections = n });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(8, (int)(await GetSettings(client))["fileConnections"]!);
    }

    [Fact]
    public async Task Settings_need_the_token()
    {
        using var app = new AppFactory();
        using var client = app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/settings")).StatusCode);
    }

    [Fact]
    public async Task Settings_file_values_out_of_range_are_brought_back_in()
    {
        using var app = new AppFactory(s => { s["FileConnections"] = 99; s["StreamConnections"] = -4; });
        using var client = app.CreateAuthedClient();

        var s = await GetSettings(client);

        Assert.Equal(16, (int)s["fileConnections"]!);
        Assert.Equal(1, (int)s["streamConnections"]!);
    }

    [Fact]
    public async Task File_downloads_use_the_file_connections_setting()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(12 * MiB);
        var url = server.Serve("/f.bin", new ServedFile { Content = content, BytesPerSecond = 4 * MiB });
        using var app = new AppFactory(s => s["FileConnections"] = 3);
        using var client = app.CreateAuthedClient();

        var done = await WaitSettled(client, Id(await CreateFile(client, url)));

        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
        Assert.Equal(3, server.MaxInFlight("/f.bin"));
        Assert.Equal("3 connections", (string)done["formatLabel"]!);
        Assert.Null(done["connections"]); // only while it downloads
    }

    [Fact]
    public async Task A_downloads_own_number_applies_at_once_and_is_kept()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(24 * MiB);
        var file = new ServedFile { Content = content, BytesPerSecond = MiB };
        var url = server.Serve("/f.bin", file);
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var id = Id(await CreateFile(client, url));
        await WaitFor(client, id, d => (int?)d["connections"] == 8, "8 connections");

        var response = await client.PostAsJsonAsync($"/api/downloads/{id}/connections", new { connections = 2 });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, (int)(await response.Content.ReadFromJsonAsync<JsonObject>())!["connectionsOverride"]!);

        var slower = await WaitFor(client, id, d => (int?)d["connections"] == 2, "2 connections", seconds: 10);
        Assert.Equal("2 connections", (string)slower["formatLabel"]!);
        var before = server.Requests("/f.bin").Count;
        await Task.Delay(1500);
        Assert.InRange(server.InFlight("/f.bin"), 1, 2);

        file.BytesPerSecond = null;
        var done = await WaitSettled(client, id);
        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
        Assert.Equal(2, (int)done["connectionsOverride"]!);

        var cleared = await client.PostAsJsonAsync($"/api/downloads/{id}/connections", new { connections = (int?)null });
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Null((await cleared.Content.ReadFromJsonAsync<JsonObject>())!["connectionsOverride"]);
        Assert.True(server.Requests("/f.bin").Count > before);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(17)]
    public async Task A_downloads_own_number_outside_one_to_sixteen_is_refused(int n)
    {
        await using var server = new FileServer();
        var url = server.Serve("/f.bin", new ServedFile { Content = FileServer.RandomBytes(1000) });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var id = Id(await CreateFile(client, url));

        var response = await client.PostAsJsonAsync($"/api/downloads/{id}/connections", new { connections = n });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Connections_of_an_unknown_download_is_404()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var response = await client.PostAsJsonAsync("/api/downloads/424242/connections", new { connections = 4 });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Videos_pass_the_stream_connections_to_yt_dlp_or_their_own_number()
    {
        using var app = new AppFactory(s => s["StreamConnections"] = 5);
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario { Download = new FakeDownload { Ext = "mp4", TotalBytes = 1000, ProgressSteps = 2, StepDelayMs = 1 } });
        var first = await client.PostAsJsonAsync("/api/downloads", new { pageUrl = url, formatId = "18", title = "A" });
        var firstId = Id((await first.Content.ReadFromJsonAsync<JsonObject>())!);
        await WaitSettled(client, firstId);
        var argv = YtDlpFake.Calls(url).Single();
        Assert.Equal("5", argv[Array.IndexOf(argv, "--concurrent-fragments") + 1]);

        // A Download's own number: a failed one retried with 11.
        var url2 = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url2, new FakeScenario { Download = new FakeDownload { Ext = "mp4", TotalBytes = 1000, ProgressSteps = 2, StepDelayMs = 1, End = FakeEnd.Failure } });
        var second = await client.PostAsJsonAsync("/api/downloads", new { pageUrl = url2, formatId = "18", title = "B" });
        var secondId = Id((await second.Content.ReadFromJsonAsync<JsonObject>())!);
        Assert.Equal("Failed", State(await WaitSettled(client, secondId)));
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"/api/downloads/{secondId}/connections", new { connections = 11 })).StatusCode);
        YtDlpFake.Register(url2, new FakeScenario { Download = new FakeDownload { Ext = "mp4", TotalBytes = 1000, ProgressSteps = 2, StepDelayMs = 1 } });
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/downloads/{secondId}/retry", null)).StatusCode);
        Assert.Equal("Done", State(await WaitSettled(client, secondId)));
        var retried = YtDlpFake.Calls(url2).Last();
        Assert.Equal("11", retried[Array.IndexOf(retried, "--concurrent-fragments") + 1]);
    }
}
