using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DownloadManager.App.Downloads;
using DownloadManager.Tests.Support;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using static DownloadManager.Tests.FileDownloadTests;

namespace DownloadManager.Tests;

public class CollectionTests
{
    const string Library = "/api/collections";
    const string Bulk = "/api/downloads/bulk";
    const string View = "/api/downloads/view";
    const string Batch = "/api/downloads/batch";

    static DownloadStore Store(AppFactory app) => app.Services.GetRequiredService<DownloadStore>();
    static Download Row(string title, DownloadState state = DownloadState.Done) =>
        new() { Title = title, CreatedAt = DateTimeOffset.UtcNow, State = state };

    static async Task<JsonObject> Post(HttpClient client, string path, object body)
    {
        var response = await client.PostAsJsonAsync(path, body);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    static async Task<long> Create(HttpClient client, string name) =>
        (long)(await Post(client, Library, new { name }))["id"]!;

    static Task<JsonObject> Add(HttpClient client, long destinationId, params long[] ids) =>
        Post(client, Bulk, new { action = "add-to-collection", destinationId, ids });

    static async Task<long> Scalar(AppFactory folder, string sql)
    {
        using var c = new SqliteConnection($"Data Source={Path.Combine(folder.RootDir, DownloadStore.FileName)};Pooling=False");
        await c.OpenAsync();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return (long)(await cmd.ExecuteScalarAsync() ?? 0L);
    }

    static Task<long> MembershipCount(AppFactory folder) => Scalar(folder, "SELECT COUNT(*) FROM memberships");

    [Fact]
    public async Task Folder_order_survives_restart_and_deletion_preserves_memberships()
    {
        using var folder = new AppFactory();
        long show, one, two;
        using (var app = new AppFactory(writeSettings: false, rootDir: folder.RootDir))
        using (var client = app.CreateAuthedClient())
        {
            show = (long)(await Post(client, Library, new { name = "Series", isFolder = true }))["id"]!;
            one = await Create(client, "Season 1");
            two = (long)(await Post(client, Library, new { name = "Season 2", parentId = show }))["id"]!;
            var row = Row("Clip");
            Store(app).Insert(row);
            await Add(client, one, row.Id);
            await Add(client, two, row.Id);
            (await client.PostAsJsonAsync($"{Library}/{one}/move", new { parentId = show })).EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"{Library}/{show}/move", new { parentId = show })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"{Library}/{one}/move", new { parentId = two })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Bulk,
                new { action = "add-to-collection", destinationId = show, ids = new[] { row.Id } })).StatusCode);
            Assert.Equal(1, (int)(await client.GetFromJsonAsync<JsonObject>($"{View}?location={show}"))!["total"]!);
        }
        using var restart = new AppFactory(writeSettings: false, rootDir: folder.RootDir);
        using var http = restart.CreateAuthedClient();
        var list = Store(restart).Collections().Collections;
        Assert.Equal(1, list.Single(c => c.IsFolder).Count);
        Assert.All(list, c => Assert.Equal(1, c.UnwatchedCount));
        Assert.Equal([two, one], list.Where(c => c.ParentId == show).Select(c => c.Id));
        (await http.PostAsJsonAsync($"{Library}/{one}/move", new { parentId = show, beforeId = two })).EnsureSuccessStatusCode();
        Assert.Equal([one, two], Store(restart).Collections().Collections.Where(c => c.ParentId == show).Select(c => c.Id));
        (await http.DeleteAsync($"{Library}/{show}")).EnsureSuccessStatusCode();
        Assert.All(Store(restart).Collections().Collections, c => Assert.Null(c.ParentId));
        Assert.Equal(2, await MembershipCount(folder));
    }

    [Fact]
    public async Task Upgrade_restart_rename_and_delete_keep_the_download_and_its_other_membership()
    {
        using var folder = new AppFactory();
        var row = Row("Introduction");
        row.FilePath = Path.Combine(folder.DownloadFolder, "lesson.mp4");
        using (var old = new AppFactory(writeSettings: false, rootDir: folder.RootDir))
        {
            Store(old).Insert(row);
            File.WriteAllText(row.FilePath, "content");
        }
        // Recreate the schema before Collections without touching the stored Download.
        await Scalar(folder, "DROP TABLE memberships; DROP TABLE collections");
        long piano, practice;
        using (var app = new AppFactory(writeSettings: false, rootDir: folder.RootDir))
        using (var client = app.CreateAuthedClient())
        {
            var before = (await client.GetFromJsonAsync<CollectionList>(Library))!;
            Assert.Equal(1, before.Uncategorized);
            Assert.Empty(before.Collections);
            piano = await Create(client, "  Piano  ");
            practice = await Create(client, "Practice");
            (await client.PatchAsJsonAsync($"{Library}/{practice}", new { pinned = true })).EnsureSuccessStatusCode();
            await Add(client, piano, row.Id);
            await Add(client, practice, row.Id);
            var version = Store(app).Version;
            var repeated = await Add(client, practice, row.Id);
            Assert.Equal(0, (int)repeated["done"]!);
            Assert.Equal(1, (int)repeated["alreadyPresent"]!);
            Assert.Equal(version, Store(app).Version);
            row.Title = "A new title";
            Store(app).Update(row);
            Assert.Equal(2, await MembershipCount(folder));
        }
        using var restart = new AppFactory(writeSettings: false, rootDir: folder.RootDir);
        using var after = restart.CreateAuthedClient();
        var library = (await after.GetFromJsonAsync<CollectionList>(Library))!;
        Assert.Equal(1, library.Total);
        Assert.Equal(1, library.UnwatchedCount);
        Assert.Equal(0, library.Uncategorized);
        Assert.Equal([new Collection(practice, "Practice", true, 1, UnwatchedCount: 1), new Collection(piano, "Piano", false, 1, UnwatchedCount: 1)], library.Collections);
        var edit = await after.PatchAsJsonAsync($"{Library}/{practice}", new { name = "  Theory ", pinned = false });
        Assert.Equal(new Collection(practice, "Theory", false, 1, UnwatchedCount: 1), await edit.Content.ReadFromJsonAsync<Collection>());
        Assert.True(Store(restart).Version > library.Version);
        (await after.DeleteAsync($"{Library}/{piano}")).EnsureSuccessStatusCode();
        var d = Store(restart).Get(row.Id)!;
        Assert.Equal([practice], d.CollectionIds);
        Assert.Equal("A new title", d.Title);
        Assert.Equal(row.FilePath, d.FilePath);
        Assert.Equal(DownloadState.Done, d.State);
        Assert.Equal("content", File.ReadAllText(row.FilePath));
        Assert.Equal(1, await MembershipCount(folder));
        (await after.DeleteAsync($"/api/downloads/{row.Id}")).EnsureSuccessStatusCode();
        Assert.Equal(0, await MembershipCount(folder));
        Assert.Equal(0, Assert.Single(Store(restart).Collections().Collections).Count);
    }

    [Fact]
    public async Task Names_are_unique_across_case_and_permanent_views_and_conflicts_identify_the_destination()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync(Library)).StatusCode);
        var a = await Create(client, "École");
        var b = await Create(client, "Ecole");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Library, new { name = "  " })).StatusCode);
        foreach (var name in new[] { " ALL DOWNLOADS ", "UnCategorized", " école " })
        {
            var response = await client.PostAsJsonAsync(Library, new { name });
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var error = await response.Content.ReadFromJsonAsync<JsonObject>();
            Assert.Equal("collection_exists", (string?)error!["error"]);
            Assert.Equal(name.Contains('é') ? a : (long?)null, (long?)error["id"]);
        }
        Assert.Equal(HttpStatusCode.Conflict, (await client.PatchAsJsonAsync($"{Library}/{b}", new { name = "ÉCOLE" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{View}?location=")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{View}?location=nope")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{View}?location=999")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{View}/running?location=999")).StatusCode);
        var row = Row("untouched");
        Store(app).Insert(row);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(Bulk,
            new { action = "delete", filter = new { location = "999" } })).StatusCode);
        Assert.NotNull(Store(app).Get(row.Id));
    }

    [Fact]
    public async Task File_all_matching_uncategorized_across_pages_except_two_with_an_atomic_count_check()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var store = Store(app);
        var rows = Enumerable.Range(1, 10_000).Select(i => Row(i % 2 == 1 ? $"Lighting {i}" : "Other")).ToArray();
        store.InsertBatch(rows.Select(d => (d, (string?)null)).ToList());
        var a = await Create(client, "Course");
        var b = await Create(client, "Other");
        await Add(client, b, rows[0].Id);
        var first = await client.GetFromJsonAsync<JsonObject>($"{View}?location=uncategorized&q=lighting&limit=10");
        Assert.Equal(4999, (long)first!["total"]!);
        Assert.NotNull(first["next"]);
        var filter = new { location = "uncategorized", q = "lighting", state = new[] { "Done" } };
        var except = new[] { rows[2].Id, rows[^2].Id };
        var file = new { action = "add-to-collection", destinationId = a, filter, except, expect = 4997 };
        var v = store.Version;
        var result = await Post(client, Bulk, file);
        Assert.Equal(4997, (int)result["done"]!);
        Assert.True(store.Version > v);
        Assert.Equal(5002, store.Collections().Uncategorized);
        Assert.Equal(rows.Where(d => d.Title.StartsWith("Lighting") && d != rows[0]).Select(d => d.Id).Except(except).Order(),
            store.Ids(new ListFilter(Location: a)).Order());

        store.Insert(Row("Lighting extra"));
        var before = store.Version;
        var conflict = await client.PostAsJsonAsync(Bulk, file);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var error = await conflict.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("changed", (string)error!["error"]!);
        Assert.Equal(1, (int)error["count"]!);
        Assert.Equal(before, store.Version);
        Assert.Equal(4997, store.Count(new ListFilter(Location: a)));
    }

    [Fact]
    public async Task Move_validates_both_ends_and_preserves_other_memberships()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var store = Store(app);
        foreach (var name in new[] { "First", "Second", "Third" }) store.Insert(Row(name));
        var a = await Create(client, "A");
        var b = await Create(client, "B");
        var c = await Create(client, "C");
        await Add(client, a, 1, 2, 3);
        await Add(client, b, 2);
        await Add(client, c, 2, 3);
        var move = new { action = "move-to-collection", sourceId = a, destinationId = b,
            filter = new { location = a.ToString() }, except = new[] { 3 }, expect = 2 };
        var moved = await Post(client, Bulk, move);
        Assert.Equal(2, (int)moved["done"]!);
        Assert.Equal(1, (int)moved["alreadyPresent"]!);
        Assert.Equal([3L], store.Ids(new ListFilter(Location: a)));
        Assert.Equal([1L, 2L], store.Ids(new ListFilter(Location: b)).Order());
        Assert.Equal([2L, 3L], store.Ids(new ListFilter(Location: c)).Order());
        var all = await client.GetFromJsonAsync<JsonObject>(View);
        Assert.Equal(3, all!["items"]!.AsArray().Count);
        var second = all["items"]!.AsArray().Single(d => (int)d!["id"]! == 2);
        Assert.Equal([b, c], second!["collectionIds"]!.AsArray().Select(id => (long)id!).Order());
        (await client.DeleteAsync($"{Library}/{b}")).EnsureSuccessStatusCode();
        var stale = await client.PostAsJsonAsync(Bulk, new { move.action, sourceId = a, destinationId = b, ids = new[] { 3 } });
        Assert.Equal(HttpStatusCode.NotFound, stale.StatusCode);
        Assert.Equal("collection_not_found", (string)(await stale.Content.ReadFromJsonAsync<JsonObject>())!["error"]!);
        Assert.Equal([a, c], store.Get(3)!.CollectionIds.Order());
    }

    [Fact]
    public async Task Page_and_refresh_intersect_the_location_with_search_state_and_date_before_sorting()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var course = await Create(client, "Course");
        var rows = new[]
        {
            Row("Clip D"), Row("Clip B"), Row("Clip C", DownloadState.Paused), Row("Clip A"), Row("Other"), Row("Clip E")
        };
        rows[3].CreatedAt = DateTimeOffset.Parse("2023-01-01T00:00:00Z");
        foreach (var row in rows) Store(app).Insert(row);
        await Add(client, course, rows[..5].Select(row => row.Id).ToArray());
        var url = $"{View}?location={course}&q=clip&state=Done&since=2024-01-01&sort=name&limit=1";
        var first = (await client.GetFromJsonAsync<JsonObject>(url))!;
        Assert.Equal(2, (int)first["total"]!);
        Assert.Equal("Clip B", (string)first["items"]![0]!["title"]!);
        var next = (await client.GetFromJsonAsync<JsonObject>($"{url}&after={first["next"]}"))!;
        Assert.Equal("Clip D", (string)next["items"]![0]!["title"]!);
        Assert.Null(next["next"]);
        var refresh = (await client.GetFromJsonAsync<JsonObject>($"{url}&through={next["last"]}"))!;
        Assert.Equal(["Clip B", "Clip D"], refresh["items"]!.AsArray().Select(row => (string)row!["title"]!));
    }

    [Fact]
    public async Task Failed_batch_row_retries_in_the_same_collection_after_restart()
    {
        await using var server = new FileServer();
        using var folder = new AppFactory();
        long collectionId, id;
        using (var app = new AppFactory(writeSettings: false, rootDir: folder.RootDir))
        using (var client = app.CreateAuthedClient())
        {
            collectionId = await Create(client, "Lessons");
            var result = await client.PostAsJsonAsync(Batch, new { mode = "file", collectionId,
                urls = new[] { server.BaseUrl + "/later.bin" } });
            id = Assert.Single((await result.Content.ReadFromJsonAsync<BatchDownloads.Item[]>())!).Id!.Value;
            Assert.Equal("Failed", State(await WaitSettled(client, id)));
        }
        server.Serve("/later.bin", new ServedFile { Content = [1, 2, 3] });
        using var restart = new AppFactory(writeSettings: false, rootDir: folder.RootDir);
        using var after = restart.CreateAuthedClient();
        Assert.Equal([collectionId], Store(restart).Get(id)!.CollectionIds);
        (await after.PostAsync($"/api/downloads/{id}/retry", null)).EnsureSuccessStatusCode();
        Assert.Equal("Done", State(await WaitSettled(after, id)));
        Assert.Equal([collectionId], Store(restart).Get(id)!.CollectionIds);
    }

    [Fact]
    public async Task Batch_files_only_new_rows_unless_explicitly_adding_a_duplicate_and_rejects_missing_destinations()
    {
        await using var server = new FileServer();
        var first = server.Serve("/first", new ServedFile { Content = [1] });
        var second = server.Serve("/second", new ServedFile { Content = [2] });
        var clock = new TestClock();
        using var app = new AppFactory { Clock = clock };
        using var client = app.CreateAuthedClient();
        var store = Store(app);
        var course = await Create(client, "Course");
        var existing = Id(await CreateFile(client, first));
        await WaitSettled(client, existing);
        var calls = server.Requests("/first").Count;
        var body = new { mode = "file", collectionId = course, urls = new[] { first, "bad", server.BaseUrl + "/missing", second } };
        var response = await client.PostAsJsonAsync(Batch, body);
        response.EnsureSuccessStatusCode();
        var lines = (await response.Content.ReadFromJsonAsync<BatchDownloads.Item[]>())!;
        Assert.Equal(["duplicate", "invalid", "added", "added"], lines.Select(i => i.Status));
        Assert.Equal(existing, lines[0].Id);
        Assert.Empty(store.Get(existing)!.CollectionIds);
        var waiting = lines[3].Id!.Value;
        Assert.Equal([course], store.Get(waiting)!.CollectionIds);
        Assert.Equal(DownloadState.Waiting, store.Get(waiting)!.State);
        var failed = lines[2].Id!.Value;
        Assert.Equal("Failed", State(await WaitSettled(client, failed)));
        Assert.Equal([course], store.Get(failed)!.CollectionIds);
        await Add(client, course, existing);
        Assert.Equal(3, store.Count(new ListFilter(Location: course)));
        Assert.Equal(calls, server.Requests("/first").Count);
        var force = await client.PostAsJsonAsync(Batch, new { body.mode, collectionId = course, urls = new[] { first }, force = true });
        var copy = Assert.Single((await force.Content.ReadFromJsonAsync<BatchDownloads.Item[]>())!);
        Assert.Equal("added", copy.Status);
        Assert.NotEqual(existing, copy.Id);
        Assert.Equal([course], store.Get(copy.Id!.Value)!.CollectionIds);
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal("Done", State(await WaitSettled(client, waiting)));
        Assert.Equal([course], store.Get(waiting)!.CollectionIds);

        (await client.DeleteAsync($"{Library}/{course}")).EnsureSuccessStatusCode();
        var stale = await client.PostAsJsonAsync(Batch, new { body.mode, body.collectionId, urls = new[] { first, second }, force = true });
        Assert.Equal(HttpStatusCode.NotFound, stale.StatusCode);
        Assert.Equal("collection_not_found", (string)(await stale.Content.ReadFromJsonAsync<JsonObject>())!["error"]!);
        Assert.Equal(4, store.Collections().Uncategorized);
    }

    [Fact]
    public async Task Filing_preview_survives_unrelated_changes_but_delete_and_new_previews_require_current_version()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var store = Store(app);
        var included = Row("Included");
        var excluded = Row("Excluded");
        store.Insert(included);
        store.Insert(excluded);
        var destinationId = await Create(client, "Course");
        var filter = new { location = "uncategorized" };
        var except = new[] { excluded.Id };
        var expectVersion = store.Version;
        var preview = new { action = "preview-filing", filter, except, expect = 1, expectVersion };
        var expectHash = (string)(await Post(client, Bulk, preview))["expectHash"]!;

        (await client.PatchAsJsonAsync($"{Library}/{destinationId}", new { pinned = true })).EnsureSuccessStatusCode();
        Assert.True(store.Version > expectVersion);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Bulk, preview)).StatusCode);
        var delete = new { action = "delete", filter, except, expect = 1, expectVersion, expectHash };
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Bulk, delete)).StatusCode);
        var action = "add-to-collection";
        var badCount = new { action, filter, except, expect = 2, expectVersion, expectHash, destinationId };
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Bulk, badCount)).StatusCode);
        await Post(client, Bulk, new { action, filter, except, expect = 1, expectVersion, expectHash, destinationId });
        Assert.Equal([destinationId], store.Get(included.Id)!.CollectionIds);
        Assert.Empty(store.Get(excluded.Id)!.CollectionIds);
    }

    [Fact]
    public async Task Swapping_members_after_confirmation_rejects_delete_and_filing_even_at_the_same_count()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var store = Store(app);
        var first = Row("First");
        var second = Row("Second");
        store.Insert(first);
        store.Insert(second);
        var source = await Create(client, "Course");
        await Add(client, source, first.Id);
        var filter = new { location = source.ToString() };
        var expectVersion = store.Version;
        var preview = await Post(client, Bulk, new { action = "preview-filing", filter, expectVersion, expect = 1 });
        var expectHash = (string)preview["expectHash"]!;
        await Post(client, Bulk, new { action = "remove-from-collection", sourceId = source, ids = new[] { first.Id } });
        await Add(client, source, second.Id);
        var current = store.Version;
        foreach (var action in new[] { "delete", "add-to-collection" })
        {
            var response = await client.PostAsJsonAsync(Bulk, new { action, filter, expectVersion, expectHash, expect = 1,
                destinationName = action == "delete" ? null : "New course" });
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("changed", (string?)(await response.Content.ReadFromJsonAsync<JsonObject>())!["error"]);
        }
        Assert.Equal(current, store.Version);
        Assert.Single(store.Collections().Collections);
        Assert.Equal([source], store.Get(second.Id)!.CollectionIds);
        await Post(client, Bulk, new { action = "delete", filter, expectVersion = current, expect = 1 });
        Assert.Null(store.Get(second.Id));
        Assert.NotNull(store.Get(first.Id));
    }

    [Fact]
    public async Task Explicit_ids_must_still_match_the_view_before_deleting_or_filing()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var store = Store(app);
        var first = Row("First");
        var second = Row("Second");
        store.Insert(first);
        store.Insert(second);
        var source = await Create(client, "Course");
        await Add(client, source, first.Id, second.Id);
        var scope = new { location = source.ToString(), state = new[] { "Done" } };
        var ids = new[] { first.Id, second.Id };
        await Post(client, Bulk, new { action = "remove-from-collection", sourceId = source, ids = new[] { first.Id } });
        foreach (var action in new[] { "delete", "add-to-collection" })
        {
            var response = await client.PostAsJsonAsync(Bulk, new { action, scope, ids, expect = 2,
                destinationName = action == "delete" ? null : "Other" });
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        }
        Assert.Single(store.Collections().Collections);
        Assert.Equal(2, store.Collections().Total);
        await Add(client, source, first.Id);
        await Post(client, Bulk, new { action = "delete", scope, ids = new[] { second.Id }, expect = 1 });
        Assert.NotNull(store.Get(first.Id));
        Assert.Null(store.Get(second.Id));
    }

    [Fact]
    public async Task Creating_and_filing_commit_together_or_leave_no_collection_or_membership_changes()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var store = Store(app);
        var lesson = Row("Lesson");
        store.Insert(lesson);
        var filter = new { location = "uncategorized" };
        var action = "add-to-collection";
        var destinationName = "  Piano  ";
        var before = store.Version;
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Bulk,
            new { action, destinationName, filter, expect = 2 })).StatusCode);
        Assert.Empty(store.Collections().Collections);
        Assert.Equal(before, store.Version);
        var added = await Post(client, Bulk, new { action, destinationName, filter, expect = 1, expectVersion = before });
        var sourceId = (long)added["destinationId"]!;
        Assert.Equal("Piano", Assert.Single(store.Collections().Collections).Name);
        Assert.Equal([sourceId], store.Get(lesson.Id)!.CollectionIds);
        var ids = new[] { lesson.Id };
        action = "move-to-collection";
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Bulk,
            new { action, sourceId, ids, destinationName = "piano" })).StatusCode);
        Assert.Equal([sourceId], store.Get(lesson.Id)!.CollectionIds);
        var moved = await Post(client, Bulk, new { action, sourceId, ids, destinationName = "Practice" });
        Assert.Equal([(long)moved["destinationId"]!], store.Get(lesson.Id)!.CollectionIds);
    }

    [Fact]
    public async Task Removing_or_deleting_a_collection_keeps_file_downloads_downloading_and_bulk_actions_in_scope()
    {
        await using var server = new FileServer();
        var slow = new ServedFile { Content = FileServer.RandomBytes(4 * 1024 * 1024), BytesPerSecond = 64 * 1024 };
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var lesson = Id(await CreateFile(client, server.Serve("/lesson.bin", slow)));
        var other = Id(await CreateFile(client, server.Serve("/other.bin", slow)));
        await WaitFor(client, lesson, d => State(d) == "Downloading", "started");
        await WaitFor(client, other, d => State(d) == "Downloading", "started");
        var a = await Create(client, "Course");
        await Add(client, a, lesson);
        var running = await client.GetFromJsonAsync<JsonObject>($"{View}/running?location={a}");
        var shown = Assert.Single(running!["running"]!.AsArray())!;
        Assert.Equal(lesson, (long)shown["id"]!);
        Assert.Equal(a, (long)Assert.Single(shown["collectionIds"]!.AsArray())!);
        var stem = Store(app).Get(lesson)!.OutputStem;
        await Post(client, Bulk, new { action = "remove-from-collection", sourceId = a, ids = new[] { lesson } });
        Assert.Equal(2, Store(app).Collections().Uncategorized);
        Assert.Equal("Downloading", State(await Get(client, lesson)));
        await Add(client, a, lesson);
        (await client.DeleteAsync($"{Library}/{a}")).EnsureSuccessStatusCode();
        Assert.Equal("Downloading", State(await Get(client, lesson)));
        Assert.Equal(stem, Store(app).Get(lesson)!.OutputStem);
        Assert.Empty((await Get(client, lesson))["collectionIds"]!.AsArray());
        var b = await Create(client, "Lessons");
        await Add(client, b, lesson);
        var filter = new { location = b.ToString() };
        await Post(client, Bulk, new { action = "pause", filter, expect = 1 });
        Assert.Equal("Paused", State(await Get(client, lesson)));
        Assert.Equal("Downloading", State(await Get(client, other)));
        await Post(client, Bulk, new { action = "delete", filter, expect = 1 });
        Assert.Null(Store(app).Get(lesson));
        Assert.Equal("Downloading", State(await Get(client, other)));
    }
}
