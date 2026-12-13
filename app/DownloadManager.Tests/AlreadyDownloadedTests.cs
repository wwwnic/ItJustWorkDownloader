using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DownloadManager.App.Downloads;
using DownloadManager.Tests.Support;
using FakeYtDlp;
using Microsoft.Data.Sqlite;
using static DownloadManager.Tests.FileDownloadTests;

namespace DownloadManager.Tests;

/// <summary>
/// The one "already downloaded" check, videos and files alike (already-downloaded 01), for what you still have:
/// a row in the Download List, Done ones only while their file is on disk (only-what-i-have).
/// </summary>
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_deleted_download_is_forgotten_with_or_without_its_file(bool deleteFile)
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = NewVideoUrl();
        var first = await Video(client, url);
        Assert.Equal("Done", State(await WaitSettled(client, Id(first))));
        Assert.Equal(HttpStatusCode.OK, (await client.DeleteAsync($"/api/downloads/{Id(first)}?deleteFile={deleteFile}")).StatusCode);

        var again = await client.PostAsJsonAsync("/api/downloads", new { pageUrl = url, formatId = "18" });

        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
    }

    [Fact]
    public async Task A_done_download_you_still_have_answers_with_its_date_and_file()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var url = NewVideoUrl();
        var first = await Video(client, url);
        var done = await WaitSettled(client, Id(first));

        var again = await client.PostAsJsonAsync("/api/downloads", new { pageUrl = url, formatId = "22", title = "Other" });

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var body = await Json(again);
        Assert.Equal("duplicate", (string)body["error"]!);
        Assert.Equal("You already have this", (string)body["message"]!);
        Assert.Equal(Id(first), (long)body["download"]!["id"]!);
        var previous = body["previous"]!.AsObject();
        Assert.Equal("Clip", (string)previous["title"]!);
        Assert.True((bool)previous["inList"]!);
        Assert.True((bool)previous["fileExists"]!);
        Assert.Equal(Path.GetFileName((string)done["filePath"]!), (string)previous["fileName"]!);
        Assert.Equal(DateTimeOffset.Parse((string)first["createdAt"]!), DateTimeOffset.Parse((string)previous["downloadedAt"]!));
    }

    [Fact]
    public async Task A_done_download_whose_file_was_deleted_outside_the_app_does_not_count()
    {
        await using var server = new FileServer();
        var url = server.Serve("/gone.bin", new ServedFile { Content = FileServer.RandomBytes(1000) });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var done = await WaitSettled(client, Id(await CreateFile(client, url)));
        Assert.Equal("Done", State(done));
        File.Delete((string)done["filePath"]!); // removed in Explorer: you no longer have it

        var again = await PostFile(client, new { url, fileName = "gone.bin" });

        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.Equal(2, (await List(client)).Count);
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

    [Fact]
    public async Task An_older_database_keeps_what_is_still_listed_and_forgets_deleted_rows()
    {
        var root = Path.Combine(Path.GetTempPath(), "dm-tests", Guid.NewGuid().ToString("N"));
        await using var server = new FileServer();
        var signed = server.Serve("/cdn/sig1/a.bin", new ServedFile { Content = FileServer.RandomBytes(100) });
        const string link = "https://site.test/download/7";
        const string deletedUrl = "https://site.test/watch?v=deleted-long-ago";
        var videoUrl = NewVideoUrl();
        long fileId, videoId;
        try
        {
            using (var app = new AppFactory(rootDir: root))
            using (var client = app.CreateAuthedClient())
            {
                var file = await PostFile(client, new { url = signed, linkUrl = link });
                Assert.Equal(HttpStatusCode.Created, file.StatusCode);
                fileId = Id(await Json(file));
                videoId = Id(await WaitSettled(client, Id(await Video(client, videoUrl))));
                await WaitSettled(client, fileId);
            }
            // The database as the Download History left it: no duplicate_key column, keys in a history table (the
            // file by its link), plus an entry of a row deleted long ago.
            using (var c = new SqliteConnection($"Data Source={Path.Combine(root, DownloadStore.FileName)};Pooling=False"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = $"""
                    DROP INDEX downloads_duplicate;
                    ALTER TABLE downloads DROP COLUMN duplicate_key;
                    CREATE TABLE history (id INTEGER PRIMARY KEY AUTOINCREMENT, download_id INTEGER NULL, key TEXT NOT NULL,
                        title TEXT NOT NULL, file_path TEXT NULL, created_at TEXT NOT NULL);
                    INSERT INTO history (download_id, key, title, created_at) VALUES ({fileId}, '{link}', 'a.bin', '2026-12-01T00:00:00Z');
                    INSERT INTO history (download_id, key, title, created_at) VALUES (NULL, '{deletedUrl}', 'Old', '2026-10-01T00:00:00Z');
                    """;
                cmd.ExecuteNonQuery();
            }

            using var restarted = new AppFactory(writeSettings: false, rootDir: root);
            using var again = restarted.CreateAuthedClient();

            var fileAgain = await PostFile(again, new { url = signed + "?other-signature", linkUrl = link });
            Assert.Equal(HttpStatusCode.Conflict, fileAgain.StatusCode);
            Assert.Equal(fileId, (long)(await Json(fileAgain))["download"]!["id"]!);
            var videoAgain = await again.PostAsJsonAsync("/api/downloads", new { pageUrl = videoUrl, formatId = "18" });
            Assert.Equal(HttpStatusCode.Conflict, videoAgain.StatusCode); // no history entry: keyed from the row itself
            Assert.Equal(videoId, (long)(await Json(videoAgain))["download"]!["id"]!);
            var deletedAgain = await again.PostAsJsonAsync("/api/downloads", new { pageUrl = deletedUrl, formatId = "18" });
            Assert.Equal(HttpStatusCode.Created, deletedAgain.StatusCode);
            using var check = new SqliteConnection($"Data Source={Path.Combine(root, DownloadStore.FileName)};Pooling=False");
            check.Open();
            using var tables = check.CreateCommand();
            tables.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name = 'history'";
            Assert.Equal(0L, (long)tables.ExecuteScalar()!);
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
        await CreateFile(client, url); // like a row from before the check: no link

        var again = await PostFile(client, new { url, linkUrl = "https://site.test/get/old" });

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }
}
