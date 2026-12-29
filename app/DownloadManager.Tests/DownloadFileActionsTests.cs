using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DownloadManager.App.Downloads;
using DownloadManager.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace DownloadManager.Tests;

public class DownloadFileActionsTests
{
    [Theory]
    [InlineData(DownloadKind.Video)]
    [InlineData(DownloadKind.File)]
    public async Task Rename_preserves_extension_and_does_not_delete_a_replacement_at_the_old_path(DownloadKind kind)
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var d = Add(app, "Original.mp4", kind);
        var renamedPath = Path.Combine(app.DownloadFolder, "Updated.mp4");
        var occupied = Path.Combine(app.DownloadFolder, "Taken.mp4");
        File.WriteAllText(occupied, "other contents");

        Task<HttpResponseMessage> Rename(string name) =>
            client.PostAsJsonAsync($"/api/downloads/{d.Id}/rename-file", new { expectedPath = d.FilePath, name });

        Assert.Equal(HttpStatusCode.Conflict, (await Rename("Taken")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Rename("../elsewhere")).StatusCode);
        Assert.Equal("other contents", File.ReadAllText(occupied));
        Assert.Equal("download contents", File.ReadAllText(d.FilePath!));

        using var result = await Rename("Updated");
        result.EnsureSuccessStatusCode();
        var response = (await result.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(renamedPath, (string?)response["filePath"]);
        Assert.Equal(renamedPath, Store(app).Get(d.Id)!.FilePath);
        Assert.Equal("download contents", File.ReadAllText(renamedPath));
        Assert.False(File.Exists(d.FilePath));
        Assert.Equal(HttpStatusCode.Conflict, (await Rename("Stale")).StatusCode);

        File.WriteAllText(d.FilePath!, "replacement");
        (await client.DeleteAsync($"/api/downloads/{d.Id}?deleteFile=true")).EnsureSuccessStatusCode();
        Assert.Equal("replacement", File.ReadAllText(d.FilePath!));
        Assert.False(File.Exists(renamedPath));
    }

    [Fact]
    public async Task Locate_restores_access_to_a_moved_file_and_preserves_the_download()
    {
        var picker = new Picker();
        using var app = new AppFactory { FilePicker = picker };
        using var client = app.CreateAuthedClient();
        var store = Store(app);
        var collection = store.SaveCollection(null, "Favorites", false);
        var d = Add(app, "Original.mp4", DownloadKind.Video, store, collection.Id);
        var watched = DateTimeOffset.UtcNow;
        store.SetWatched(d.Id, watched);
        var movedPath = Path.Combine(app.RootDir, "Moved vidéo.mp4");
        var taken = Add(app, "Taken.mp4", DownloadKind.File, store);

        Task<HttpResponseMessage> Locate() =>
            client.PostAsJsonAsync($"/api/downloads/{d.Id}/locate-file", new { expectedPath = d.FilePath });

        Assert.Equal(HttpStatusCode.Conflict, (await Locate()).StatusCode);
        Assert.Equal(0, picker.Calls);
        File.Move(d.FilePath!, movedPath);
        var rows = (await client.GetFromJsonAsync<JsonArray>("/api/downloads"))!;
        Assert.False((bool)rows.Single(row => (long)row!["id"]! == d.Id)!["fileAvailable"]!);
        Assert.Equal(HttpStatusCode.NoContent, (await Locate()).StatusCode);
        Assert.Equal(d.FilePath, store.Get(d.Id)!.FilePath);

        picker.Selected = taken.FilePath;
        Assert.Equal(HttpStatusCode.Conflict, (await Locate()).StatusCode);
        picker.Selected = movedPath;
        using var result = await Locate();
        result.EnsureSuccessStatusCode();
        var response = (await result.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True((bool)response["fileAvailable"]!);
        Assert.NotNull(response["playUrl"]);
        Assert.Equal(movedPath, store.Get(d.Id)!.FilePath);
        Assert.Equal(watched, store.Get(d.Id)!.WatchedAt);
        Assert.Equal([collection.Id], store.Get(d.Id)!.CollectionIds);
        Assert.Equal("download contents", File.ReadAllText(movedPath));
    }

    static DownloadStore Store(AppFactory app) => app.Services.GetRequiredService<DownloadStore>();

    static Download Add(AppFactory app, string name, DownloadKind kind, DownloadStore? store = null, long? collectionId = null)
    {
        Directory.CreateDirectory(app.DownloadFolder);
        var path = Path.Combine(app.DownloadFolder, name);
        File.WriteAllText(path, "download contents");
        var d = new Download
        {
            Kind = kind, Title = name, FormatId = "18", State = DownloadState.Done, CreatedAt = DateTimeOffset.UtcNow,
            FilePath = path, OutputStem = kind == DownloadKind.File ? path : Path.ChangeExtension(path, null),
        };
        (store ?? Store(app)).InsertBatch([(d, null)], collectionId);
        return d;
    }

    sealed class Picker : IDownloadFilePicker
    {
        public int Calls { get; private set; }
        public string? Selected { get; set; }

        public Task<string?> PickAsync(string folder, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(Selected);
        }
    }
}
