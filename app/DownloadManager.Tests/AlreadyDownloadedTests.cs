using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DownloadManager.App.Downloads;
using DownloadManager.Tests.Support;
using FakeYtDlp;
using Microsoft.Data.Sqlite;
using static DownloadManager.Tests.FileDownloadTests;

namespace DownloadManager.Tests;

/// <summary>The one "already downloaded" check (already-downloaded 01): Download History, videos and files alike.</summary>
public class AlreadyDownloadedTests
{
    static async Task<JsonObject> Json(HttpResponseMessage r) => (await r.Content.ReadFromJsonAsync<JsonObject>())!;

    static async Task<JsonObject> Video(HttpClient client, string pageUrl, bool force = false)
    {
        var r = await client.PostAsJsonAsync("/api/downloads", new { pageUrl, formatId = "18", title = "Clip", force });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return await Json(r);
    }

    static string NewVideoUrl()
    {
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario { Download = new FakeDownload { TotalBytes = 10, ProgressSteps = 1, StepDelayMs = 1 } });
        return url;
    }

    [Fact]
    public async Task A_deleted_video_still_counts_with_its_date_and_its_file_on_disk()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = NewVideoUrl();
        var first = await Video(client, url);
        var done = await WaitSettled(client, Id(first));
        Assert.Equal("Done", State(done));
        Assert.Equal(HttpStatusCode.OK, (await client.DeleteAsync($"/api/downloads/{Id(first)}")).StatusCode);

        var again = await client.PostAsJsonAsync("/api/downloads", new { pageUrl = url, formatId = "22", title = "Other" });

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var body = await Json(again);
        Assert.Equal("duplicate", (string)body["error"]!);
        Assert.Null(body["download"]);
        var previous = body["previous"]!.AsObject();
        Assert.Equal("Clip", (string)previous["title"]!);
        Assert.False((bool)previous["inList"]!);
        Assert.True((bool)previous["fileExists"]!);
        Assert.Equal(Path.GetFileName((string)done["filePath"]!), (string)previous["fileName"]!);
        Assert.Equal(DateTimeOffset.Parse((string)first["createdAt"]!), DateTimeOffset.Parse((string)previous["downloadedAt"]!));
        Assert.Empty(await List(client));
    }

    [Fact]
    public async Task Deleted_with_its_file_says_the_file_is_gone_and_force_downloads_again()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = NewVideoUrl();
        var first = await Video(client, url);
        await WaitSettled(client, Id(first));
        await client.DeleteAsync($"/api/downloads/{Id(first)}?deleteFile=true");

        var again = await client.PostAsJsonAsync("/api/downloads", new { pageUrl = url, formatId = "18" });

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.False((bool)(await Json(again))["previous"]!["fileExists"]!);
        var forced = await Video(client, url, force: true);
        Assert.Equal("Done", State(await WaitSettled(client, Id(forced))));
    }

    [Fact]
    public async Task A_video_still_in_the_list_answers_with_its_row()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = NewVideoUrl();
        var first = await Video(client, url);

        var again = await Json(await client.PostAsJsonAsync("/api/downloads", new { pageUrl = url, formatId = "18" }));

        Assert.Equal(Id(first), (long)again["download"]!["id"]!);
        Assert.True((bool)again["previous"]!["inList"]!);
    }

    [Fact]
    public async Task A_file_taken_over_twice_is_409_and_force_takes_it()
    {
        await using var server = new FileServer();
        var url = server.Serve("/setup.exe", new ServedFile { Content = FileServer.RandomBytes(1000) });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var first = await CreateFile(client, url);
        await WaitSettled(client, Id(first));

        var again = await PostFile(client, new { url, fileName = "setup.exe" });

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var body = await Json(again);
        Assert.Equal("duplicate", (string)body["error"]!);
        Assert.Equal(Id(first), (long)body["download"]!["id"]!);
        Assert.Equal("setup.exe", (string)body["previous"]!["title"]!);
        Assert.True((bool)body["previous"]!["fileExists"]!);
        Assert.Single(await List(client));

        var forced = await PostFile(client, new { url, fileName = "setup.exe", force = true });
        Assert.Equal(HttpStatusCode.Created, forced.StatusCode);
        Assert.Equal(2, (await List(client)).Count);
    }

    [Fact]
    public async Task The_link_is_the_key_not_the_final_signed_address()
    {
        await using var server = new FileServer();
        var signedA = server.Serve("/cdn/sig1/a.bin", new ServedFile { Content = FileServer.RandomBytes(100) });
        var signedB = server.Serve("/cdn/sig2/a.bin", new ServedFile { Content = FileServer.RandomBytes(100) });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        const string link = "https://site.test/download/42";

        Assert.Equal(HttpStatusCode.Created, (await PostFile(client, new { url = signedA, linkUrl = link })).StatusCode);
        var again = await PostFile(client, new { url = signedB, linkUrl = link + "#start" });
        var other = await PostFile(client, new { url = signedB, linkUrl = "https://site.test/download/43" });

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
    }

    [Fact]
    public async Task A_double_click_creates_one_download()
    {
        await using var server = new FileServer();
        var url = server.Serve("/big.bin", new ServedFile { Content = FileServer.RandomBytes(1000) });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var videoUrl = NewVideoUrl();

        var files = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => PostFile(client, new { url })));
        var videos = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            client.PostAsJsonAsync("/api/downloads", new { pageUrl = videoUrl, formatId = "18" })));

        Assert.Single(files, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(3, files.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Single(videos, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(3, videos.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(2, (await List(client)).Count);
    }

    [Fact]
    public async Task A_video_and_a_file_at_the_same_address_are_the_same_thing()
    {
        await using var server = new FileServer();
        var url = server.Serve("/clip.mp4", new ServedFile { Content = FileServer.RandomBytes(1000) });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        await CreateFile(client, url);

        var video = await client.PostAsJsonAsync("/api/downloads", new { mediaUrl = url, formatId = "best" });

        Assert.Equal(HttpStatusCode.Conflict, video.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rows_from_before_the_upgrade_are_remembered(bool dropTable)
    {
        var root = Path.Combine(Path.GetTempPath(), "dm-tests", Guid.NewGuid().ToString("N"));
        var url = NewVideoUrl();
        long id;
        try
        {
            using (var app = new AppFactory(rootDir: root))
            using (var client = app.CreateAuthedClient())
                id = Id(await WaitSettled(client, Id(await Video(client, url))));
            // An older database: no Download History table yet.
            using (var c = new SqliteConnection($"Data Source={Path.Combine(root, DownloadStore.FileName)};Pooling=False"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = dropTable ? "DROP TABLE history" : "DELETE FROM history"; // older database / first start cut short
                cmd.ExecuteNonQuery();
            }

            using var restarted = new AppFactory(writeSettings: false, rootDir: root);
            using var again = restarted.CreateAuthedClient();
            var answer = await again.PostAsJsonAsync("/api/downloads", new { pageUrl = url, formatId = "18" });

            Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode);
            Assert.Equal(id, (long)(await Json(answer))["download"]!["id"]!);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task A_download_that_never_finished_is_forgotten_with_its_row()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, new FakeScenario { Download = new FakeDownload { StepDelayMs = 1, End = FakeEnd.Failure } });
        var first = await Video(client, url);
        Assert.Equal("Failed", State(await WaitSettled(client, Id(first))));
        var stillListed = await client.PostAsJsonAsync("/api/downloads", new { pageUrl = url, formatId = "18" });
        Assert.Equal(HttpStatusCode.Conflict, stillListed.StatusCode); // in the list: still says so (Failed)

        await client.DeleteAsync($"/api/downloads/{Id(first)}");

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/downloads", new { pageUrl = url, formatId = "18" })).StatusCode);
    }

    [Fact]
    public async Task A_repeat_click_on_a_file_answers_without_probing_the_server_again()
    {
        await using var server = new FileServer();
        var url = server.Serve("/once.bin", new ServedFile { Content = FileServer.RandomBytes(1000) });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        await WaitSettled(client, Id(await CreateFile(client, url)));
        var seen = server.Requests("/once.bin").Count;

        var again = await PostFile(client, new { url, linkUrl = url });

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(seen, server.Requests("/once.bin").Count);
    }

    [Fact]
    public async Task A_file_remembered_by_its_address_is_found_from_a_new_link()
    {
        await using var server = new FileServer();
        var url = server.Serve("/old.bin", new ServedFile { Content = FileServer.RandomBytes(100) });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        await CreateFile(client, url); // like a row from before the Download History: no link

        var again = await PostFile(client, new { url, linkUrl = "https://site.test/get/old" });

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }
}
