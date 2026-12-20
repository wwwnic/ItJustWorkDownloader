using System.Globalization;
using DownloadManager.App.Engine;

namespace DownloadManager.App.Downloads;

/// <summary>Search and quick filters in a bulk body (same meaning as the view's query parameters).</summary>
public sealed record BulkFilter(string? Q, string[]? State, string? Site, string? Since, string? Location = null, bool? Watched = null, bool InProgress = false);

/// <summary>
/// Bulk action on a Selection: either <c>Ids</c>, or <c>Filter</c> (every matching Download, resolved now) minus
/// <c>Except</c>. Confirm: go ahead with opening more than <see cref="ListEndpoints.FoldersWithoutAsking"/> folders.
/// Expect (with a filter): how many the person saw; another number now → 409 changed, nothing done.
/// </summary>
public sealed record BulkBody(string? Action, bool? DeleteFile, long[]? Ids, BulkFilter? Filter, long[]? Except, bool? Confirm,
    long? Expect = null, long? SourceId = null, long? DestinationId = null,
    string? DestinationName = null, long? ExpectVersion = null, BulkFilter? Scope = null, string? ExpectHash = null);

/// <summary>
/// The Download List views (Search, quick filters, Running block, keyset pages) and bulk actions on a Selection
/// (download-list-search). <c>GET /api/downloads</c> (the whole list) stays as it is in <see cref="DownloadEndpoints"/>.
/// </summary>
public static class ListEndpoints
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;
    /// <summary>Most rows one refresh (<c>through</c>) answers; beyond that, <c>rest</c> says where the next part starts.</summary>
    public const int MaxThrough = 2000;
    public const int MaxIds = 10_000;
    /// <summary>Open folder on a Selection opens this many folders without asking first.</summary>
    public const int FoldersWithoutAsking = 5;

    static readonly string[] BulkActions = ["pause", "resume", "retry", "open-folder", "delete"];

    static ListFilter? ViewFilter(IQueryCollection q) =>
        Filter(q["q"], q["state"], q["site"], q["since"], q["location"], q["watched"]);

    static (IReadOnlyList<Download> Running, object Summary, long Total) LiveView(
        DownloadScheduler scheduler, DownloadStore store, ListFilter filter)
    {
        var global = store.StateCounts(ListFilter.None);
        var counts = store.StateCounts(filter);
        var total = filter.StatesAmong(Enum.GetValues<DownloadState>()).Sum(state => counts[state]);
        var running = scheduler.Running(filter);
        var speedCandidates = filter.States is { Count: > 0 } states && !states.Contains(DownloadState.Downloading)
            ? scheduler.Running(filter with { States = [DownloadState.Downloading] })
            : running;
        double bytesPerSecond = 0;
        int reporting = 0;
        foreach (var row in speedCandidates)
        {
            if (row.State != DownloadState.Downloading || row.SpeedBytesPerSecond is not double speed) continue;
            bytesPerSecond += speed;
            reporting++;
        }
        return (running, new { global, counts, bytesPerSecond, reporting }, total);
    }

    public static IEndpointRouteBuilder MapListEndpoints(this IEndpointRouteBuilder app)
    {
        // View: { version, running, items, next, last, total }. First page (no after) and refresh (through) carry
        // running and total; a next page only items, next and last. last: cursor of the last item (for a later refresh).
        // A refresh answers at most MaxThrough rows; rest then says where its next part starts (through + after=rest).
        // sort: newest (default) or name; cursors belong to one order.
        app.MapGet("/api/downloads/view", (HttpRequest request, DownloadScheduler scheduler, DownloadStore store, SitePolicy sites) =>
        {
            var q = request.Query;
            if (ViewFilter(q) is not { } filter)
                return BadFilter();
            var version = scheduler.ListVersion; // read first: a change during the reads shows on the next poll
            store.RequireLocation(filter);
            switch ((string?)q["sort"])
            {
                case null or "" or "newest": break;
                case "name": filter = filter with { ByName = true }; break;
                default: return Bad("sort must be newest or name");
            }
            bool Fits(ListCursor? c) => c is null || c.ByName == filter.ByName; // a cursor from the other order: start over
            if (q.ContainsKey("through"))
            {
                if (!ListCursor.TryDecode(q["through"], out var through) || !Fits(through))
                    return Bad("through is not a cursor from this list");
                ListCursor? from = null;
                if (q.ContainsKey("after") && (!ListCursor.TryDecode(q["after"], out from) || !Fits(from)))
                    return Bad("after is not a cursor from this list");
                var page = scheduler.Through(filter, through!, MaxThrough, from);
                // rest: the cap stopped this part before `through`; the page asks again with after=rest.
                var rest = page.Items.Count == MaxThrough && page.Last != through ? Last(page) : null;
                if (from is not null)
                    return Results.Ok(new { version, items = page.Items, next = page.Next?.Encode(), last = Last(page), rest });
                var live = LiveView(scheduler, store, filter);
                return Results.Ok(new
                {
                    version, live.Running, items = page.Items, next = page.Next?.Encode(), last = Last(page),
                    rest, live.Total, live.Summary, holds = sites.Holds(),
                });
            }
            var limit = DefaultLimit;
            if (q.ContainsKey("limit") && (!int.TryParse(q["limit"], NumberStyles.None, CultureInfo.InvariantCulture, out limit)
                                          || limit < 1 || limit > MaxLimit))
                return Bad($"limit must be 1 to {MaxLimit}");
            ListCursor? after = null;
            if (q.ContainsKey("after") && (!ListCursor.TryDecode(q["after"], out after) || !Fits(after)))
                return Bad("after is not a cursor from this list");
            if (after is not null)
            {
                var more = scheduler.Page(filter, after, limit);
                return Results.Ok(new { version, items = more.Items, next = more.Next?.Encode(), last = Last(more) });
            }
            var first = scheduler.Page(filter, null, limit);
            var initial = LiveView(scheduler, store, filter);
            return Results.Ok(new
            {
                version, initial.Running, items = first.Items, next = first.Next?.Encode(), last = Last(first),
                initial.Total, initial.Summary, holds = sites.Holds(),
            });
        });

        // The page's every-second poll: the Running block (live progress) and the List Version.
        app.MapGet("/api/downloads/view/running", (HttpRequest request, DownloadScheduler scheduler, DownloadStore store, SitePolicy sites) =>
        {
            var q = request.Query;
            if (ViewFilter(q) is not { } filter)
                return BadFilter();
            var version = scheduler.ListVersion;
            store.RequireLocation(filter);
            var live = LiveView(scheduler, store, filter);
            return Results.Ok(new { version, live.Running, live.Summary, holds = sites.Holds() });
        });

        // Sites in the Download List, most Downloads first (the Site filter).
        app.MapGet("/api/downloads/sites", (DownloadStore store) =>
            Results.Ok(store.Sites().Select(s => new { site = s.Site, count = s.Count })));

        // Bulk action on a Selection → { done, skipped, filesNotDeleted, foldersOpened }.
        app.MapPost("/api/downloads/bulk", async (BulkBody body, DownloadScheduler scheduler, DownloadStore store, IFolderOpener opener) =>
        {
            var action = body.Action?.Trim().ToLowerInvariant();
            if (action is null) return Bad("Specify an action.");
            if ((body.Ids is null) == (body.Filter is null))
                return Bad("give either ids or filter");
            if (body.Ids is { Length: > MaxIds })
                return Bad($"at most {MaxIds} ids");
            // Scope can only restrict explicit IDs. It must never turn them into "all results".
            if (body.Scope is not null && body.Ids is null) return Bad("Scope requires explicit ids.");
            var filter = (body.Filter ?? body.Scope) is { } f ? Filter(f.Q, f.State ?? [], f.Site, f.Since, f.Location, f.InProgress ? "progress" : f.Watched?.ToString()) : ListFilter.None;
            if (filter is null) return BadFilter();
            var selection = new Selection(filter, body.Ids, body.Except,
                body.Expect ?? body.Ids?.Distinct().Count(), body.ExpectVersion);
            if (action == "preview-filing")
            {
                if (body.Filter is null || body.Expect is null || body.ExpectVersion is null)
                    return Bad("Preview requires a filter, count and version.");
                return Results.Ok(new { expectHash = store.PreviewFiling(selection) });
            }
            if (!BulkActions.Contains(action))
                return FileSelection(body, action, selection, store);

            IReadOnlyList<long> ids;
            if (body.Filter is not null || body.Scope is not null)
            {
                store.RequireLocation(filter);
                var except = new HashSet<long>(body.Except ?? []);
                ids = store.Ids(filter, body.Ids).Where(id => !except.Contains(id)).ToList();
                // Check after materializing IDs. Subsequent writes can't expand this snapshot.
                selection.Check(ids.Count, store.Version);
            }
            else ids = body.Ids!.Distinct().ToList();

            if (action == "open-folder") return OpenFolders(ids, scheduler, opener, body.Confirm == true);

            int done = 0, skipped = 0;
            var notDeleted = new List<object>();
            foreach (var id in ids)
            {
                try
                {
                    switch (action)
                    {
                        case "delete":
                            var title = scheduler.Get(id)?.Title;
                            if (await scheduler.DeleteAsync(id, body.DeleteFile == true) is not { } result) { skipped++; continue; }
                            if (body.DeleteFile == true && !result.FileDeleted) notDeleted.Add(new { id, title });
                            break;
                        case "pause":
                            if (scheduler.Get(id) is not { State: DownloadState.Downloading or DownloadState.Waiting }
                                || await scheduler.PauseAsync(id) is null) { skipped++; continue; }
                            break;
                        case "resume":
                            if (scheduler.Get(id) is not { State: DownloadState.Paused }
                                || await scheduler.ResumeAsync(id) is null) { skipped++; continue; }
                            break;
                        case "retry":
                            if (scheduler.Get(id) is not { State: DownloadState.Failed }
                                || await scheduler.RetryAsync(id) is null) { skipped++; continue; }
                            break;
                    }
                    done++;
                }
                catch (InvalidTransitionException)
                {
                    skipped++; // its state changed since the page showed it
                }
            }
            return Results.Ok(new { done, skipped, filesNotDeleted = notDeleted, foldersOpened = 0 });
        });

        return app;
    }

    static IResult FileSelection(BulkBody body, string action, Selection selection, DownloadStore store)
    {
        var filter = selection.Filter;
        var name = body.DestinationName?.Trim();
        if (name == "" || (name is not null && body.DestinationId is not null))
            return Bad("Choose a collection or enter a new name.");
        var hasDestination = name is not null || body.DestinationId is > 0;
        var valid = action switch
        {
            "add-to-collection" => body.SourceId is null && hasDestination,
            "move-to-collection" => body.SourceId is > 0 && hasDestination,
            "remove-from-collection" => body.SourceId is > 0 && body.DestinationId is null && name is null,
            _ => false,
        };
        if (!valid)
            return Bad("Specify the source for move or remove, and the destination for add or move.");
        if (body.SourceId is long source && filter.Location is long location && source != location)
            return Bad("The source must be the open collection.");
        if (body.DestinationId is long destination && (destination == body.SourceId || destination == filter.Location))
            return Bad("Choose another collection.");

        if (body.ExpectHash is not null && (body.Filter is null || body.Expect is null))
            return Bad("A filing preview requires a filter and count.");
        var result = store.ChangeMembership(selection, body.SourceId, body.DestinationId, name, body.ExpectHash);
        return Results.Ok(new
        {
            result.Done, result.AlreadyPresent, result.DestinationId, skipped = body.SourceId.HasValue ? 0 : result.AlreadyPresent,
            filesNotDeleted = Array.Empty<object>(), foldersOpened = 0,
        });
    }

    /// <summary>
    /// Opens the folder of each Done Download with a file, once per distinct folder (the first file there is shown).
    /// More than <see cref="FoldersWithoutAsking"/> folders without confirm → 409 "confirm" with the number.
    /// </summary>
    static IResult OpenFolders(IReadOnlyList<long> ids, DownloadScheduler scheduler, IFolderOpener opener, bool confirm)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var byFolder = new Dictionary<string, string>(comparer);
        var skipped = 0;
        foreach (var id in ids)
        {
            if (scheduler.Get(id) is { State: DownloadState.Done, FilePath: { } file } && File.Exists(file))
                byFolder.TryAdd(Path.GetDirectoryName(file) ?? file, file);
            else skipped++;
        }
        if (byFolder.Count > FoldersWithoutAsking && !confirm)
            return Results.Conflict(new
            {
                error = "confirm", message = $"This opens {byFolder.Count} folders", folders = byFolder.Count,
            });
        try
        {
            foreach (var file in byFolder.Values) opener.ShowFile(file);
        }
        catch (Exception e)
        {
            return Results.Json(new { error = "open_failed", message = $"Could not open the folder: {e.Message}" },
                statusCode: StatusCodes.Status500InternalServerError);
        }
        return Results.Ok(new
        {
            done = ids.Count - skipped, skipped, filesNotDeleted = Array.Empty<object>(), foldersOpened = byFolder.Count,
        });
    }

    /// <summary>Parses the filter parameters; null when one is bad.</summary>
    static ListFilter? Filter(string? q, IEnumerable<string?> states, string? site, string? since, string? location, string? watched)
    {
        bool? watch = null;
        if (watched is not (null or "progress"))
        {
            if (!bool.TryParse(watched, out var value)) return null;
            watch = value;
        }
        long? scope = null;
        if (location == "uncategorized") scope = ListFilter.Uncategorized;
        else if (location is not null)
        {
            if (!long.TryParse(location, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
                return null;
            scope = id;
        }
        var parsed = new List<DownloadState>();
        foreach (var s in states)
        {
            if (string.IsNullOrWhiteSpace(s)) continue;
            foreach (var part in s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!Enum.TryParse<DownloadState>(part, ignoreCase: true, out var state) || !Enum.IsDefined(state)
                    || int.TryParse(part, out _))
                    return null;
                if (!parsed.Contains(state)) parsed.Add(state);
            }
        }
        DateTimeOffset? from = null;
        if (!string.IsNullOrWhiteSpace(since))
        {
            if (!DateTimeOffset.TryParse(since, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
                return null;
            from = at;
        }
        if (q is { Length: > 500 } || site is { Length: > 300 }) return null;
        return new ListFilter(string.IsNullOrWhiteSpace(q) ? null : q, parsed, string.IsNullOrWhiteSpace(site) ? null : site, from,
            Location: scope, Watched: watch, InProgress: watched == "progress");
    }

    static string? Last(ListPage page) => page.Last?.Encode();

    static IResult BadFilter() =>
        Bad("bad filter: check state, watched, date, search, site and location (uncategorized or a collection ID)");

    static IResult Bad(string message) => Results.BadRequest(new { error = "bad_request", message });
}
