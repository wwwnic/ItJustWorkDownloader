using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DownloadManager.App.Downloads;
using DownloadManager.Tests.Support;
using FakeYtDlp;

namespace DownloadManager.Tests;

/// <summary>Delete (with / without file) and open folder (ticket 07).</summary>
public class DeleteOpenFolderTests
{
    const int Max = DownloadScheduler.MaxDownloading;

    /// <summary>Writes 750 of 1000 bytes into the .part, then hangs until killed.</summary>
    static FakeScenario Hang() => new()
    {
        Download = new FakeDownload { TotalBytes = 1000, ProgressSteps = 4, StepDelayMs = 1, End = FakeEnd.Hang },
    };

    static FakeScenario Success() => new()
    {
        Download = new FakeDownload { TotalBytes = 1000, ProgressSteps = 4, StepDelayMs = 1 },
    };

    static async Task<long> Create(HttpClient client, FakeScenario scenario, string title = "t")
    {
        var url = YtDlpFake.UniqueUrl();
        YtDlpFake.Register(url, scenario);
        var response = await client.PostAsJsonAsync("/api/downloads", new { pageUrl = url, formatId = "18", title });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (long)(await response.Content.ReadFromJsonAsync<JsonObject>())!["id"]!;
    }

    static async Task<JsonObject?> Find(HttpClient client, long id) =>
        (await client.GetFromJsonAsync<JsonArray>("/api/downloads"))!.SingleOrDefault(x => (long)x!["id"]! == id)?.AsObject();

