using Microsoft.Data.Sqlite;

namespace LupasReader.Data;

public sealed class ThumbnailCacheRepository
{
    private readonly AppDatabase _db;

    public ThumbnailCacheRepository(AppDatabase db)
    {
        _db = db;
    }

    public byte[]? GetThumbnail(string filePath, int pageIndex)
    {
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT ThumbBlob FROM ThumbnailCache
                WHERE FilePath = $fp {AppDatabase.PathCollation} AND PageIndex = $idx;
                """;
            cmd.Parameters.AddWithValue("$fp", filePath);
            cmd.Parameters.AddWithValue("$idx", pageIndex);
            var res = cmd.ExecuteScalar();
            return res is byte[] bytes ? bytes : null;
        }
    }

    public void SaveThumbnail(string filePath, int pageIndex, byte[] jpegBytes)
    {
        if (jpegBytes.Length == 0) return;
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            string canonicalPath = ResolveCanonicalThumbnailPath(conn, filePath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO ThumbnailCache (FilePath, PageIndex, ThumbBlob)
                VALUES ($fp, $idx, $blob)
                ON CONFLICT(FilePath, PageIndex) DO UPDATE SET ThumbBlob = excluded.ThumbBlob;
                """;
            cmd.Parameters.AddWithValue("$fp", canonicalPath);
            cmd.Parameters.AddWithValue("$idx", pageIndex);
            cmd.Parameters.Add("$blob", SqliteType.Blob).Value = jpegBytes;
            cmd.ExecuteNonQuery();
        }
    }

    private static string ResolveCanonicalThumbnailPath(SqliteConnection conn, string filePath)
    {
        if (!OperatingSystem.IsWindows())
            return filePath;

        string fromLibrary = AppDatabase.ResolveCanonicalLibraryPath(conn, null, filePath);
        if (!string.Equals(fromLibrary, filePath, StringComparison.Ordinal))
            return fromLibrary;

        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT FilePath FROM ThumbnailCache WHERE FilePath = $fp COLLATE NOCASE LIMIT 1;";
        cmd.Parameters.AddWithValue("$fp", filePath);
        return cmd.ExecuteScalar() as string ?? fromLibrary;
    }

    public void DeleteForComic(string filePath)
    {
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"DELETE FROM ThumbnailCache {AppDatabase.PathWhereClause};";
            cmd.Parameters.AddWithValue("$fp", filePath);
            cmd.ExecuteNonQuery();
        }
    }

    public int PurgeOrphansNotInLibrary(bool vacuum = false)
    {
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            int deleted;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = $"""
                    DELETE FROM ThumbnailCache
                    WHERE NOT EXISTS (
                        SELECT 1 FROM Library
                        WHERE Library.FilePath = ThumbnailCache.FilePath {AppDatabase.PathCollation}
                    );
                    """;
                deleted = cmd.ExecuteNonQuery();
            }

            if (vacuum && deleted > 0)
            {
                using var vacuumCmd = conn.CreateCommand();
                vacuumCmd.CommandText = "VACUUM;";
                vacuumCmd.ExecuteNonQuery();
            }

            return deleted;
        }
    }

    public int ClearAll()
    {
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            int deleted;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "DELETE FROM ThumbnailCache;";
                deleted = cmd.ExecuteNonQuery();
            }

            using (var vacuum = conn.CreateCommand())
            {
                vacuum.CommandText = "PRAGMA wal_checkpoint(TRUNCATE); VACUUM;";
                vacuum.ExecuteNonQuery();
            }

            return deleted;
        }
    }
}
