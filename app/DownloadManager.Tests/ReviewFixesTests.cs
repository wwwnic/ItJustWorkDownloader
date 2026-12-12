using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DownloadManager.App.Downloads;
using DownloadManager.Tests.Support;
using FakeYtDlp;
using Microsoft.Data.Sqlite;
using static DownloadManager.Tests.FileDownloadTests;

namespace DownloadManager.Tests;

/// <summary>Fixes from the code review of the File Downloads work.</summary>
public class ReviewFixesTests
{
    const int MiB = 1024 * 1024;

    static async Task<JsonObject> CreateVideo(HttpClient client, string title, FakeEnd end = FakeEnd.Success)
    {
        var page = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(page, new FakeScenario
        {
            Download = new FakeDownload { TotalBytes = 1000, ProgressSteps = 2, StepDelayMs = 1, End = end },
        });
        var response = await client.PostAsJsonAsync("/api/downloads", new { pageUrl = page, formatId = "18", title });
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    [Fact]
    public async Task A_video_does_not_take_the_name_of_a_file_download_named_like_it()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(10_000);
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var file = await WaitSettled(client, Id(await CreateFile(client, server.Serve("/c.mp4", new ServedFile { Content = content }), fileName: "Clip.mp4")));
        var video = await WaitSettled(client, Id(await CreateVideo(client, "Clip")));

        Assert.Equal("Done", State(file));
        Assert.Equal("Done", State(video));
        Assert.NotEqual((string)file["filePath"]!, (string)video["filePath"]!);
        Assert.Equal(content, await File.ReadAllBytesAsync((string)file["filePath"]!));

        // Deleting the video with its file leaves the File Download's file alone.
        await client.DeleteAsync($"/api/downloads/{Id(video)}?deleteFile=true");
        Assert.False(File.Exists((string)video["filePath"]!));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)file["filePath"]!));
    }

    [Fact]
    public async Task A_file_download_does_not_take_the_name_of_a_waiting_video()
    {
        await using var server = new FileServer();
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var video = await CreateVideo(client, "X", FakeEnd.Hang); // Downloading, nothing on disk yet

        var file = await CreateFile(client, server.Serve("/x.mp4", new ServedFile { Content = [1, 2, 3] }), fileName: "X.mp4");

        Assert.Equal("X (1).mp4", (string)file["title"]!);
        await client.DeleteAsync($"/api/downloads/{Id(video)}");
    }

    [Fact]
    public void Files_of_a_video_leave_out_other_downloads_files()
    {
        var folder = Path.Combine(Path.GetTempPath(), "dm-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            foreach (var f in new[] { "Clip.mp4", "Clip.zip", "Clip.zip.part" }) File.WriteAllText(Path.Combine(folder, f), "x");
            var notOurs = new[] { Path.Combine(folder, "Clip.zip"), Path.Combine(folder, "Clip.zip.part") };

            var files = FileNames.FilesOf(Path.Combine(folder, "Clip"), "18", null, [], notOurs);

            Assert.Equal([Path.Combine(folder, "Clip.mp4")], files);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task A_long_file_name_keeps_its_extension()
    {
        await using var server = new FileServer();
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var created = await CreateFile(client, server.Serve("/long", new ServedFile { Content = [1] }), fileName: new string('a', 200) + ".zip");

        var title = (string)created["title"]!;
        Assert.EndsWith(".zip", title);
        Assert.InRange(title.Length, 100, 150);
        Assert.Equal("Done", State(await WaitSettled(client, Id(created))));
    }

    [Fact]
    public async Task A_failing_segment_fails_the_download_without_waiting_for_the_others()
    {
        await using var server = new FileServer();
        // 8 Segments of 1 MiB at 128 KiB/s each: about 8 s to finish; the last Segment always gets 404.
        var file = new ServedFile { Content = FileServer.RandomBytes(8 * MiB), BytesPerSecond = 128 * 1024, FailRangesFrom = (7 * MiB, 404) };
        var url = server.Serve("/big.bin", file);
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var clock = Stopwatch.StartNew();
        var failed = await WaitSettled(client, Id(await CreateFile(client, url)));

        Assert.Equal("Failed", State(failed));
        Assert.Contains("404", (string)failed["errorMessage"]!);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(4), $"took {clock.Elapsed}");
        Assert.True((long)failed["downloadedBytes"]! < 4 * MiB);
    }

    [Fact]
    public async Task Failing_to_save_segment_progress_does_not_fail_the_download()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(4 * MiB);
        var url = server.Serve("/big.bin", new ServedFile { Content = content, BytesPerSecond = 1024 * 1024 });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        // Every save of big.bin.part.ctrl goes through big.bin.part.ctrl.tmp; a folder there makes each save fail.
        Directory.CreateDirectory(Path.Combine(app.DownloadFolder, "big.bin.part.ctrl.tmp"));

        var done = await WaitSettled(client, Id(await CreateFile(client, url)));

        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
    }

    [Fact]
    public async Task An_upgrade_cut_short_is_finished_on_the_next_start()
    {
        var root = Path.Combine(Path.GetTempPath(), "dm-tests", Guid.NewGuid().ToString("N"));
        try
        {
            using (var first = new AppFactory(rootDir: root))
            using (var c = first.CreateAuthedClient()) await List(c); // creates the database
            using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(root, DownloadStore.FileName), Pooling = false }.ToString()))
            {
                db.Open();
                foreach (var col in new[] { "referrer", "cookies", "user_agent" })
                {
                    using var cmd = db.CreateCommand();
                    cmd.CommandText = $"ALTER TABLE downloads DROP COLUMN {col}"; // as if the App stopped after adding kind
                    cmd.ExecuteNonQuery();
                }
            }

            await using var server = new FileServer();
            using var app = new AppFactory(rootDir: root, writeSettings: false);
            using var client = app.CreateAuthedClient();
            var created = await CreateFile(client, server.Serve("/f.bin", new ServedFile { Content = [1, 2] }), cookies: "a=b");

            Assert.Equal("Done", State(await WaitSettled(client, Id(created))));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
