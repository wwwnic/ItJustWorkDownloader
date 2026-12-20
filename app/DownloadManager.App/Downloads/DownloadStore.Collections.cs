using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DownloadManager.App.Downloads;

internal sealed record Collection(long Id, string Name, bool Pinned, long Count, bool IsFolder = false, long? ParentId = null, long UnwatchedCount = 0);
internal sealed record CollectionList(long Version, long Total, long Uncategorized, List<Collection> Collections, long UnwatchedCount = 0, long InProgressCount = 0);
internal sealed record MembershipChange(int Done, int AlreadyPresent, long? DestinationId);
internal sealed record Selection(ListFilter Filter, long[]? Ids, long[]? Except, long? Expect, long? ExpectVersion)
{
    public void Check(long count, long version)
    {
        if (Expect is long expected && count != expected) throw new SelectionChanged(count, expected);
        // An equal number of matches can still describe different Downloads.
        if (Ids is null && ExpectVersion is long seen && seen != version) throw new SelectionChanged(count);
    }
}

internal sealed class InvalidPlacement(string message) : Exception(message);

internal sealed class MissingCollection(long id) : Exception("This collection no longer exists.")
{
    public long Id => id;
}

internal sealed class CollectionNameTaken(long? id) : Exception(id is null
    ? "This name is reserved for a permanent view." : "A collection or folder with this name already exists.")
{
    public long? Id => id;
}

internal sealed class SelectionChanged(long count, long? expected = null)
    : Exception(expected is null ? "The list changed. Review the selection and try again."
        : $"The list changed: {count} now match, not {expected}. Check the selection and try again.")
{
    public long Count => count;
}

public sealed partial class DownloadStore
{
    const string CollectionSchema = """
        CREATE TABLE IF NOT EXISTS collections (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            name TEXT NOT NULL,
            normalized_name TEXT NOT NULL UNIQUE,
            pinned INTEGER NOT NULL DEFAULT 0
        );
        CREATE TABLE IF NOT EXISTS memberships (
            collection_id INTEGER NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
            download_id INTEGER NOT NULL REFERENCES downloads(id) ON DELETE CASCADE,
            PRIMARY KEY (collection_id, download_id)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS memberships_download ON memberships (download_id, collection_id);
        """;

