using Microsoft.Data.Sqlite;
using MyDitto.Core;

namespace MyDitto.Storage;

public sealed record ClipFormatData(string Format, byte[] Data);

public sealed record CleanupResult(int OrphanFiles, int BrokenRows, int TempFiles);

/// <summary>
/// Hybrid store (STO-1, §6.1): SQLite for the index, metadata, thumbnails and payloads up to
/// <see cref="InlineThreshold"/>; larger payloads go to <see cref="BlobStore"/>.
/// Not thread-safe: call it from one background thread (STO-6).
/// </summary>
public sealed class HistoryRepository : IDisposable
{
    public const int DefaultInlineThreshold = 64 * 1024;
    private const int SchemaVersion = 1;

    private readonly Action<string> _log;
    private SqliteConnection _db = null!;

    public HistoryRepository(string dataDirectory, Action<string>? log = null, int inlineThreshold = DefaultInlineThreshold)
    {
        DataDirectory = dataDirectory;
        Directory.CreateDirectory(dataDirectory);
        DbPath = Path.Combine(dataDirectory, "history.db");
        Blobs = new BlobStore(Path.Combine(dataDirectory, "blobs"));
        InlineThreshold = inlineThreshold;
        _log = log ?? (_ => { });
        Open();
    }

    public string DataDirectory { get; }
    public string DbPath { get; }
    public BlobStore Blobs { get; }
    public int InlineThreshold { get; }

    /// <summary>Set when a corrupted database was found at startup and moved aside (REL-2).</summary>
    public string? CorruptBackupPath { get; private set; }