    static async Task<JsonObject> WaitFor(HttpClient client, long id, Func<JsonObject, bool> until, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            var d = (await Find(client, id))!;
            if (until(d)) return d;
            if (DateTime.UtcNow > deadline) Assert.Fail($"Download {id} never {what}: {d.ToJsonString()}");
            await Task.Delay(30);
        }
    }

    static Task<JsonObject> WaitForState(HttpClient client, long id, string state) =>
        WaitFor(client, id, d => (string)d["state"]! == state, "became " + state);

    static Task<JsonObject> WaitUntilHung(HttpClient client, long id) =>
        WaitFor(client, id, d => (string)d["state"]! == "Downloading" && (long)d["downloadedBytes"]! == 750, "hung at 750 bytes");

    static async Task<JsonObject> DeleteOk(HttpClient client, long id, bool? deleteFile = null)
    {
        var response = await client.DeleteAsync($"/api/downloads/{id}" + (deleteFile is { } f ? $"?deleteFile={f.ToString().ToLowerInvariant()}" : ""));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    [Fact]
    public async Task Delete_removes_the_download_and_keeps_the_file_by_default()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var id = await Create(client, Success(), "Keep me");
        var file = (string)(await WaitForState(client, id, "Done"))["filePath"]!;

        var body = await DeleteOk(client, id);

        Assert.Equal(id, (long)body["id"]!);
        Assert.False((bool)body["fileDeleted"]!);
        Assert.Null(await Find(client, id));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task Delete_with_also_delete_file_removes_the_file()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var id = await Create(client, Success(), "Gone");
        var file = (string)(await WaitForState(client, id, "Done"))["filePath"]!;

        var body = await DeleteOk(client, id, deleteFile: true);

        Assert.True((bool)body["fileDeleted"]!);
        Assert.Null(await Find(client, id));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task Delete_with_file_removes_partials_of_that_download_only()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var clip = await Create(client, Success(), "Clip");
        await WaitForState(client, clip, "Done");
        var sibling = await Create(client, Success(), "Clip.v2"); // stem "Clip.v2" coexists with "Clip"
        var siblingFile = (string)(await WaitForState(client, sibling, "Done"))["filePath"]!;
        string In(string name) => Path.Combine(app.DownloadFolder, name);
        string[] partials = ["Clip.part", "Clip.f137.mp4.part", "Clip.f251.webm", "Clip.mp4.ytdl", "Clip.f137.mp4.part-Frag3", "Clip.temp.mp4"];
        string[] others = ["Clip (1).mp4", "Other.mp4", "Clip.v2.f251.webm.part", "Clipper.mp4", "Clip.notes.txt", "Clip.final.mp4", "Clip.fr.mp4"];
        foreach (var name in partials.Concat(others)) File.WriteAllText(In(name), "x");

        await DeleteOk(client, clip, deleteFile: true);

        Assert.False(File.Exists(In("Clip.mp4")));
        Assert.All(partials, name => Assert.False(File.Exists(In(name)), name));
        Assert.All(others, name => Assert.True(File.Exists(In(name)), name));
        Assert.True(File.Exists(siblingFile));
        Assert.NotNull(await Find(client, sibling));
    }

    [Fact]
    public async Task Deleting_a_downloading_download_cancels_it_and_keeps_the_partial_by_default()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var id = await Create(client, Hang(), "Half");
        await WaitUntilHung(client, id);

        await DeleteOk(client, id);

        Assert.Null(await Find(client, id));
        var part = Assert.Single(Directory.GetFiles(app.DownloadFolder, "Half*.part"));
        Assert.Equal(750, new FileInfo(part).Length);
    }

    [Fact]
    public async Task Deleting_a_downloading_download_with_file_removes_the_partial()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var id = await Create(client, Hang(), "Half");
        await WaitUntilHung(client, id);

        var body = await DeleteOk(client, id, deleteFile: true);

        Assert.True((bool)body["fileDeleted"]!);
        Assert.Null(await Find(client, id));
        Assert.Empty(Directory.GetFiles(app.DownloadFolder));
    }

    [Fact]
    public async Task Deleting_a_downloading_download_starts_the_oldest_waiting()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var busy = new List<long>();
        for (int i = 0; i < Max; i++) busy.Add(await Create(client, Hang()));
        var waiting = await Create(client, Hang());
        Assert.Equal("Waiting", (string)(await Find(client, waiting))!["state"]!);

        await DeleteOk(client, busy[0]);

        await WaitForState(client, waiting, "Downloading");
    }

    [Fact]
    public async Task Deleting_a_waiting_download_keeps_it_from_starting()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var busy = new List<long>();
        for (int i = 0; i < Max; i++) busy.Add(await Create(client, Hang()));
        var waiting = await Create(client, Hang());
        var next = await Create(client, Hang());

        await DeleteOk(client, waiting);
        await DeleteOk(client, busy[0]);

        Assert.Null(await Find(client, waiting));
        await WaitForState(client, next, "Downloading");
    }

    [Fact]
    public async Task A_locked_file_still_removes_the_download_and_says_the_file_was_not_deleted()
    {
        if (!OperatingSystem.IsWindows()) return; // Linux deletes open files
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var id = await Create(client, Success(), "Locked");
        var file = (string)(await WaitForState(client, id, "Done"))["filePath"]!;

        JsonObject body;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            body = await DeleteOk(client, id, deleteFile: true);

        Assert.False((bool)body["fileDeleted"]!);
        Assert.Null(await Find(client, id));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task Delete_unknown_download_is_404()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var response = await client.DeleteAsync("/api/downloads/424242");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Open_folder_of_a_done_download_asks_the_os_to_show_its_file()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var id = await Create(client, Success(), "Show me");
        var file = (string)(await WaitForState(client, id, "Done"))["filePath"]!;

        var response = await client.PostAsync($"/api/downloads/{id}/open-folder", null);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal([file], app.FolderOpener.Shown);
    }

    [Fact]
    public async Task Open_folder_when_the_os_cannot_open_it_answers_with_a_readable_error()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var id = await Create(client, Success(), "No file manager");
        await WaitForState(client, id, "Done");
        app.FolderOpener.Fail = new System.ComponentModel.Win32Exception(2, "No such file or directory");

        var response = await client.PostAsync($"/api/downloads/{id}/open-folder", null);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("open_failed", (string?)body["error"]);
        Assert.Contains("No such file or directory", (string?)body["message"]);
    }

    [Fact]
    public async Task Open_folder_without_a_file_yet_is_409()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var id = await Create(client, Hang());
        await WaitUntilHung(client, id);

        var response = await client.PostAsync($"/api/downloads/{id}/open-folder", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Empty(app.FolderOpener.Shown);
    }

    [Fact]
    public async Task Open_folder_of_unknown_download_is_404()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();

        var response = await client.PostAsync("/api/downloads/424242/open-folder", null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(app.FolderOpener.Shown);
    }
}
