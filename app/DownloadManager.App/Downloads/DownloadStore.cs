using System.Globalization;
using System.Text.Json;
using DownloadManager.App.Settings;
using Microsoft.Data.Sqlite;

namespace DownloadManager.App.Downloads;

/// <summary>
/// Persists the Download List in SQLite (table downloads; each row also keeps its <see cref="DuplicateKey"/>, so the
/// "already downloaded" check only sees what is still in the list). The database file sits next to the settings file.
/// Thread-safe; every call opens its own short-lived connection (no pooling, so the file is released).
/// </summary>
public sealed partial class DownloadStore
{
    public const string FileName = "downloads.db";

    // Older videos have no format metadata. Their final size is already in SQLite.
    const string VideoBytes = "COALESCE(source_bytes, CASE WHEN state = 'Done' THEN total_bytes END)";
    const string Media = "(kind = 'Video' OR is_media(COALESCE(file_path, output_stem)))";
    const string Unwatched = Media + " AND watched_at IS NULL AND resume_seconds = 0";
    readonly string connectionString;
    readonly Lock gate = new();

    public DownloadStore(SettingsStore settings)
    {
        var path = Path.Combine(Path.GetDirectoryName(settings.FilePath)!, FileName);
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, ForeignKeys = true }.ToString();
        Execute("""
            CREATE TABLE IF NOT EXISTS downloads (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                page_url TEXT NULL,
                media_url TEXT NULL,
                title TEXT NOT NULL,
                format_id TEXT NOT NULL,
                format_label TEXT NOT NULL,
                state TEXT NOT NULL,
                progress_percent REAL NULL,
                downloaded_bytes INTEGER NOT NULL,
                total_bytes INTEGER NULL,
                speed REAL NULL,
                file_path TEXT NULL,
                error_message TEXT NULL,
                created_at TEXT NOT NULL,
                output_stem TEXT NOT NULL,
                waiting_order INTEGER NOT NULL DEFAULT 0
            )
            """);
        // Older databases: tickets 06-08 named the column queue_order (rename it, values kept);
        // before ticket 06 it is missing (add it, Waiting order = insertion order).
        if (!HasColumn("waiting_order"))
            Execute(HasColumn("queue_order")
                ? "ALTER TABLE downloads RENAME COLUMN queue_order TO waiting_order"
                : "ALTER TABLE downloads ADD COLUMN waiting_order INTEGER NOT NULL DEFAULT 0");
        Execute("UPDATE downloads SET waiting_order = id WHERE waiting_order = 0");
        // File Downloads: existing rows are videos. Each column on its own, so an upgrade cut short finishes next time.
        foreach (var (column, type) in new[]
                 {
                     ("kind", "TEXT NOT NULL DEFAULT 'Video'"), ("referrer", "TEXT NULL"),
                     ("cookies", "TEXT NULL"), ("user_agent", "TEXT NULL"), ("origin", "TEXT NULL"),
                     ("connections", "INTEGER NULL"),
                     // Search and quick filters (download-list-search): filled below for rows from before.
                     ("site", "TEXT NULL"), ("search_text", "TEXT NULL"),
                     // "Already downloaded" check (only-what-i-have): filled below for rows from before.
                     ("duplicate_key", "TEXT NULL"),
                     ("watch_page_url", "TEXT NULL"),
                     ("watched_at", "TEXT NULL"),
                     ("resume_seconds", "INTEGER NOT NULL DEFAULT 0"),
                     ("playback_length", "INTEGER NOT NULL DEFAULT 0"),
                     ("source_bytes", "INTEGER NULL"), ("size_exact", "INTEGER NOT NULL DEFAULT 0"),
                     ("duration_seconds", "REAL NULL"),
                     ("batch_mode", "TEXT NULL"), ("force_duplicate", "INTEGER NOT NULL DEFAULT 0"),
                     ("duplicate_warning", "INTEGER NOT NULL DEFAULT 0"),
                     ("file_reassigned", "INTEGER NOT NULL DEFAULT 0"),
                 })
            if (!HasColumn(column)) Execute($"ALTER TABLE downloads ADD COLUMN {column} {type}");
        Execute($"""
            CREATE INDEX IF NOT EXISTS downloads_created ON downloads (created_at DESC, id DESC);
            CREATE INDEX IF NOT EXISTS downloads_state ON downloads (state, waiting_order);
            CREATE INDEX IF NOT EXISTS downloads_site ON downloads (site);
            CREATE INDEX IF NOT EXISTS downloads_stem ON downloads (output_stem COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS downloads_duration ON downloads (duration_seconds) WHERE duration_seconds IS NOT NULL;
            CREATE INDEX IF NOT EXISTS downloads_video_bytes ON downloads ({VideoBytes}) WHERE kind = 'Video';
            CREATE INDEX IF NOT EXISTS downloads_duplicate ON downloads (duplicate_key);
            """);
        Execute(CollectionSchema);
        foreach (var (column, type) in new[] {
            ("is_folder", "INTEGER NOT NULL DEFAULT 0"),
            ("parent_id", "INTEGER REFERENCES collections(id) ON DELETE SET NULL"),
            ("sort_order", "INTEGER")
        })
            if (!HasColumn(column, "collections")) Execute($"ALTER TABLE collections ADD COLUMN {column} {type}");
        Execute("CREATE INDEX IF NOT EXISTS collection_parent ON collections(parent_id)");
        FillSearchText();
        Execute($"CREATE INDEX IF NOT EXISTS downloads_name_key ON downloads ({NameKeySql}, id);");
        // Older databases kept the keys in a Download History table, deleted rows included: keep the keys of the rows
        // still listed (a File Download's link), forget the rest. Safe to stop halfway: it runs again next start.
        if (Query<long>("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'history'") > 0)
            Execute("""
                UPDATE downloads SET duplicate_key = (SELECT key FROM history WHERE download_id = downloads.id ORDER BY id LIMIT 1)
                    WHERE duplicate_key IS NULL;
                DROP TABLE history;
                """);
        FillDuplicateKeys();
    }

    /// <summary>Rows in the list asked for at <paramref name="key"/> (<see cref="DuplicateKey"/>), newest first.</summary>
    public IReadOnlyList<Download> WithDuplicateKey(string key) =>
        Query("WHERE duplicate_key = $key ORDER BY created_at DESC, id DESC", ("$key", key));

    // Keep popup lookups separate from Create's duplicate rules. Only offer a finished file we still have.
    internal Download? SavedVideo(string url)
    {
        const string finished = "state = 'Done' ORDER BY created_at DESC, id DESC";
        static bool Available(Download d) =>
            (d.Kind == DownloadKind.Video || Playback.PlaybackLinks.IsMediaFile(d.FilePath)) && File.Exists(d.FilePath);
        var exact = Query("WHERE duplicate_key = $key AND " + finished, ("$key", DuplicateKey.For(url)!));
        if (exact.FirstOrDefault(Available) is { } found) return found;

        // A timestamp or playlist changes the URL but not the YouTube video. Keep the index prefix literal.
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Host is not ("www.youtube.com" or "youtube.com" or "m.youtube.com") || uri.AbsolutePath != "/watch")
            return null;
        var id = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query)["v"].ToString();
        if (id.Length != 11 || !id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')) return null;
        var key = "https://www.youtube.com/watch?v=" + id;
        return Query("WHERE (duplicate_key = $key OR duplicate_key GLOB $more) AND " + finished,
            ("$key", key), ("$more", key + "&*")).FirstOrDefault(Available);
    }

    // Bound the work even for large collections of same-length clips. A match must
    // have either compatible durations or matching sizes when duration is missing.
    internal IEnumerable<Download> VideoCandidates(Download video)
    {
        if (video.DurationSeconds is double seconds)
            foreach (var row in Query("WHERE duration_seconds BETWEEN $low AND $high AND kind = 'Video' ORDER BY id DESC LIMIT 64",
                         ("$low", seconds - VideoMatch.Seconds), ("$high", seconds + VideoMatch.Seconds)))
                yield return row;
        if (video.SourceSizeBytes is long bytes)
        {
            var missing = video.DurationSeconds is null ? "" : "AND duration_seconds IS NULL";
            foreach (var row in Query($"WHERE {VideoBytes} BETWEEN $low AND $high AND kind = 'Video' {missing} ORDER BY id DESC LIMIT 64",
                         ("$low", bytes * (1 - VideoMatch.Tolerance)), ("$high", bytes * (1 + VideoMatch.Tolerance))))
                yield return row;
        }
    }

    bool HasColumn(string name, string table = "downloads") =>
        Query<long>($"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{name}'") > 0;

    const string Columns =
        "page_url, media_url, title, format_id, format_label, state, progress_percent, downloaded_bytes, " +
        "total_bytes, speed, file_path, error_message, created_at, output_stem, waiting_order, kind, referrer, cookies, user_agent, origin, connections, " +
        "site, search_text, watch_page_url, source_bytes, size_exact, duration_seconds, batch_mode, force_duplicate, duplicate_warning";

    /// <summary>A Waiting order after every existing one (for a Download becoming Waiting).</summary>
    public long NextWaitingOrder() => Query<long>("SELECT COALESCE(MAX(waiting_order), 0) + 1 FROM downloads");

    /// <summary>Inserts <paramref name="d"/> and sets its Id. DuplicateKey: what the "already downloaded" check finds it by.</summary>
    public void Insert(Download d, string? duplicateKey = null) => InsertBatch([(d, duplicateKey)]);

    internal void InsertBatch(IReadOnlyList<(Download Row, string? Key)> rows, long? collectionId = null)
    {
        if (rows.Count == 0 && collectionId is null) return;
        lock (gate)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            if (collectionId is long destination) RequireCollection(c, tx, destination);
            if (rows.Count == 0) return;
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"INSERT INTO downloads ({Columns}, duplicate_key) VALUES ({Params}, $duplicate_key); SELECT last_insert_rowid();";
            foreach (var (d, duplicateKey) in rows)
            {
                cmd.Parameters.Clear();
                Bind(cmd, d);
                cmd.Parameters.AddWithValue("$duplicate_key", (object?)duplicateKey ?? DBNull.Value);
                d.Id = (long)cmd.ExecuteScalar()!;
            }
            if (collectionId is long id)
            {
                cmd.Parameters.Clear();
                cmd.CommandText = "INSERT INTO memberships (collection_id, download_id) SELECT $id, value FROM json_each($ids)";
                cmd.Parameters.AddWithValue("$id", id);
                cmd.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(rows.Select(row => row.Row.Id)));
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            Interlocked.Increment(ref version);
        }
    }

    public void Update(Download d)
    {
        lock (gate)
        {
            using var c = Open();
            if (ShownChanged(c, d)) Interlocked.Increment(ref version);
            using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE downloads SET " +
                string.Join(", ", Columns.Split(", ").Select(col => $"{col} = ${col}")) + ", file_reassigned = $file_reassigned WHERE id = $id";
            Bind(cmd, d);
            cmd.Parameters.AddWithValue("$file_reassigned", d.FileReassigned);
            cmd.Parameters.AddWithValue("$id", d.Id);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Removes the Download from the list (its files are not touched). The "already downloaded" check forgets it with
    /// its row.
    /// </summary>
    public void Delete(long id)
    {
        lock (gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DELETE FROM downloads WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
            Interlocked.Increment(ref version);
        }
    }

    /// <summary>The whole Download List, newest first.</summary>
    public IReadOnlyList<Download> All() => Query("ORDER BY created_at DESC, id DESC");

    // ---- Download List views: Search, quick filters, Running block, keyset pages (download-list-search) ----

    // Starts at a random value: an open page that saw an earlier run's number never mistakes this run's for it.
    long version = Random.Shared.NextInt64(1, 1L << 48);

    /// <summary>
    /// List Version: raised on Collection and membership changes, row additions and deletions,
    /// or changes to state, title, file or Connections. Progress saves don't raise it. Memory only.
    /// </summary>
    public long Version => Interlocked.Read(ref version);

    long countsVersion;
    readonly Dictionary<ListFilter, IReadOnlyDictionary<DownloadState, long>> counts = [];

    // Keep a bounded set of scopes for open tabs. Progress updates don't change the List Version.
    internal IReadOnlyDictionary<DownloadState, long> StateCounts(ListFilter filter)
    {
        var scope = filter with { States = null, ByName = false };
        lock (gate)
        {
            if (countsVersion != Version)
            {
                counts.Clear();
                countsVersion = Version;
            }
            if (counts.TryGetValue(scope, out var cached)) return cached;
            var states = Enum.GetValues<DownloadState>();
            var (where, args) = Where(scope, states);
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT state, COUNT(*) FROM downloads WHERE {where} GROUP BY state";
            foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
            using var r = cmd.ExecuteReader();
            var result = states.ToDictionary(state => state, _ => 0L);
            while (r.Read()) result[Enum.Parse<DownloadState>(r.GetString(0))] = r.GetInt64(1);
            if (counts.Count >= 32) counts.Clear();
            return counts[scope] = result;
        }
    }

    /// <summary>The Running block matching <paramref name="filter"/>: Downloading, then Waiting in Waiting order.</summary>
    public IReadOnlyList<Download> Running(ListFilter filter)
    {
        var states = filter.StatesAmong(ListFilter.RunningStates);
        if (states.Count == 0) return [];
        var (where, args) = Where(filter, states, runningOnly: true);
        return Query($"WHERE {where} ORDER BY CASE state WHEN 'Downloading' THEN 0 ELSE 1 END, waiting_order, id", [.. args]);
    }

    /// <summary>
    /// One page of the rest (Paused, Done, Failed) matching <paramref name="filter"/> in its order (newest first, or by
    /// name), after <paramref name="after"/> (keyset: as fast at the end as at the start, and stable when rows are added).
    /// </summary>
    public ListPage Page(ListFilter filter, ListCursor? after, int limit)
    {
        var states = filter.StatesAmong(ListFilter.ListedStates);
        if (states.Count == 0) return new ListPage([], null);
        var (where, args) = Where(filter, states, inListOrder: true);
        var order = Order.Of(filter);
        if (after is not null) where += " AND " + order.After(after, args);
        args.Add(("$limit", limit + 1));
        var rows = Query($"WHERE {where} ORDER BY {order.By} LIMIT $limit", [.. args]);
        if (rows.Count <= limit) return new ListPage(rows, null, rows.Count > 0 ? CursorOf(rows[^1], filter) : null);
        rows.RemoveAt(limit);
        var last = CursorOf(rows[^1], filter);
        return new ListPage(rows, last, last);
    }

    /// <summary>
    /// The rows a page already shows: the same order as <see cref="Page"/>, from the top (or after <paramref name="after"/>,
    /// for the next part of a long refresh) through <paramref name="through"/>, at most <paramref name="max"/>; Next is set
    /// when more follow.
    /// </summary>
    public ListPage Through(ListFilter filter, ListCursor through, int max, ListCursor? after = null)
    {
        var states = filter.StatesAmong(ListFilter.ListedStates);
        if (states.Count == 0) return new ListPage([], null);
        var (where, args) = Where(filter, states, inListOrder: true);
        var order = Order.Of(filter);
        if (after is not null) where += " AND " + order.After(after, args);
        where += " AND " + order.UpTo(through, args);
        args.Add(("$limit", max));
        var rows = Query($"WHERE {where} ORDER BY {order.By} LIMIT $limit", [.. args]);
        var last = rows.Count > 0 ? CursorOf(rows[^1], filter) : after ?? through;
        var more = Page(filter, last, 1).Items.Count > 0;
        return new ListPage(rows, more ? last : null, rows.Count > 0 ? last : null);
    }

    /// <summary>The list order (newest first, or by name: the search text starts with the title) as SQL.</summary>
    sealed record Order(string Key, string By, string Before, string AfterOp)
    {
        static readonly Order Newest = new("created_at", "created_at DESC, id DESC", ">", "<");
        static readonly Order Name = new(NameKeySql, NameKeySql + ", id", "<", ">");

        public static Order Of(ListFilter filter) => filter.ByName ? Name : Newest;

        /// <summary>Rows after the cursor's row.</summary>
        public string After(ListCursor c, List<(string, object)> args)
        {
            args.Add(("$afterKey", c.Key));
            args.Add(("$afterId", c.Id));
            return $"({Key} {AfterOp} $afterKey OR ({Key} = $afterKey AND id {AfterOp} $afterId))";
        }

        /// <summary>Rows from the top through the cursor's row.</summary>
        public string UpTo(ListCursor c, List<(string, object)> args)
        {
            args.Add(("$throughKey", c.Key));
            args.Add(("$throughId", c.Id));
            return $"({Key} {Before} $throughKey OR ({Key} = $throughKey AND id {(Before == ">" ? ">=" : "<=")} $throughId))";
        }
    }

    /// <summary>How many Downloads match <paramref name="filter"/> (all states it allows, Running ones included).</summary>
    public long Count(ListFilter filter)
    {
        var (where, args) = Where(filter, filter.StatesAmong(Enum.GetValues<DownloadState>()));
        return Scalar<long>($"SELECT COUNT(*) FROM downloads WHERE {where}", args);
    }

    /// <summary>Ids of every Download matching <paramref name="filter"/>, in list order (a Selection of "all results").</summary>
    public IReadOnlyList<long> Ids(ListFilter filter, long[]? restrictTo = null)
    {
        var (where, args) = Where(filter, filter.StatesAmong(Enum.GetValues<DownloadState>()));
        if (restrictTo is not null)
        {
            where += " AND id IN (SELECT value FROM json_each($ids))";
            args.Add(("$ids", JsonSerializer.Serialize(restrictTo)));
        }
        lock (gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT id FROM downloads WHERE {where} ORDER BY created_at DESC, id DESC";
            foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
            using var r = cmd.ExecuteReader();
            var ids = new List<long>();
            while (r.Read()) ids.Add(r.GetInt64(0));
            return ids;
        }
    }

    /// <summary>Every site in the Download List with its number of Downloads, most first.</summary>
    public IReadOnlyList<(string Site, long Count)> Sites()
    {
        lock (gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT site, COUNT(*) FROM downloads WHERE site IS NOT NULL GROUP BY site ORDER BY COUNT(*) DESC, site";
            using var r = cmd.ExecuteReader();
            var list = new List<(string, long)>();
            while (r.Read()) list.Add((r.GetString(0), r.GetInt64(1)));
            return list;
        }
    }

    /// <summary>Downloading and Waiting counts (Tray tooltip).</summary>
    public (int Downloading, int Waiting) CountRunning()
    {
        lock (gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT state, COUNT(*) FROM downloads WHERE state IN ($d, $w) GROUP BY state";
            cmd.Parameters.AddWithValue("$d", nameof(DownloadState.Downloading));
            cmd.Parameters.AddWithValue("$w", nameof(DownloadState.Waiting));
            using var r = cmd.ExecuteReader();
            int downloading = 0, waiting = 0;
            while (r.Read())
                if (r.GetString(0) == nameof(DownloadState.Downloading)) downloading = (int)r.GetInt64(1);
                else waiting = (int)r.GetInt64(1);
            return (downloading, waiting);
        }
    }

    /// <summary>Kind, output stem and file of every Download (file name checks), without reading whole rows.</summary>
    public IReadOnlyList<(long Id, DownloadKind Kind, string OutputStem, string? FilePath, bool Done)> Stems()
    {
        lock (gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT id, kind, output_stem, file_path, state = 'Done' FROM downloads WHERE output_stem <> '' OR file_path IS NOT NULL";
            using var r = cmd.ExecuteReader();
            var list = new List<(long, DownloadKind, string, string?, bool)>();
            while (r.Read())
                list.Add((r.GetInt64(0), Enum.Parse<DownloadKind>(r.GetString(1)), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3),
                    r.GetBoolean(4)));
            return list;
        }
    }

    /// <summary>The paging position of a row (its place in the list order: newest first, or by name).</summary>
    public static ListCursor CursorOf(Download d, ListFilter? filter = null) =>
        filter?.ByName == true ? ListCursor.ForName(SearchText.NameKey(SearchText.Of(d)), d.Id) : new(Stamp(d.CreatedAt), d.Id);

    /// <summary>The by-name sort key in SQL (indexed): see <see cref="SearchText.NameKey"/>.</summary>
    const string NameKeySql = "substr(search_text, 1, 200)";

    /// <summary>SQL condition and parameters for a filter, limited to <paramref name="states"/> (never empty).</summary>
    /// <param name="inListOrder">
    /// Read the rows in list order (index on created_at) and filter as they come, instead of through the state index
    /// and a sort of every match: what keeps a page fast with thousands of Done rows.
    /// </param>
    static (string Where, List<(string Name, object Value)> Args) Where(ListFilter filter, IReadOnlyList<DownloadState> states,
        bool inListOrder = false, bool runningOnly = false)
    {
        var parts = new List<string>();
        var args = new List<(string, object)>();
        if (filter.InProgress) parts.Add("resume_seconds > 0");
        else if (filter.Watched is bool watched)
            parts.Add(watched ? "watched_at IS NOT NULL" : Unwatched);
        if (filter.Location == ListFilter.Uncategorized)
            parts.Add("NOT EXISTS (SELECT 1 FROM memberships WHERE download_id = downloads.id)");
        else if (filter.Location is long collectionId)
        {
            // Polls probe membership for active rows only. Pages and counts can start from the collection.
            const string member = "collection_id = $collection OR collection_id IN (SELECT id FROM collections WHERE parent_id = $collection)";
            parts.Add(runningOnly
                ? $"EXISTS (SELECT 1 FROM memberships WHERE download_id = downloads.id AND ({member}))"
                : $"id IN (SELECT download_id FROM memberships WHERE {member})");
            args.Add(("$collection", collectionId));
        }
        parts.Add((inListOrder ? "+state" : "state") + " IN (" + string.Join(", ", states.Select((s, i) => "$state" + i)) + ")");
        args.AddRange(states.Select((s, i) => ("$state" + i, (object)s.ToString())));
        var words = SearchText.Words(filter.Query);
        for (var i = 0; i < words.Count; i++)
        {
            // Normalised words hold only letters, digits: nothing for LIKE to read as a wildcard.
            parts.Add($"search_text LIKE $word{i}");
            args.Add(("$word" + i, "%" + words[i] + "%"));
        }
        if (!string.IsNullOrWhiteSpace(filter.Site))
        {
            parts.Add("site = $site");
            args.Add(("$site", SearchText.Host(filter.Site)));
        }
        if (filter.Since is { } since)
        {
            parts.Add("created_at >= $since");
            args.Add(("$since", Stamp(since)));
        }
        return (string.Join(" AND ", parts), args);
    }

    /// <summary>True when the stored row differs from <paramref name="d"/> in what the list shows apart from progress.</summary>
    static bool ShownChanged(SqliteConnection c, Download d)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT state, title, file_path, connections FROM downloads WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", d.Id);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return false;
        return r.GetString(0) != d.State.ToString() || r.GetString(1) != d.Title
            || (r.IsDBNull(2) ? null : r.GetString(2)) != d.FilePath
            || (r.IsDBNull(3) ? null : (int?)r.GetInt32(3)) != d.ConnectionsOverride;
    }

    /// <summary>Fills site and search_text for rows from before the Search (one transaction; finishes next start if cut short).</summary>
    void FillSearchText()
    {
        var rows = Query("WHERE search_text IS NULL");
        if (rows.Count == 0) return;
        lock (gate)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE downloads SET site = $site, search_text = $text WHERE id = $id";
            var site = cmd.Parameters.Add("$site", SqliteType.Text);
            var text = cmd.Parameters.Add("$text", SqliteType.Text);
            var id = cmd.Parameters.Add("$id", SqliteType.Integer);
            foreach (var d in rows)
            {
                site.Value = (object?)SearchText.SiteOf(d) ?? DBNull.Value;
                text.Value = SearchText.Of(d);
                id.Value = d.Id;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    /// <summary>Fills duplicate_key for rows that have none (from before the check; finishes next start if cut short).</summary>
    void FillDuplicateKeys()
    {
        var rows = Query("WHERE duplicate_key IS NULL");
        if (rows.Count == 0) return;
        lock (gate)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE downloads SET duplicate_key = $key WHERE id = $id";
            var key = cmd.Parameters.Add("$key", SqliteType.Text);
            var id = cmd.Parameters.Add("$id", SqliteType.Integer);
            foreach (var d in rows)
            {
                if (DuplicateKey.Of(d) is not { } k) continue;
                key.Value = k;
                id.Value = d.Id;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public Download? Get(long id) => Query("WHERE id = $id", ("$id", id)).SingleOrDefault();

    internal List<Download> Waiting() =>
        Query("WHERE state = 'Waiting' ORDER BY waiting_order, id");

    /// <summary>True when a Download already reserved this output stem (case-insensitive).</summary>
    public bool IsStemTaken(string outputStem) =>
        Query("WHERE output_stem = $stem COLLATE NOCASE", ("$stem", outputStem)).Count > 0;

    static string Stamp(DateTimeOffset at) =>
        at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture);

    // Playback data is independent of transfer snapshots. Paused samples do not invalidate the list.
    internal bool SavePosition(long id, int seconds, int length)
    {
        lock (gate)
        {
            using var c = Open();
            using var cmd = Command(c, null, """
                UPDATE downloads SET resume_seconds = $seconds, playback_length = $length
                WHERE id = $id AND watched_at IS NULL
                    AND (resume_seconds <> $seconds OR playback_length <> $length)
                """, ("$seconds", seconds), ("$length", length), ("$id", id));
            if (cmd.ExecuteNonQuery() == 0) return false;
            Interlocked.Increment(ref version);
            return true;
        }
    }

    // Keep watched_at outside Columns so a transfer saving an older snapshot cannot overwrite it.
    internal bool SetWatched(long id, DateTimeOffset? watchedAt, DateTimeOffset? expected = null)
    {
        lock (gate)
        {
            using var c = Open();
            using var cmd = Command(c, null, """
                UPDATE downloads SET watched_at = $at, resume_seconds = 0, playback_length = 0
                WHERE id = $id AND ((watched_at IS NULL) = $watched OR resume_seconds > 0)
                  AND ($expected IS NULL OR watched_at = $expected)
                """, ("$id", id), ("$watched", watchedAt.HasValue),
                ("$at", watchedAt is { } at ? Stamp(at) : null),
                ("$expected", expected is { } previous ? Stamp(previous) : null));
            if (cmd.ExecuteNonQuery() == 0) return false;
            Interlocked.Increment(ref version);
            return true;
        }
    }

    static readonly string Params = string.Join(", ", Columns.Split(", ").Select(col => "$" + col));

    static void Bind(SqliteCommand cmd, Download d)
    {
        void P(string name, object? value) => cmd.Parameters.AddWithValue("$" + name, value ?? DBNull.Value);
        P("page_url", d.PageUrl);
        P("watch_page_url", d.WatchPageUrl);
        P("source_bytes", d.SourceSizeBytes);
        P("size_exact", d.SizeIsExact);
        P("duration_seconds", d.DurationSeconds);
        P("batch_mode", d.BatchMode);
        P("force_duplicate", d.ForceDuplicate);
        P("duplicate_warning", d.DuplicateWarning);
        P("media_url", d.MediaUrl);
        P("title", d.Title);
        P("format_id", d.FormatId);
        P("format_label", d.FormatLabel);
        P("state", d.State.ToString());
        P("progress_percent", d.ProgressPercent);
        P("downloaded_bytes", d.DownloadedBytes);
        P("total_bytes", d.TotalBytes);
        P("speed", d.SpeedBytesPerSecond);
        P("file_path", d.FilePath);
        P("error_message", d.ErrorMessage);
        P("created_at", Stamp(d.CreatedAt));
        P("output_stem", d.OutputStem);
        P("waiting_order", d.WaitingOrder);
        P("kind", d.Kind.ToString());
        P("referrer", d.Referrer);
        P("cookies", d.Cookies);
        P("user_agent", d.UserAgent);
        P("origin", d.Origin);
        P("connections", d.ConnectionsOverride);
        P("site", SearchText.SiteOf(d));
        P("search_text", SearchText.Of(d));
    }

    List<Download> Query(string tail, params (string Name, object Value)[] args)
    {
        lock (gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"""
                SELECT id, {Columns}, duplicate_key,
                       (SELECT json_group_array(collection_id) FROM memberships WHERE download_id = downloads.id), watched_at, resume_seconds, playback_length, file_reassigned
                FROM downloads {tail}
                """;
            foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
            using var r = cmd.ExecuteReader();
            var list = new List<Download>();
            while (r.Read())
            {
                var memberships = r.GetString(32);
                list.Add(new Download
                {
                    Id = r.GetInt64(0),
                    PageUrl = r.IsDBNull(1) ? null : r.GetString(1),
                    MediaUrl = r.IsDBNull(2) ? null : r.GetString(2),
                    Title = r.GetString(3),
                    FormatId = r.GetString(4),
                    FormatLabel = r.GetString(5),
                    State = Enum.Parse<DownloadState>(r.GetString(6)),
                    ProgressPercent = r.IsDBNull(7) ? null : r.GetDouble(7),
                    DownloadedBytes = r.GetInt64(8),
                    TotalBytes = r.IsDBNull(9) ? null : r.GetInt64(9),
                    SpeedBytesPerSecond = r.IsDBNull(10) ? null : r.GetDouble(10),
                    FilePath = r.IsDBNull(11) ? null : r.GetString(11),
                    ErrorMessage = r.IsDBNull(12) ? null : r.GetString(12),
                    CreatedAt = DateTimeOffset.Parse(r.GetString(13), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal),
                    OutputStem = r.GetString(14),
                    WaitingOrder = r.GetInt64(15),
                    Kind = Enum.Parse<DownloadKind>(r.GetString(16)),
                    Referrer = r.IsDBNull(17) ? null : r.GetString(17),
                    Cookies = r.IsDBNull(18) ? null : r.GetString(18),
                    UserAgent = r.IsDBNull(19) ? null : r.GetString(19),
                    Origin = r.IsDBNull(20) ? null : r.GetString(20),
                    ConnectionsOverride = r.IsDBNull(21) ? null : r.GetInt32(21),
                    WatchPageUrl = r.IsDBNull(24) ? null : r.GetString(24),
                    SourceSizeBytes = r.IsDBNull(25) ? null : r.GetInt64(25),
                    SizeIsExact = r.GetBoolean(26),
                    DurationSeconds = r.IsDBNull(27) ? null : r.GetDouble(27),
                    BatchMode = r.IsDBNull(28) ? null : r.GetString(28),
                    ForceDuplicate = r.GetBoolean(29),
                    DuplicateWarning = r.GetBoolean(30),
                    LinkUrl = r.GetString(16) == "File" && !r.IsDBNull(31) ? r.GetString(31) : null,
                    WatchedAt = r.IsDBNull(33) ? null : DateTimeOffset.Parse(r.GetString(33), CultureInfo.InvariantCulture),
                    ResumeSeconds = r.GetInt32(34),
                    PlaybackLength = r.GetInt32(35),
                    FileReassigned = r.GetBoolean(36),
                    CollectionIds = memberships == "[]" ? [] : JsonSerializer.Deserialize<long[]>(memberships)!,
                });
            }
            return list;
        }
    }

    T Scalar<T>(string sql, List<(string Name, object Value)> args)
    {
        lock (gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
            return (T)cmd.ExecuteScalar()!;
        }
    }

    T Query<T>(string sql)
    {
        lock (gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            return (T)cmd.ExecuteScalar()!;
        }
    }

    void Execute(string sql)
    {
        lock (gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
    }

    SqliteConnection Open()
    {
        var c = new SqliteConnection(connectionString);
        c.Open();
        c.CreateFunction<string?, bool>("is_media", Playback.PlaybackLinks.IsMediaFile, isDeterministic: true);
        // Cleared or deleted values (cookies) are overwritten on disk, not left in free pages.
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "PRAGMA secure_delete = ON";
            cmd.ExecuteNonQuery();
        }
        return c;
    }
}