    private void Open()
    {
        try
        {
            _db = Connect();
            using (var cmd = _db.CreateCommand())
            {
                cmd.CommandText = "PRAGMA quick_check;";
                var result = cmd.ExecuteScalar() as string;
                if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"quick_check: {result}");
            }
            EnsureSchema();
        }
        catch (Exception ex) when (ex is SqliteException or InvalidDataException)
        {
            _log($"Database is corrupt ({ex.Message}). Backing it up and starting a fresh one.");
            _db?.Dispose();
            BackupCorruptDatabase();
            _db = Connect();
            EnsureSchema();
        }
    }

    private SqliteConnection Connect()
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = DbPath, Pooling = false }.ToString();
        var db = new SqliteConnection(cs);
        db.Open();
        Exec(db, "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;");
        return db;
    }

    private void BackupCorruptDatabase()
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var backup = $"{DbPath}.corrupt-{stamp}";
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var src = DbPath + suffix;
            if (File.Exists(src))
                File.Move(src, backup + suffix, overwrite: true);
        }
        CorruptBackupPath = backup;
    }

    private void EnsureSchema()
    {
        Exec(_db, """
            CREATE TABLE IF NOT EXISTS ClipItem (
                Id          INTEGER PRIMARY KEY AUTOINCREMENT,
                CreatedUtc  INTEGER NOT NULL,
                LastUsedUtc INTEGER NOT NULL,
                Kind        TEXT    NOT NULL,
                Hash        BLOB    NOT NULL UNIQUE,
                PlainText   TEXT    NULL,
                SourceApp   TEXT    NULL,
                SourceTitle TEXT    NULL,
                SizeBytes   INTEGER NOT NULL,
                ImgWidth    INTEGER NULL,
                ImgHeight   INTEGER NULL,
                ImgFormat   TEXT    NULL,
                Thumbnail   BLOB    NULL
            );
            CREATE INDEX IF NOT EXISTS IX_ClipItem_LastUsed ON ClipItem(LastUsedUtc);
            CREATE TABLE IF NOT EXISTS ClipFormat (
                ItemId    INTEGER NOT NULL REFERENCES ClipItem(Id) ON DELETE CASCADE,
                Format    TEXT    NOT NULL,
                SizeBytes INTEGER NOT NULL,
                Data      BLOB    NULL,
                BlobHash  TEXT    NULL,
                CHECK ((Data IS NULL) <> (BlobHash IS NULL)),
                PRIMARY KEY (ItemId, Format)
            );
            CREATE INDEX IF NOT EXISTS IX_ClipFormat_Blob ON ClipFormat(BlobHash) WHERE BlobHash IS NOT NULL;
            """);
        Exec(_db, $"PRAGMA user_version={SchemaVersion};");
    }

    private static void Exec(SqliteConnection db, string sql, SqliteTransaction? tx = null)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private SqliteCommand Cmd(string sql, SqliteTransaction? tx = null)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        return cmd;
    }

    /// <summary>Loads metadata, search text and thumbnails of all items, newest first (STO-11).</summary>
    public List<ClipItem> LoadAll()
    {
        var list = new List<ClipItem>();
        using var cmd = Cmd("""
            SELECT Id, CreatedUtc, LastUsedUtc, Kind, Hash, PlainText, SourceApp, SourceTitle,
                   SizeBytes, ImgWidth, ImgHeight, ImgFormat, Thumbnail
            FROM ClipItem ORDER BY LastUsedUtc DESC, Id DESC
            """);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new ClipItem
            {
                Id = r.GetInt64(0),
                CreatedUtc = new DateTime(r.GetInt64(1), DateTimeKind.Utc),
                LastUsedUtc = new DateTime(r.GetInt64(2), DateTimeKind.Utc),
                Kind = Enum.TryParse<ClipKind>(r.GetString(3), out var k) ? k : ClipKind.Text,
                Hash = (byte[])r[4],
                PlainText = r.IsDBNull(5) ? null : r.GetString(5),
                SourceApp = r.IsDBNull(6) ? null : r.GetString(6),
                SourceTitle = r.IsDBNull(7) ? null : r.GetString(7),
                SizeBytes = r.GetInt64(8),
                ImgWidth = r.IsDBNull(9) ? null : r.GetInt32(9),
                ImgHeight = r.IsDBNull(10) ? null : r.GetInt32(10),
                ImgFormat = r.IsDBNull(11) ? null : r.GetString(11),
                Thumbnail = r.IsDBNull(12) ? null : (byte[])r[12],
            });
        }
        return list;
    }

    public int Count()
    {
        using var cmd = Cmd("SELECT COUNT(*) FROM ClipItem");
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public long? FindIdByHash(byte[] hash)
    {
        using var cmd = Cmd("SELECT Id FROM ClipItem WHERE Hash = $h");
        cmd.Parameters.AddWithValue("$h", hash);
        return cmd.ExecuteScalar() is long id ? id : null;
    }

    /// <summary>
    /// Adds a new item, or if an item with the same hash exists, updates its timestamp instead (CAP-5).
    /// Blob files are written before the row is committed (STO-9).
    /// </summary>
    public (long Id, bool Added) AddOrTouch(ClipItem item, IReadOnlyList<ClipFormatData> formats)
    {
        if (FindIdByHash(item.Hash) is long existing)
        {
            Touch(existing, item.LastUsedUtc);
            item.Id = existing;
            return (existing, false);
        }

        var blobHashes = new string?[formats.Count];
        for (int i = 0; i < formats.Count; i++)
        {
            if (formats[i].Data.Length > InlineThreshold)
                blobHashes[i] = Blobs.Write(formats[i].Data);
        }

        using var tx = _db.BeginTransaction();
        long id;
        using (var cmd = Cmd("""
            INSERT INTO ClipItem (CreatedUtc, LastUsedUtc, Kind, Hash, PlainText, SourceApp, SourceTitle,
                                  SizeBytes, ImgWidth, ImgHeight, ImgFormat, Thumbnail)
            VALUES ($c, $u, $k, $h, $t, $sa, $st, $s, $w, $hh, $f, $th);
            SELECT last_insert_rowid();
            """, tx))
        {
            var text = item.PlainText;
            if (text != null && text.Length > ClipItem.PlainTextLimit)
                text = text[..ClipItem.PlainTextLimit];
            cmd.Parameters.AddWithValue("$c", item.CreatedUtc.ToUniversalTime().Ticks);
            cmd.Parameters.AddWithValue("$u", item.LastUsedUtc.ToUniversalTime().Ticks);
            cmd.Parameters.AddWithValue("$k", item.Kind.ToString());
            cmd.Parameters.AddWithValue("$h", item.Hash);
            cmd.Parameters.AddWithValue("$t", (object?)text ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$sa", (object?)item.SourceApp ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$st", (object?)item.SourceTitle ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$s", item.SizeBytes);
            cmd.Parameters.AddWithValue("$w", (object?)item.ImgWidth ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$hh", (object?)item.ImgHeight ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$f", (object?)item.ImgFormat ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$th", (object?)item.Thumbnail ?? DBNull.Value);
            id = (long)cmd.ExecuteScalar()!;
        }

        using (var cmd = Cmd("INSERT INTO ClipFormat (ItemId, Format, SizeBytes, Data, BlobHash) VALUES ($i, $f, $s, $d, $b)", tx))
        {
            var pI = cmd.Parameters.Add("$i", SqliteType.Integer);
            var pF = cmd.Parameters.Add("$f", SqliteType.Text);
            var pS = cmd.Parameters.Add("$s", SqliteType.Integer);
            var pD = cmd.Parameters.Add("$d", SqliteType.Blob);
            var pB = cmd.Parameters.Add("$b", SqliteType.Text);
            for (int i = 0; i < formats.Count; i++)
            {
                pI.Value = id;
                pF.Value = formats[i].Format;
                pS.Value = formats[i].Data.LongLength;
                pD.Value = blobHashes[i] == null ? formats[i].Data : DBNull.Value;
                pB.Value = (object?)blobHashes[i] ?? DBNull.Value;
                cmd.ExecuteNonQuery();
            }
        }
        tx.Commit();
        item.Id = id;
        return (id, true);
    }

    public void Touch(long id, DateTime lastUsedUtc)
    {
        using var cmd = Cmd("UPDATE ClipItem SET LastUsedUtc = $u WHERE Id = $id");
        cmd.Parameters.AddWithValue("$u", lastUsedUtc.ToUniversalTime().Ticks);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Reads every stored format of an item, including blob files (STO-11).</summary>
    public List<ClipFormatData> LoadFormats(long id)
    {
        var list = new List<ClipFormatData>();
        using var cmd = Cmd("SELECT Format, Data, BlobHash FROM ClipFormat WHERE ItemId = $id ORDER BY rowid");
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var format = r.GetString(0);
            if (!r.IsDBNull(1))
            {
                list.Add(new ClipFormatData(format, (byte[])r[1]));
                continue;
            }
            var hash = r.GetString(2);
            var data = Blobs.Read(hash);
            if (data == null)
                _log($"Blob {hash} for item {id} ({format}) is missing.");
            else
                list.Add(new ClipFormatData(format, data));
        }
        return list;
    }

    /// <summary>Deletes items: the rows are committed first, then unreferenced blob files are removed (STO-9).</summary>
    public void Delete(IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0) return;
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        using (var tx = _db.BeginTransaction())
        {
            using var sel = Cmd("SELECT BlobHash FROM ClipFormat WHERE ItemId = $id AND BlobHash IS NOT NULL", tx);
            var pSel = sel.Parameters.Add("$id", SqliteType.Integer);
            using var del = Cmd("DELETE FROM ClipItem WHERE Id = $id", tx);
            var pDel = del.Parameters.Add("$id", SqliteType.Integer);
            foreach (var id in ids)
            {
                pSel.Value = id;
                using (var r = sel.ExecuteReader())
                {
                    while (r.Read()) hashes.Add(r.GetString(0));
                }
                pDel.Value = id;
                del.ExecuteNonQuery();
            }
            tx.Commit();
        }
        DeleteUnreferencedBlobs(hashes);
    }

    /// <summary>Clears the whole history in one transaction, then deletes blob files (§6.1).</summary>
    public void Clear()
    {
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        using (var tx = _db.BeginTransaction())
        {
            using (var sel = Cmd("SELECT DISTINCT BlobHash FROM ClipFormat WHERE BlobHash IS NOT NULL", tx))
            using (var r = sel.ExecuteReader())
            {
                while (r.Read()) hashes.Add(r.GetString(0));
            }
            Exec(_db, "DELETE FROM ClipFormat; DELETE FROM ClipItem;", tx);
            tx.Commit();
        }
        DeleteUnreferencedBlobs(hashes);
    }

    /// <summary>Deletes the oldest items beyond <paramref name="maxItems"/> and returns their ids (STO-2).</summary>
    public List<long> EnforceLimit(int maxItems)
    {
        var ids = new List<long>();
        using (var cmd = Cmd("SELECT Id FROM ClipItem ORDER BY LastUsedUtc DESC, Id DESC LIMIT -1 OFFSET $n"))
        {
            cmd.Parameters.AddWithValue("$n", Math.Max(0, maxItems));
            using var r = cmd.ExecuteReader();
            while (r.Read()) ids.Add(r.GetInt64(0));
        }
        Delete(ids);
        return ids;
    }

    private void DeleteUnreferencedBlobs(IEnumerable<string> hashes)
    {
        using var cmd = Cmd("SELECT 1 FROM ClipFormat WHERE BlobHash = $h LIMIT 1");
        var p = cmd.Parameters.Add("$h", SqliteType.Text);
        foreach (var hash in hashes)
        {
            p.Value = hash;
            if (cmd.ExecuteScalar() == null)
                Blobs.Delete(hash);
        }
    }

    /// <summary>
    /// Startup cleanup (STO-10): removes temp files, rows whose blob file is missing, and blob files
    /// that no row references. Returns the ids of removed rows via <paramref name="removedIds"/>.
    /// </summary>
    public CleanupResult Cleanup(List<long>? removedIds = null)
    {
        int temps = Blobs.DeleteTempFiles();

        var referenced = new HashSet<string>(StringComparer.Ordinal);
        using (var cmd = Cmd("SELECT DISTINCT BlobHash FROM ClipFormat WHERE BlobHash IS NOT NULL"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read()) referenced.Add(r.GetString(0));
        }

        var broken = new HashSet<long>();
        using (var cmd = Cmd("SELECT DISTINCT ItemId FROM ClipFormat WHERE BlobHash = $h"))
        {
            var p = cmd.Parameters.Add("$h", SqliteType.Text);
            foreach (var hash in referenced)
            {
                if (Blobs.Exists(hash)) continue;
                p.Value = hash;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var id = r.GetInt64(0);
                    if (broken.Add(id))
                        _log($"Removing item {id}: blob file {hash} is missing.");
                }
            }
        }
        if (broken.Count > 0)
        {
            Delete(broken);
            removedIds?.AddRange(broken);
        }

        int orphans = 0;
        foreach (var hash in Blobs.EnumerateHashes().ToList())
        {
            if (referenced.Contains(hash)) continue;
            Blobs.Delete(hash);
            orphans++;
        }
        if (orphans > 0)
            _log($"Deleted {orphans} unreferenced blob file(s).");
        return new CleanupResult(orphans, broken.Count, temps);
    }

    public void Dispose()
    {
        _db?.Dispose();
    }
}
