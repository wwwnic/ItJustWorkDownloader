using System.Globalization;
using DownloadManager.App.Engine;

namespace DownloadManager.App.Downloads;

/// <summary>Search and quick filters in a bulk body (same meaning as the view's query parameters).</summary>
public sealed record BulkFilter(string? Q, string[]? State, string? Site, string? Since);

/// <summary>
/// Bulk action on a Selection: either <c>Ids</c>, or <c>Filter</c> (every matching Download, resolved now) minus
/// <c>Except</c>. Confirm: go ahead with opening more than <see cref="ListEndpoints.FoldersWithoutAsking"/> folders.
/// Expect (with a filter): how many the person saw; another number now → 409 changed, nothing done.
/// </summary>
public sealed record BulkBody(string? Action, bool? DeleteFile, long[]? Ids, BulkFilter? Filter, long[]? Except, bool? Confirm,
    long? Expect = null);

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

    public static IEndpointRouteBuilder MapListEndpoints(this IEndpointRouteBuilder app)
    {
        // View: { version, running, items, next, last, total }. First page (no after) and refresh (through) carry
        // running and total; a next page only items, next and last. last: cursor of the last item (for a later refresh).
        // A refresh answers at most MaxThrough rows; rest then says where its next part starts (through + after=rest).
        // sort: newest (default) or name; cursors belong to one order.
        app.MapGet("/api/downloads/view", (HttpRequest request, DownloadScheduler scheduler, DownloadStore store, SitePolicy sites) =>
        {
            if (Filter(request.Query["q"], request.Query["state"], request.Query["site"], request.Query["since"]) is not { } filter)
                return BadFilter();
            var q = request.Query;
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
                var version = scheduler.ListVersion; // read first: a change during the reads shows on the next poll
                var page = scheduler.Through(filter, through!, MaxThrough, from);
                // rest: the cap stopped this part before `through`; the page asks again with after=rest.
                var rest = page.Items.Count == MaxThrough && page.Last != through ? Last(page) : null;
                if (from is not null)
                    return Results.Ok(new { version, items = page.Items, next = page.Next?.Encode(), last = Last(page), rest });
                return Results.Ok(new
                {
                    version, running = scheduler.Running(filter), items = page.Items, next = page.Next?.Encode(), last = Last(page),
                    rest, total = store.Count(filter), holds = sites.Holds(),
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
                var atVersion = scheduler.ListVersion;
                var more = scheduler.Page(filter, after, limit);
                return Results.Ok(new { version = atVersion, items = more.Items, next = more.Next?.Encode(), last = Last(more) });
            }
            var v = scheduler.ListVersion;
            var first = scheduler.Page(filter, null, limit);
            return Results.Ok(new
            {
                version = v, running = scheduler.Running(filter), items = first.Items, next = first.Next?.Encode(), last = Last(first),
                total = store.Count(filter), holds = sites.Holds(),
            });
        });

        // The page's every-second poll: the Running block (live progress) and the List Version.
        app.MapGet("/api/downloads/view/running", (HttpRequest request, DownloadScheduler scheduler, SitePolicy sites) =>
        {
            if (Filter(request.Query["q"], request.Query["state"], request.Query["site"], request.Query["since"]) is not { } filter)
                return BadFilter();
            var version = scheduler.ListVersion;
            return Results.Ok(new { version, running = scheduler.Running(filter), holds = sites.Holds() });
        });

        // Sites in the Download List, most Downloads first (the Site filter).
        app.MapGet("/api/downloads/sites", (DownloadStore store) =>
            Results.Ok(store.Sites().Select(s => new { site = s.Site, count = s.Count })));

        // Bulk action on a Selection → { done, skipped, filesNotDeleted, foldersOpened }.
        app.MapPost("/api/downloads/bulk", async (BulkBody body, DownloadScheduler scheduler, DownloadStore store, IFolderOpener opener) =>
        {
            var action = body.Action?.Trim().ToLowerInvariant();
            if (action is null || !BulkActions.Contains(action))
                return Bad("action must be one of " + string.Join(", ", BulkActions));
            if ((body.Ids is null) == (body.Filter is null))
                return Bad("give either ids or filter");
            if (body.Ids is { Length: > MaxIds })
                return Bad($"at most {MaxIds} ids");
            IReadOnlyList<long> ids;
            if (body.Filter is { } f)
            {
                if (Filter(f.Q, f.State ?? [], f.Site, f.Since) is not { } filter) return BadFilter();
                var except = new HashSet<long>(body.Except ?? []);
                ids = store.Ids(filter).Where(id => !except.Contains(id)).ToList();
                // The number the person confirmed: a Download added (or newly matching) since is never acted on unseen.
                if (body.Expect is { } expected && expected != ids.Count)
                    return Results.Conflict(new
                    {
                        error = "changed",
                        message = $"The list changed: {ids.Count} now match, not {expected}. Check the selection and try again.",
                        count = ids.Count,
                    });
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
    static ListFilter? Filter(string? q, IEnumerable<string?> states, string? site, string? since)
    {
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
        return new ListFilter(string.IsNullOrWhiteSpace(q) ? null : q, parsed, string.IsNullOrWhiteSpace(site) ? null : site, from);
    }

    static string? Last(ListPage page) => page.Last?.Encode();

    static IResult BadFilter() =>
        Bad("bad filter: state must be Downloading, Waiting, Paused, Done or Failed, since an ISO date and time");

    static IResult Bad(string message) => Results.BadRequest(new { error = "bad_request", message });
}
