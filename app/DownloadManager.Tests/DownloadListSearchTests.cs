using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DownloadManager.App.Downloads;
using DownloadManager.Tests.Support;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace DownloadManager.Tests;

/// <summary>Search, quick filters, Running block, keyset pages, List Version and bulk actions (download-list-search).</summary>
public class DownloadListSearchTests
{
    [Fact]
    public async Task Watch_filter_scopes_the_view_counts_and_bulk_selection()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var seen = Add(app, "seen");
        Add(app, "next", filePath: "movie.mp4", kind: DownloadKind.File);
        Add(app, "document", filePath: "notes.pdf", kind: DownloadKind.File);
        Store(app).SetWatched(seen.Id, T0);
        var view = await Get(client, "/api/downloads/view?watched=false");
        Assert.Equal(["next"], Titles(view["items"]));
        Assert.Equal(1, (int)view["total"]!);
        Assert.Equal(1, (int)(await Get(client, "/api/collections"))["unwatchedCount"]!);
        Assert.Equal(["seen"], Titles((await Get(client, "/api/downloads/view?watched=true"))["items"]));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/downloads/view?watched=no")).StatusCode);
        var result = await client.PostAsJsonAsync("/api/downloads/bulk",
            new { action = "delete", filter = new { watched = false }, expect = 1, deleteFile = false });
        result.EnsureSuccessStatusCode();
        Assert.Equal(["document", "seen"], Titles((await Get(client, "/api/downloads/view"))["items"]));
    }

    [Fact]
    public async Task Popup_finds_only_available_copies_and_never_creates_a_download()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        const string url = "https://www.youtube.com/watch?v=abcdefghijk";
        var path = Path.Combine(app.DownloadFolder, "movie.mp4");
        Directory.CreateDirectory(app.DownloadFolder);
        File.WriteAllText(path, "movie");
        var d = new Download { PageUrl = url, Title = "movie", State = DownloadState.Done, FilePath = path, OutputStem = path, CreatedAt = T0 };
        Store(app).Insert(d, url + "&list=example");
        Store(app).SetWatched(d.Id, T0);
        async Task<JsonArray> Lookup()
        {
            var response = await client.PostAsJsonAsync("/api/downloads/saved", new[] { url + "&t=5", url + "&list=example#fragment", url + "x" });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<JsonArray>())!;
        }
        var matches = await Lookup();
        Assert.Equal(d.Id, (long)matches[0]!["id"]!);
        Assert.NotNull(matches[1]!["watchedAt"]);
        Assert.Null(matches[2]);
        File.Delete(path);
        Assert.All(await Lookup(), match => Assert.Null(match));
        Assert.Single((await Get(client, "/api/downloads/view"))["items"]!.AsArray());
    }

    // ---------- helpers ----------

    static DownloadStore Store(AppFactory app) => app.Services.GetRequiredService<DownloadStore>();

    static readonly DateTimeOffset T0 = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A stored row (no Engine run): straight into the store, created <paramref name="minutes"/> after T0.</summary>
    static Download Add(AppFactory app, string title, DownloadState state = DownloadState.Done, int minutes = 0,
        string? pageUrl = "https://www.example.com/watch", string? filePath = null, DownloadKind kind = DownloadKind.Video)
    {
        var stem = Path.Combine(app.DownloadFolder, Guid.NewGuid().ToString("N"));
        var d = new Download
        {
            Kind = kind, Title = title, PageUrl = pageUrl, FormatId = "18", FormatLabel = "360p", State = state,
            CreatedAt = T0.AddMinutes(minutes), OutputStem = stem, FilePath = filePath,
            WaitingOrder = Store(app).NextWaitingOrder(),
        };
        Store(app).Insert(d);
        return d;
    }

    static async Task<JsonObject> Get(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    static List<string> Titles(JsonNode? rows) => rows!.AsArray().Select(r => (string)r!["title"]!).ToList();

    static string Q(string s) => Uri.EscapeDataString(s);

    [Fact]
    public async Task Summary_covers_all_matching_states_and_refreshes_speed_without_invalidating_counts()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        Add(app, "other", DownloadState.Failed);
        Add(app, "lesson 1", DownloadState.Failed);
        Add(app, "lesson 2", DownloadState.Failed);
        var downloading = Add(app, "lesson 3", DownloadState.Downloading);
        Add(app, "lesson 4", DownloadState.Downloading);
        var store = Store(app);
        var scope = new ListFilter("lesson");
        var counts = store.StateCounts(scope);
        var view = await Get(client, "/api/downloads/view?q=lesson&state=Failed&limit=1");
        Assert.Equal(2, (int)view["total"]!);
        Assert.Single(view["items"]!.AsArray());
        Assert.Equal(3, (int)view["summary"]!["global"]!["Failed"]!);
        Assert.Equal(2, (int)view["summary"]!["counts"]!["Failed"]!);
        Assert.Equal(0, (int)view["summary"]!["counts"]!["Waiting"]!);
        downloading.SpeedBytesPerSecond = 1024;
        store.Update(downloading);
        var poll = await Get(client, "/api/downloads/view/running?q=lesson&state=Failed");
        Assert.Empty(poll["running"]!.AsArray());
        Assert.Equal(1024, (double)poll["summary"]!["bytesPerSecond"]!);
        Assert.Equal(1, (int)poll["summary"]!["reporting"]!);
        Assert.Same(counts, store.StateCounts(scope with { States = [DownloadState.Failed], ByName = true }));
        downloading.State = DownloadState.Paused;
        store.Update(downloading);
        var refresh = await Get(client, $"/api/downloads/view?q=lesson&state=Failed&through={view["last"]}");
        Assert.Equal(1, (int)refresh["summary"]!["counts"]!["Downloading"]!);
        Assert.Equal(0, (int)refresh["summary"]!["reporting"]!);
    }

    // ---------- normalising and the search rule ----------

    [Theory]
    [InlineData("Épisode 3", "episode 3")]
    [InlineData("ÇA VA", "ca va")]
    [InlineData("Cœur & Æther straße", "coeur aether strasse")]
    [InlineData("Show.Name.S01E02.1080p.mkv", "show name s01e02 1080p mkv")]
    [InlineData("  --a__b--  ", "a b")]
    [InlineData("%_-.", "")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void Normalize_lower_case_no_accents_separators_become_spaces(string? text, string expected) =>
        Assert.Equal(expected, SearchText.Normalize(text));

    [Fact]
    public void Words_are_distinct_and_at_most_ten() =>
        Assert.Equal(["a", "b", "c", "d", "e", "f", "g", "h", "i", "j"], SearchText.Words("a b a c d e f g h i j k l"));

    [Theory]
    [InlineData("https://www.YouTube.com/watch?v=1", null, "youtube.com")]
    [InlineData(null, "https://cdn.example.net/x.m3u8", "cdn.example.net")]
    [InlineData("not a url", null, null)]
    [InlineData("ftp://files.example.org/a", null, null)]
    public void Site_is_the_host_without_www(string? page, string? media, string? site) =>
        Assert.Equal(site, SearchText.SiteOf(new Download { PageUrl = page, MediaUrl = media }));

    [Fact]
    public void Search_needs_every_word_and_looks_at_title_file_name_and_site()
    {
        using var app = new AppFactory();
        Add(app, "My Show S01E01", minutes: 1);
        Add(app, "My Show S02E01", minutes: 2);
        Add(app, "Other thing", minutes: 3, filePath: "/videos/My.Show.S01E02.mkv");
        Add(app, "Concert", minutes: 4, pageUrl: "https://vimeo.com/1");
        Add(app, "Épisode spécial", minutes: 5);

        IEnumerable<string> Find(string q) =>
            Store(app).Page(new ListFilter(q), null, 50).Items.Select(d => d.Title).Order();

        Assert.Equal(["My Show S01E01", "Other thing"], Find("show s01"));
        Assert.Equal(["My Show S01E01", "Other thing"], Find("S01 SHOW"));
        Assert.Equal(["Concert"], Find("vimeo"));
        Assert.Equal(["Épisode spécial"], Find("episode SPECIAL"));
        Assert.Empty(Find("show s03"));
        Assert.Equal(5, Store(app).Page(new ListFilter("%_-."), null, 50).Items.Count); // only punctuation: no search
    }

    [Fact]
    public void Search_text_follows_title_and_file_changes()
    {
        using var app = new AppFactory();
        var d = Add(app, "Before");
        d.Title = "After";
        d.FilePath = "/x/renamed.mp4";
        Store(app).Update(d);
        Assert.Single(Store(app).Page(new ListFilter("after renamed"), null, 50).Items);
        Assert.Empty(Store(app).Page(new ListFilter("before"), null, 50).Items);
    }

    // ---------- upgrade ----------

    [Fact]
    public void A_database_from_before_the_search_gets_the_columns_and_its_rows_are_searchable()
    {
        var root = Path.Combine(Path.GetTempPath(), "dm-tests", Guid.NewGuid().ToString("N"));
        try
        {
            using (var first = new AppFactory(rootDir: root))
            {
                Add(first, "Old Show S01E01", pageUrl: "https://www.oldsite.com/a");
            }
            // Back to the schema of before: no site / search_text (and no index on them).
            using (var c = new SqliteConnection($"Data Source={Path.Combine(root, DownloadStore.FileName)};Pooling=False"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "DROP INDEX downloads_site; DROP INDEX downloads_name_key; ALTER TABLE downloads DROP COLUMN site; ALTER TABLE downloads DROP COLUMN search_text;";
                cmd.ExecuteNonQuery();
            }
            using var again = new AppFactory(writeSettings: false, rootDir: root);
            var found = Store(again).Page(new ListFilter("old s01"), null, 50).Items;
            Assert.Equal("Old Show S01E01", Assert.Single(found).Title);
            Assert.Equal(("oldsite.com", 1L), Assert.Single(Store(again).Sites()));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    // ---------- filters, Running block, paging ----------

    [Fact]
    public void Running_block_holds_Downloading_then_Waiting_and_is_never_in_the_pages()
    {
        using var app = new AppFactory();
        Add(app, "done", minutes: 1);
        Add(app, "waiting 1", DownloadState.Waiting, minutes: 2);
        Add(app, "downloading", DownloadState.Downloading, minutes: 3);
        Add(app, "waiting 2", DownloadState.Waiting, minutes: 4);
        Add(app, "paused", DownloadState.Paused, minutes: 5);

        Assert.Equal(["downloading", "waiting 1", "waiting 2"], Store(app).Running(ListFilter.None).Select(d => d.Title));
        Assert.Equal(["paused", "done"], Store(app).Page(ListFilter.None, null, 50).Items.Select(d => d.Title));
        Assert.Equal(5, Store(app).Count(ListFilter.None));
        Assert.Empty(Store(app).Running(new ListFilter(States: [DownloadState.Done])));
        Assert.Empty(Store(app).Page(new ListFilter(States: [DownloadState.Waiting]), null, 50).Items);
    }

    [Fact]
    public void Filters_by_state_site_and_date_combine_with_the_search()
    {
        using var app = new AppFactory();
        Add(app, "Show A", DownloadState.Failed, minutes: 1, pageUrl: "https://a.com/1");
        Add(app, "Show B", DownloadState.Done, minutes: 60 * 24 * 10, pageUrl: "https://a.com/2");
        Add(app, "Show C", DownloadState.Done, minutes: 60 * 24 * 10 + 1, pageUrl: "https://www.b.com/3");

        IEnumerable<string> Titles(ListFilter f) => Store(app).Page(f, null, 50).Items.Select(d => d.Title).Order();

        Assert.Equal(["Show A"], Titles(new ListFilter(States: [DownloadState.Failed])));
        Assert.Equal(["Show A", "Show B"], Titles(new ListFilter(Site: "a.com")));
        Assert.Equal(["Show B", "Show C"], Titles(new ListFilter(Since: T0.AddDays(5))));
        Assert.Equal(["Show C"], Titles(new ListFilter("show", [DownloadState.Done], "b.com", T0.AddDays(5))));
        Assert.Equal(2, Store(app).Count(new ListFilter(Site: "a.com")));
    }

    [Fact]
    public void Pages_follow_each_other_without_gaps_or_repeats_even_when_rows_are_added_in_between()
    {
        using var app = new AppFactory();
        for (var i = 0; i < 120; i++) Add(app, $"row {i:000}", minutes: i);

        var seen = new List<string>();
        var page = Store(app).Page(ListFilter.None, null, 50);
        seen.AddRange(page.Items.Select(d => d.Title));
        Add(app, "newer than everything", minutes: 10_000); // arrives on top, must not shift the next page
        var sizes = new List<int> { page.Items.Count };
        while (page.Next is { } next)
        {
            page = Store(app).Page(ListFilter.None, ListCursor.TryDecode(next.Encode(), out var c) ? c : null, 50);
            sizes.Add(page.Items.Count);
            seen.AddRange(page.Items.Select(d => d.Title));
        }
        Assert.Equal([50, 50, 20], sizes);
        Assert.Equal(Enumerable.Range(0, 120).Reverse().Select(i => $"row {i:000}"), seen);
    }

    [Fact]
    public void Through_returns_exactly_the_rows_a_page_shows()
    {
        using var app = new AppFactory();
        for (var i = 0; i < 80; i++) Add(app, $"row {i:000}", minutes: i);
        var first = Store(app).Page(ListFilter.None, null, 50);

        var again = Store(app).Through(ListFilter.None, first.Next!, 2000);

        Assert.Equal(first.Items.Select(d => d.Id), again.Items.Select(d => d.Id));
        Assert.NotNull(again.Next);
        var all = Store(app).Through(ListFilter.None, Store(app).Page(ListFilter.None, first.Next, 50).Next ?? first.Next!, 2000);
        Assert.Equal(80, all.Items.Count + (all.Next is null ? 0 : 30));
    }

    [Fact]
    public void Ids_of_all_results_match_the_filter_in_list_order()
    {
        using var app = new AppFactory();
        var a = Add(app, "Show 1", minutes: 1);
        Add(app, "Other", minutes: 2);
        var b = Add(app, "Show 2", DownloadState.Waiting, minutes: 3);
        Assert.Equal([b.Id, a.Id], Store(app).Ids(new ListFilter("show")));
    }

    // ---------- List Version ----------

    [Fact]
    public void Version_moves_on_add_delete_and_shown_changes_but_not_on_progress()
    {
        using var app = new AppFactory();
        var store = Store(app);
        var v0 = store.Version;
        var d = Add(app, "x", DownloadState.Downloading);
        var v1 = store.Version;
        Assert.True(v1 > v0);

        d.DownloadedBytes = 500;
        d.ProgressPercent = 50;
        d.SpeedBytesPerSecond = 10;
        store.Update(d); // a progress save
        Assert.Equal(v1, store.Version);

        d.State = DownloadState.Done;
        store.Update(d);
        var v2 = store.Version;
        Assert.True(v2 > v1);

        d.ConnectionsOverride = 4;
        store.Update(d);
        Assert.True(store.Version > v2);

        var v3 = store.Version;
        store.Delete(d.Id);
        Assert.True(store.Version > v3);
    }

    // ---------- sites, tray counts ----------

    [Fact]
    public void Sites_are_counted_most_first_and_rows_without_a_url_are_left_out()
    {
        using var app = new AppFactory();
        Add(app, "1", pageUrl: "https://www.b.com/1");
        Add(app, "2", pageUrl: "https://b.com/2");
        Add(app, "3", pageUrl: "https://a.com/3");
        Add(app, "4", pageUrl: null);
        Assert.Equal([("b.com", 2L), ("a.com", 1L)], Store(app).Sites());
    }

    [Fact]
    public void Running_counts_for_the_tray()
    {
        using var app = new AppFactory();
        Add(app, "1", DownloadState.Downloading);
        Add(app, "2", DownloadState.Waiting);
        Add(app, "3", DownloadState.Waiting);
        Add(app, "4", DownloadState.Done);
        Assert.Equal((1, 2), Store(app).CountRunning());
    }

    // ---------- HTTP views ----------

    [Fact]
    public async Task View_answers_the_running_block_a_page_next_and_total_then_more_pages()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        for (var i = 0; i < 60; i++) Add(app, $"Show S01E{i:00}", minutes: i);
        Add(app, "Show running", DownloadState.Waiting, minutes: 100);
        Add(app, "Unrelated", minutes: 200);

        var first = await Get(client, "/api/downloads/view?q=show&limit=25");
        Assert.Equal(["Show running"], Titles(first["running"]));
        Assert.Equal(25, first["items"]!.AsArray().Count);
        Assert.Equal(61, (long)first["total"]!);
        Assert.True((long)first["version"]! > 0);
        Assert.NotNull(first["items"]![0]!["actions"]); // decorated like the whole list

        var titles = Titles(first["items"]);
        var next = (string?)first["next"];
        while (next is not null)
        {
            var more = await Get(client, $"/api/downloads/view?q=show&limit=25&after={Q(next)}");
            Assert.Null(more["running"]);
            titles.AddRange(Titles(more["items"]));
            next = (string?)more["next"];
        }
        Assert.Equal(Enumerable.Range(0, 60).Reverse().Select(i => $"Show S01E{i:00}"), titles);
    }

    [Fact]
    public async Task View_through_refreshes_the_loaded_rows_and_running_poll_is_light()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        for (var i = 0; i < 70; i++) Add(app, $"row {i}", minutes: i);
        var running = Add(app, "now", DownloadState.Downloading, minutes: 500);

        var first = await Get(client, "/api/downloads/view");
        var refreshed = await Get(client, $"/api/downloads/view?through={Q((string)first["next"]!)}");
        Assert.Equal(Titles(first["items"]), Titles(refreshed["items"]));
        Assert.Equal((string)first["next"]!, (string)refreshed["next"]!);
        Assert.Equal(71, (long)refreshed["total"]!);

        var poll = await Get(client, "/api/downloads/view/running");
        Assert.Equal(running.Id, (long)poll["running"]![0]!["id"]!);
        Assert.Equal((long)first["version"]!, (long)poll["version"]!);
    }

    [Fact]
    public async Task Sorted_by_name_pages_and_refreshes_in_name_order()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        string[] titles = ["banana", "Écureuil", "apple", "cherry", "date", "Apple"];
        for (var i = 0; i < titles.Length; i++) Add(app, titles[i], minutes: i);

        var first = await Get(client, "/api/downloads/view?sort=name&limit=4");
        // Case and accents don't count (apple and Apple tie on the title; their file names decide).
        Assert.Equal(["apple", "apple", "banana", "cherry"], Titles(first["items"]).Select(t => t.ToLowerInvariant()));
        var more = await Get(client, $"/api/downloads/view?sort=name&limit=4&after={Q((string)first["next"]!)}");
        Assert.Equal(["date", "Écureuil"], Titles(more["items"]));
        Assert.Null(more["next"]);

        var refreshed = await Get(client, $"/api/downloads/view?sort=name&through={Q((string)first["last"]!)}");
        Assert.Equal(Titles(first["items"]), Titles(refreshed["items"]));
        Assert.NotNull(refreshed["next"]);

        // A cursor from the other order is refused (the page starts over).
        var newest = await Get(client, "/api/downloads/view?limit=2");
        var mixed = await client.GetAsync($"/api/downloads/view?sort=name&after={Q((string)newest["next"]!)}");
        Assert.Equal(HttpStatusCode.BadRequest, mixed.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/downloads/view?sort=size")).StatusCode);
    }

    [Fact]
    public async Task By_name_a_very_long_title_still_pages_and_refreshes()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var longTitle = "a " + string.Concat(Enumerable.Repeat("very long title ", 300)); // ~4,800 characters
        Add(app, longTitle + "one", minutes: 1);
        Add(app, longTitle + "two", minutes: 2);
        Add(app, "zebra", minutes: 3);

        var first = await Get(client, "/api/downloads/view?sort=name&limit=1");
        Assert.True(((string)first["next"]!).Length < 400);
        var more = await Get(client, $"/api/downloads/view?sort=name&limit=5&after={Q((string)first["next"]!)}");
        Assert.Equal(2, more["items"]!.AsArray().Count);
        Assert.Equal("zebra", Titles(more["items"])[^1]);
        var refreshed = await Get(client, $"/api/downloads/view?sort=name&through={Q((string)more["last"]!)}");
        Assert.Equal(3, refreshed["items"]!.AsArray().Count);
    }

    [Fact]
    public async Task The_site_filter_takes_a_host_with_www()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        Add(app, "x", pageUrl: "https://www.youtube.com/watch?v=1");
        var view = await Get(client, "/api/downloads/view?site=WWW.YouTube.com.");
        Assert.Equal(1, (long)view["total"]!);
    }

    [Fact]
    public async Task A_long_refresh_comes_in_parts_and_keeps_every_row()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        Seed(app, 4_600); // 4,570 listed rows, 30 Running
        var lastRow = Store(app).Through(ListFilter.None, new ListCursor("0000", 0), 10_000).Items[^1];
        var through = Q(DownloadStore.CursorOf(lastRow).Encode());

        var first = await Get(client, $"/api/downloads/view?through={through}");
        Assert.Equal(ListEndpoints.MaxThrough, first["items"]!.AsArray().Count);
        var ids = first["items"]!.AsArray().Select(r => (long)r!["id"]!).ToList();
        var rest = (string?)first["rest"];
        var parts = 1;
        while (rest is not null)
        {
            var part = await Get(client, $"/api/downloads/view?through={through}&after={Q(rest)}");
            Assert.Null(part["running"]);
            ids.AddRange(part["items"]!.AsArray().Select(r => (long)r!["id"]!));
            rest = (string?)part["rest"];
            parts++;
        }
        Assert.Equal(3, parts);
        Assert.Equal(4_570, ids.Count);
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(lastRow.Id, ids[^1]);
    }

    [Theory]
    [InlineData("/api/downloads/view?state=Nope")]
    [InlineData("/api/downloads/view?state=7")]
    [InlineData("/api/downloads/view?since=yesterday")]
    [InlineData("/api/downloads/view?limit=0")]
    [InlineData("/api/downloads/view?limit=201")]
    [InlineData("/api/downloads/view?after=xyz")]
    [InlineData("/api/downloads/view?through=")]
    [InlineData("/api/downloads/view/running?state=Nope")]
    public async Task Bad_view_parameters_are_400(string url)
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (string)(await response.Content.ReadFromJsonAsync<JsonObject>())!["error"]!);
    }

    [Theory]
    [InlineData("/api/downloads/view")]
    [InlineData("/api/downloads/view/running")]
    [InlineData("/api/downloads/sites")]
    public async Task Views_need_the_token(string url)
    {
        using var app = new AppFactory();
        using var client = app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task View_filters_by_state_list_and_site_over_http()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        Add(app, "f", DownloadState.Failed, pageUrl: "https://a.com/1");
        Add(app, "p", DownloadState.Paused, pageUrl: "https://b.com/1");
        Add(app, "d", DownloadState.Done, pageUrl: "https://a.com/2");

        var view = await Get(client, "/api/downloads/view?state=Failed&state=Paused");
        Assert.Equal(["f", "p"], Titles(view["items"]).Order());
        view = await Get(client, "/api/downloads/view?site=a.com");
        Assert.Equal(["d", "f"], Titles(view["items"]).Order());
        var sites = (await client.GetFromJsonAsync<JsonArray>("/api/downloads/sites"))!;
        Assert.Equal("a.com", (string)sites[0]!["site"]!);
        Assert.Equal(2, (long)sites[0]!["count"]!);
    }

    // ---------- bulk ----------

    static async Task<JsonObject> Bulk(HttpClient client, object body, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await client.PostAsJsonAsync("/api/downloads/bulk", body);
        Assert.Equal(expected, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    string DoneFile(AppFactory app, string folder, string name)
    {
        var dir = Path.Combine(app.DownloadFolder, folder);
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, name + ".mp4");
        File.WriteAllText(file, "video");
        return file;
    }

    [Fact]
    public async Task Bulk_delete_by_filter_minus_except_keeps_files_unless_asked()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var files = Enumerable.Range(1, 4).Select(i => DoneFile(app, "show", $"Show S01E0{i}")).ToList();
        var rows = files.Select((f, i) => Add(app, $"Show S01E0{i + 1}", minutes: i, filePath: f)).ToList();
        var other = Add(app, "Other");

        var result = await Bulk(client, new { action = "delete", filter = new { q = "show s01" }, except = new[] { rows[3].Id } });
        Assert.Equal(3, (int)result["done"]!);
        Assert.All(files.Take(3), f => Assert.True(File.Exists(f)));
        Assert.Equal([rows[3].Id, other.Id], Store(app).All().Select(d => d.Id).Order());

        result = await Bulk(client, new { action = "delete", deleteFile = true, ids = new[] { rows[3].Id, 999_999L } });
        Assert.Equal(1, (int)result["done"]!);
        Assert.Equal(1, (int)result["skipped"]!);
        Assert.False(File.Exists(files[3]));
        Assert.Empty(result["filesNotDeleted"]!.AsArray());
    }

    [Fact]
    public async Task Bulk_by_filter_does_nothing_when_the_matches_changed_since_the_person_looked()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        Add(app, "Show 1");
        Add(app, "Show 2", minutes: 1);
        var seen = 2;
        Add(app, "Show 3", minutes: 2); // added after the dialog said "Delete 2 Downloads"

        var changed = await Bulk(client, new { action = "delete", filter = new { q = "show" }, expect = seen }, HttpStatusCode.Conflict);
        Assert.Equal("changed", (string)changed["error"]!);
        Assert.Equal(3, (int)changed["count"]!);
        Assert.Equal(3, Store(app).All().Count);

        var result = await Bulk(client, new { action = "delete", filter = new { q = "show" }, expect = 3 });
        Assert.Equal(3, (int)result["done"]!);
    }

    [Fact]
    public async Task Bulk_resume_retry_and_pause_skip_rows_whose_state_does_not_allow_it()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var failed = Add(app, "f", DownloadState.Failed);
        var done = Add(app, "d", DownloadState.Done);

        var result = await Bulk(client, new { action = "resume", ids = new[] { failed.Id, done.Id } });
        Assert.Equal(0, (int)result["done"]!);
        Assert.Equal(2, (int)result["skipped"]!);

        result = await Bulk(client, new { action = "pause", ids = new[] { done.Id } });
        Assert.Equal(1, (int)result["skipped"]!);
    }

    [Fact]
    public async Task Bulk_open_folder_opens_each_folder_once_and_asks_beyond_five()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        var series = Enumerable.Range(1, 3).Select(i => Add(app, $"S{i}", filePath: DoneFile(app, "series", $"S{i}"))).ToList();
        var single = Add(app, "Movie", filePath: DoneFile(app, "movies", "Movie"));
        var notDone = Add(app, "Running", DownloadState.Waiting);

        var result = await Bulk(client, new { action = "open-folder", ids = series.Select(s => s.Id).Append(single.Id).Append(notDone.Id) });
        Assert.Equal(2, (int)result["foldersOpened"]!);
        Assert.Equal(1, (int)result["skipped"]!);
        Assert.Equal(2, app.FolderOpener.Shown.Count);

        var many = Enumerable.Range(1, 6).Select(i => Add(app, $"M{i}", filePath: DoneFile(app, $"f{i}", $"M{i}"))).ToList();
        var ask = await Bulk(client, new { action = "open-folder", ids = many.Select(m => m.Id) }, HttpStatusCode.Conflict);
        Assert.Equal("confirm", (string)ask["error"]!);
        Assert.Equal(6, (int)ask["folders"]!);
        Assert.Equal(2, app.FolderOpener.Shown.Count);

        result = await Bulk(client, new { action = "open-folder", ids = many.Select(m => m.Id), confirm = true });
        Assert.Equal(6, (int)result["foldersOpened"]!);
    }

    [Fact]
    public async Task Bulk_rejects_bad_bodies()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        await Bulk(client, new { action = "explode", ids = new[] { 1 } }, HttpStatusCode.BadRequest);
        await Bulk(client, new { action = "delete" }, HttpStatusCode.BadRequest);
        await Bulk(client, new { action = "delete", ids = new[] { 1 }, filter = new { q = "x" } }, HttpStatusCode.BadRequest);
        await Bulk(client, new { action = "delete", filter = new { state = new[] { "Nope" } } }, HttpStatusCode.BadRequest);
        await Bulk(client, new { action = "delete", ids = Enumerable.Range(0, 10_001) }, HttpStatusCode.BadRequest);
        using var anonymous = app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.PostAsJsonAsync("/api/downloads/bulk", new { action = "delete", ids = new[] { 1 } })).StatusCode);
    }

    // ---------- speed with 10,000 Downloads ----------

    /// <summary>10,000 rows in one transaction: 60 sites, a 30-episode series, accents, 30 Running.</summary>
    static void Seed(AppFactory app, int count)
    {
        _ = app.Services;
        using var c = new SqliteConnection($"Data Source={Path.Combine(app.RootDir, DownloadStore.FileName)};Pooling=False");
        c.Open();
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO downloads (page_url, title, format_id, format_label, state, downloaded_bytes, file_path, created_at,
                output_stem, waiting_order, kind, site, search_text)
            VALUES ($page, $title, '18', '360p', $state, 0, $file, $at, $stem, $order, 'Video', $site, $text)
            """;
        string[] names = ["Concert", "Épisode", "Tutorial", "Documentaire", "Interview", "Trailer"];
        for (var i = 0; i < count; i++)
        {
            var d = new Download
            {
                PageUrl = $"https://www.site{i % 60}.com/v/{i}",
                Title = i < 30 ? $"Great Show S01E{i + 1:00}" : $"{names[i % names.Length]} {i}",
                State = i >= count - 30 ? (i % 2 == 0 ? DownloadState.Downloading : DownloadState.Waiting)
                    : i % 50 == 0 ? DownloadState.Failed : DownloadState.Done,
                CreatedAt = T0.AddMinutes(i),
                OutputStem = Path.Combine(app.DownloadFolder, $"stem{i}"),
            };
            d.FilePath = d.State == DownloadState.Done ? d.OutputStem + ".mp4" : null;
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$page", d.PageUrl);
            cmd.Parameters.AddWithValue("$title", d.Title);
            cmd.Parameters.AddWithValue("$state", d.State.ToString());
            cmd.Parameters.AddWithValue("$file", (object?)d.FilePath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$at", d.CreatedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$stem", d.OutputStem);
            cmd.Parameters.AddWithValue("$order", i + 1);
            cmd.Parameters.AddWithValue("$site", SearchText.SiteOf(d));
            cmd.Parameters.AddWithValue("$text", SearchText.Of(d));
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    static double MedianMs(Action action)
    {
        action(); // warm-up
        var times = new List<double>();
        for (var i = 0; i < 5; i++)
        {
            var sw = Stopwatch.StartNew();
            action();
            times.Add(sw.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        return times[2];
    }

    const double MaxMs = 50;

    [Fact]
    public async Task Ten_thousand_downloads_stay_fast()
    {
        using var app = new AppFactory();
        using var client = app.CreateAuthedClient();
        Seed(app, 10_000);
        var store = Store(app);
        var scheduler = app.Services.GetRequiredService<DownloadScheduler>();
        var series = new ListFilter("great show s01");
        var through500 = store.Page(ListFilter.None, null, 500).Next!;

        var timings = new Dictionary<string, double>
        {
            ["first page"] = MedianMs(() => scheduler.Page(ListFilter.None, null, 50)),
            ["first page by name"] = MedianMs(() => Assert.Equal(50, scheduler.Page(new ListFilter(ByName: true), null, 50).Items.Count)),
            ["series search"] = MedianMs(() => Assert.Equal(30, store.Page(series, null, 50).Items.Count)),
            ["running"] = MedianMs(() => Assert.Equal(30, scheduler.Running(ListFilter.None).Count)),
            ["through 500"] = MedianMs(() => Assert.Equal(500, scheduler.Through(ListFilter.None, through500, 2000).Items.Count)),
            ["sites"] = MedianMs(() => Assert.Equal(60, store.Sites().Count)),
            ["count"] = MedianMs(() => store.Count(series)),
            ["tray counts"] = MedianMs(() => store.CountRunning()),
            ["file name check"] = MedianMs(() => store.Stems()),
            ["http first page"] = MedianMs(() => client.GetAsync("/api/downloads/view").GetAwaiter().GetResult().EnsureSuccessStatusCode()),
            ["http series"] = MedianMs(() => client.GetAsync("/api/downloads/view?q=great+show+s01").GetAwaiter().GetResult().EnsureSuccessStatusCode()),
            ["http running"] = MedianMs(() => client.GetAsync("/api/downloads/view/running").GetAwaiter().GetResult().EnsureSuccessStatusCode()),
        };
        var slow = timings.Where(t => t.Value > MaxMs).Select(t => $"{t.Key}: {t.Value:0.0} ms").ToList();
        Assert.True(slow.Count == 0, "Too slow with 10,000 Downloads: " + string.Join(", ", slow)
            + " | all: " + string.Join(", ", timings.Select(t => $"{t.Key} {t.Value:0.0}")));

        // The series is found whole in one search, over HTTP too.
        var view = await Get(client, "/api/downloads/view?q=great+show+s01");
        Assert.Equal(30, (long)view["total"]!);
    }
}
