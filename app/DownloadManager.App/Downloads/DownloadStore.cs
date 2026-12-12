using System.Globalization;
using DownloadManager.App.Settings;
using Microsoft.Data.Sqlite;

namespace DownloadManager.App.Downloads;

/// <summary>One Download History entry. DownloadId: its row, while still in the list. FilePath: copied when the row is deleted.</summary>
public sealed record HistoryEntry(long? DownloadId, string Title, string? FilePath, DateTimeOffset CreatedAt);

/// <summary>
/// Persists the Download List in SQLite (table downloads) and the Download History (table history: what was
/// downloaded, kept after its row is deleted). The database file sits next to the settings file.
/// Thread-safe; every call opens its own short-lived connection (no pooling, so the file is released).
/// </summary>
public sealed class DownloadStore
{
    public const string FileName = "downloads.db";

    readonly string connectionString;
    readonly Lock gate = new();

    public DownloadStore(SettingsStore settings)
    {
        var path = Path.Combine(Path.GetDirectoryName(settings.FilePath)!, FileName);
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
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
                 })
            if (!HasColumn(column)) Execute($"ALTER TABLE downloads ADD COLUMN {column} {type}");
        // Download History: one entry per Download ever created, kept when the row is deleted.
        Execute("""
            CREATE TABLE IF NOT EXISTS history (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                download_id INTEGER NULL,
                key TEXT NOT NULL,
                title TEXT NOT NULL,
                file_path TEXT NULL,
                created_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS history_key ON history (key);
            """);
        // Rows without an entry (the list from before the upgrade, or a first start cut short): remember them now.
        foreach (var d in Query("WHERE id NOT IN (SELECT download_id FROM history WHERE download_id IS NOT NULL) ORDER BY id"))
            if (HistoryKey.Of(d) is { } key) Remember(d, key);
    }

    /// <summary>Adds the Download History entry of a new Download.</summary>
    public void Remember(Download d, string key)
    {
        lock (gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO history (download_id, key, title, file_path, created_at) VALUES ($id, $key, $title, $file, $at)";
            cmd.Parameters.AddWithValue("$id", d.Id);
            cmd.Parameters.AddWithValue("$key", key);
            cmd.Parameters.AddWithValue("$title", d.Title);
            cmd.Parameters.AddWithValue("$file", (object?)d.FilePath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$at", Stamp(d.CreatedAt));
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>History entries for <paramref name="key"/>, newest first.</summary>
    public IReadOnlyList<HistoryEntry> History(string key)
    {
        lock (gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT download_id, title, file_path, created_at FROM history WHERE key = $key ORDER BY created_at DESC, id DESC";
            cmd.Parameters.AddWithValue("$key", key);
            using var r = cmd.ExecuteReader();
            var list = new List<HistoryEntry>();
            while (r.Read())
                list.Add(new HistoryEntry(
                    r.IsDBNull(0) ? null : r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2),
                    DateTimeOffset.Parse(r.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal)));
            return list;
        }
    }

    bool HasColumn(string name) =>
        Query<long>($"SELECT COUNT(*) FROM pragma_table_info('downloads') WHERE name = '{name}'") > 0;

    const string Columns =
        "page_url, media_url, title, format_id, format_label, state, progress_percent, downloaded_bytes, " +
        "total_bytes, speed, file_path, error_message, created_at, output_stem, waiting_order, kind, referrer, cookies, user_agent, origin, connections";

    /// <summary>A Waiting order after every existing one (for a Download becoming Waiting).</summary>
    public long NextWaitingOrder() => Query<long>("SELECT COALESCE(MAX(waiting_order), 0) + 1 FROM downloads");

    /// <summary>Inserts <paramref name="d"/> and sets its Id.</summary>
    public void Insert(Download d)
    {
        lock (gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"INSERT INTO downloads ({Columns}) VALUES ({Params}); SELECT last_insert_rowid();";
            Bind(cmd, d);
            d.Id = (long)cmd.ExecuteScalar()!;
        }
    }

    public void Update(Download d)
    {
        lock (gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE downloads SET " +
                string.Join(", ", Columns.Split(", ").Select(col => $"{col} = ${col}")) + " WHERE id = $id";
            Bind(cmd, d);
            cmd.Parameters.AddWithValue("$id", d.Id);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Removes the Download from the list (its files are not touched), in one transaction with its Download
    /// History entry: a Done one stays, with the row's final file path; one that never finished goes too
    /// (it was never downloaded).
    /// </summary>
    public void Delete(long id)
    {
        lock (gate)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                DELETE FROM history WHERE download_id = $id
                    AND (SELECT state FROM downloads WHERE id = $id) IS NOT $done;
                UPDATE history SET file_path = (SELECT file_path FROM downloads WHERE id = $id), download_id = NULL
                    WHERE download_id = $id;
                DELETE FROM downloads WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$done", nameof(DownloadState.Done));
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
    }

    /// <summary>The whole Download List, newest first.</summary>
    public IReadOnlyList<Download> All() => Query("ORDER BY created_at DESC, id DESC");

    public Download? Get(long id) => Query("WHERE id = $id", ("$id", id)).SingleOrDefault();

    /// <summary>The Waiting Download first in Waiting order (added, resumed or retried first), if any.</summary>
    public Download? OldestWaiting() =>
        Query("WHERE state = $state ORDER BY waiting_order, id LIMIT 1", ("$state", nameof(DownloadState.Waiting))).SingleOrDefault();

    /// <summary>True when a Download already reserved this output stem (case-insensitive).</summary>
    public bool IsStemTaken(string outputStem) =>
        Query("WHERE output_stem = $stem COLLATE NOCASE", ("$stem", outputStem)).Count > 0;

    static string Stamp(DateTimeOffset at) =>
        at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture);

    static readonly string Params = string.Join(", ", Columns.Split(", ").Select(col => "$" + col));

    static void Bind(SqliteCommand cmd, Download d)
    {
        void P(string name, object? value) => cmd.Parameters.AddWithValue("$" + name, value ?? DBNull.Value);
        P("page_url", d.PageUrl);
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
    }

    List<Download> Query(string tail, params (string Name, object Value)[] args)
    {
        lock (gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT id, {Columns} FROM downloads {tail}";
            foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
            using var r = cmd.ExecuteReader();
            var list = new List<Download>();
            while (r.Read())
            {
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
                });
            }
            return list;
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
        // Cleared or deleted values (cookies) are overwritten on disk, not left in free pages.
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "PRAGMA secure_delete = ON";
            cmd.ExecuteNonQuery();
        }
        return c;
    }
}