    static SqliteCommand Command(SqliteConnection c, SqliteTransaction? tx, string sql,
        params (string Key, object? Value)[] args)
    {
        var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (key, value) in args) cmd.Parameters.AddWithValue(key, value ?? DBNull.Value);
        return cmd;
    }

    static Collection ReadCollection(SqliteDataReader reader) =>
        new(reader.GetInt64(0), reader.GetString(1), reader.GetBoolean(2), reader.GetInt64(3),
            reader.GetBoolean(4), reader.IsDBNull(5) ? null : reader.GetInt64(5), reader.GetInt64(6));

    internal CollectionList Collections()
    {
        lock (gate)
        {
            using var c = Open();
            using var cmd = Command(c, null, $"""
                SELECT COUNT(*), COUNT(*) FILTER (WHERE NOT EXISTS
                    (SELECT 1 FROM memberships WHERE download_id = downloads.id)), COUNT(*) FILTER (WHERE {Unwatched}), COUNT(*) FILTER (WHERE resume_seconds > 0)
                FROM downloads;
                SELECT c.id, c.name, c.pinned,
                    COUNT(DISTINCT m.download_id), c.is_folder, c.parent_id,
                    COUNT(DISTINCT m.download_id) FILTER (WHERE {Unwatched})
                FROM collections c
                LEFT JOIN collections child ON child.parent_id = c.id
                LEFT JOIN memberships m ON m.collection_id = COALESCE(child.id, c.id)
                LEFT JOIN downloads d ON d.id = m.download_id
                GROUP BY c.id ORDER BY c.pinned DESC, c.sort_order NULLS LAST, c.normalized_name
                """);
            using var r = cmd.ExecuteReader();
            r.Read();
            var result = new CollectionList(Version, r.GetInt64(0), r.GetInt64(1), [], r.GetInt64(2), r.GetInt64(3));
            r.NextResult();
            while (r.Read()) result.Collections.Add(ReadCollection(r));
            return result;
        }
    }

    static bool IsFolderOrThrow(SqliteConnection c, SqliteTransaction? tx, long id)
    {
        using var cmd = Command(c, tx, "SELECT is_folder FROM collections WHERE id = $id", ("$id", id));
        if (cmd.ExecuteScalar() is not long folder) throw new MissingCollection(id);
        return folder != 0;
    }

    static void ValidatePlacement(SqliteConnection c, SqliteTransaction tx, bool folder, long? parentId)
    {
        if (parentId is long parent && (folder || !IsFolderOrThrow(c, tx, parent)))
            throw new InvalidPlacement("Only collections can go inside a folder.");
    }

    static void RequireCollection(SqliteConnection c, SqliteTransaction? tx, long id)
    {
        if (IsFolderOrThrow(c, tx, id)) throw new InvalidPlacement("Choose a collection inside the folder.");
    }

    internal void RequireLocation(ListFilter filter)
    {
        if (filter.Location is not long id || id == ListFilter.Uncategorized) return;
        lock (gate)
        {
            using var c = Open();
            IsFolderOrThrow(c, null, id);
        }
    }

    internal Collection SaveCollection(long? id, string? name, bool? pinned, bool folder = false, long? parentId = null)
    {
        lock (gate)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            var result = SaveCollection(c, tx, id, name, pinned, folder, parentId);
            tx.Commit();
            Interlocked.Increment(ref version);
            return result;
        }
    }

    static Collection SaveCollection(SqliteConnection c, SqliteTransaction tx, long? id, string? name, bool? pinned, bool folder = false, long? parentId = null)
    {
        if (id is long existing) IsFolderOrThrow(c, tx, existing);
        ValidatePlacement(c, tx, folder, parentId);
        var normalized = name?.Normalize().ToUpperInvariant();
        if (normalized is not null)
        {
            if (normalized is "ALL DOWNLOADS" or "UNCATEGORIZED") throw new CollectionNameTaken(null);
            using var check = Command(c, tx, "SELECT id FROM collections WHERE normalized_name = $key", ("$key", normalized));
            if (check.ExecuteScalar() is long other && other != id) throw new CollectionNameTaken(other);
        }
        using var save = Command(c, tx, id is null
            ? """
              INSERT INTO collections (name, normalized_name, pinned, is_folder, parent_id)
              VALUES ($name, $key, COALESCE($pin, 0), $folder, $parent)
              RETURNING id, name, pinned, 0, is_folder, parent_id, 0
              """
            : $"""
              UPDATE collections SET name = COALESCE($name, name), normalized_name = COALESCE($key, normalized_name),
                  pinned = COALESCE($pin, pinned) WHERE id = $id
              RETURNING id, name, pinned,
                  (SELECT COUNT(DISTINCT download_id) FROM memberships WHERE collection_id = $id
                      OR collection_id IN (SELECT id FROM collections WHERE parent_id = $id)),
                  is_folder, parent_id,
                  (SELECT COUNT(DISTINCT download_id) FROM memberships JOIN downloads ON downloads.id = download_id
                   WHERE (collection_id = $id OR collection_id IN (SELECT id FROM collections WHERE parent_id = $id))
                     AND {Unwatched})
              """, ("$name", name), ("$key", normalized), ("$pin", pinned), ("$id", id), ("$folder", folder), ("$parent", parentId));
        using var reader = save.ExecuteReader();
        reader.Read();
        return ReadCollection(reader);
    }

    // Only rewrite the destination siblings. A missing anchor means another client
    // moved it since the drag started, so don't silently insert somewhere else.
    internal void MoveEntry(long id, long? parentId, bool pinned, long? beforeId)
    {
        lock (gate)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            var folder = IsFolderOrThrow(c, tx, id);
            ValidatePlacement(c, tx, folder, parentId);

            using var siblings = Command(c, tx, """
                SELECT id FROM collections WHERE parent_id IS $parent AND pinned = $pin AND id <> $id
                ORDER BY sort_order NULLS LAST, normalized_name
                """, ("$parent", parentId), ("$pin", pinned), ("$id", id));
            var order = new List<long>();
            using (var reader = siblings.ExecuteReader())
                while (reader.Read()) order.Add(reader.GetInt64(0));
            var index = beforeId is long before ? order.IndexOf(before) : order.Count;
            if (index < 0) throw new InvalidPlacement("The list changed. Try moving the item again.");
            order.Insert(index, id);
            using var move = Command(c, tx, """
                UPDATE collections SET parent_id = $parent, pinned = $pin, sort_order = item.key
                FROM json_each($order) AS item WHERE collections.id = item.value
                """, ("$parent", parentId), ("$pin", pinned), ("$order", JsonSerializer.Serialize(order)));
            move.ExecuteNonQuery();
            tx.Commit();
            Interlocked.Increment(ref version);
        }
    }

    internal void DeleteCollection(long id)
    {
        lock (gate)
        {
            using var c = Open();
            using var cmd = Command(c, null, "DELETE FROM collections WHERE id = $id", ("$id", id));
            if (cmd.ExecuteNonQuery() == 0) throw new MissingCollection(id);
            Interlocked.Increment(ref version);
        }
    }

    internal string PreviewFiling(Selection selection)
    {
        lock (gate)
        {
            using var c = Open();
            using var tx = c.BeginTransaction(deferred: true);
            var matched = SnapshotSelection(c, tx, selection, null);
            selection.Check(matched, Version);
            return SelectionHash(c, tx);
        }
    }

    static string SelectionHash(SqliteConnection c, SqliteTransaction tx)
    {
        using var cmd = Command(c, tx, "SELECT id FROM selection ORDER BY id");
        using var rows = cmd.ExecuteReader();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> id = stackalloc byte[sizeof(long)];
        while (rows.Read())
        {
            BinaryPrimitives.WriteInt64LittleEndian(id, rows.GetInt64(0));
            hash.AppendData(id);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    static int SnapshotSelection(SqliteConnection c, SqliteTransaction tx, Selection selection, long? sourceId)
    {
        var (filter, ids, except, _, _) = selection;
        if (sourceId is long source)
            filter = filter with { Location = source };
        if (filter.Location is long location && location != ListFilter.Uncategorized)
            IsFolderOrThrow(c, tx, location);
        if (sourceId is long from) RequireCollection(c, tx, from);

        var (where, args) = Where(filter, filter.StatesAmong(Enum.GetValues<DownloadState>()));
        if (ids is not null || except is { Length: > 0 })
        {
            where += ids is not null ? " AND id IN (SELECT value FROM json_each($ids))"
                                     : " AND id NOT IN (SELECT value FROM json_each($ids))";
            args.Add(("$ids", JsonSerializer.Serialize(ids ?? except)));
        }
        using var select = Command(c, tx, $"""
            CREATE TEMP TABLE selection (id INTEGER PRIMARY KEY);
            INSERT INTO selection SELECT id FROM downloads WHERE {where}
            """, [.. args]);
        return select.ExecuteNonQuery();
    }

    // Snapshot the Selection before any write. Adding even one membership can change the
    // Uncategorized filter, and removing a source membership changes the open Collection.
    internal MembershipChange ChangeMembership(Selection selection, long? sourceId, long? destinationId,
        string? destinationName, string? expectHash = null)
    {
        lock (gate)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            if (destinationId is long destination) RequireCollection(c, tx, destination);
            var matched = SnapshotSelection(c, tx, selection, sourceId);
            // A preview binds filing to the exact IDs even if unrelated writes changed the list version.
            if (expectHash is not null)
            {
                if (expectHash != SelectionHash(c, tx)) throw new SelectionChanged(matched);
                selection = selection with { ExpectVersion = null };
            }
            selection.Check(matched, Version);
            if (destinationName is not null)
            {
                if (matched == 0) throw new SelectionChanged(0);
                destinationId = SaveCollection(c, tx, null, destinationName, null).Id;
            }

            var added = 0;
            if (destinationId.HasValue)
            {
                using var add = Command(c, tx, """
                    INSERT OR IGNORE INTO memberships (collection_id, download_id) SELECT $dest, id FROM selection
                    """, ("$dest", destinationId));
                added = add.ExecuteNonQuery();
            }
            if (sourceId.HasValue)
            {
                using var remove = Command(c, tx, """
                    DELETE FROM memberships WHERE collection_id = $source AND download_id IN (SELECT id FROM selection)
                    """, ("$source", sourceId));
                remove.ExecuteNonQuery();
            }
            tx.Commit();
            var done = sourceId.HasValue ? matched : added;
            if (done > 0) Interlocked.Increment(ref version);
            return new(done, destinationId.HasValue ? matched - added : 0, destinationId);
        }
    }
}
