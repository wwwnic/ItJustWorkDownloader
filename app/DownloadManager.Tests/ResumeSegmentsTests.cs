using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DownloadManager.Tests.Support;
using static DownloadManager.Tests.FileDownloadTests;
using static DownloadManager.Tests.SegmentTests;

namespace DownloadManager.Tests;

/// <summary>Segments continue after pause, retry and App restart; changed files start over; Segment retries (file-downloads 03).</summary>
public class ResumeSegmentsTests
{
    const int MiB = 1024 * 1024;

    static long Requested(IEnumerable<(long From, long To)> ranges) => ranges.Sum(r => r.To - r.From + 1);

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
        var file = new ServedFile { Content = content, BytesPerSecond = 256 * 1024 };
        var url = server.Serve("/big.bin", file);
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var id = Id(await CreateFile(client, url));
        await WaitFor(client, id, d => (long)d["downloadedBytes"]! > MiB, "fetched 1 MiB");
        file.FailBodyRequests = (10_000, 503);
        file.DropConnections();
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
        var file = new ServedFile { Content = content, BytesPerSecond = 256 * 1024, LastModified = DateTimeOffset.UtcNow.AddDays(-1) };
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
        var url = server.Serve("/f.bin", new ServedFile { Content = content, FailBodyRequests = (3, 503) });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var done = await WaitSettled(client, Id(await CreateFile(client, url)));

        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
    }

    [Fact]
    public async Task Dropped_connections_are_retried_from_where_they_stopped()
    {
        await using var server = new FileServer();
        var content = FileServer.RandomBytes(4 * MiB);
        var url = server.Serve("/f.bin", new ServedFile { Content = content, CutBodyRequests = (3, 300_000) });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var done = await WaitSettled(client, Id(await CreateFile(client, url)));

        Assert.Equal("Done", State(done));
        Assert.Equal(content, await File.ReadAllBytesAsync((string)done["filePath"]!));
        var ranges = BodyRanges(server.Requests("/f.bin"));
        Assert.Equal(4 + 3, ranges.Count); // each cut Segment asked again once, from where it stopped
        Assert.True(Requested(ranges) < content.Length + 3 * MiB);
    }

    [Fact]
    public async Task Persistent_server_errors_fail_with_a_readable_reason()
    {
        await using var server = new FileServer();
        var url = server.Serve("/f.bin", new ServedFile { Content = FileServer.RandomBytes(2 * MiB), FailBodyRequests = (10_000, 500) });
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var failed = await WaitSettled(client, Id(await CreateFile(client, url)));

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
