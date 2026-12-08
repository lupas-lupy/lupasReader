using Microsoft.Data.Sqlite;

namespace LupasReader.Data;

public sealed class ThumbnailCacheRepository
{
    private readonly AppDatabase _db;
    private readonly object _lock = new();

    public ThumbnailCacheRepository(AppDatabase db)
    {
        _db = db;
    }

    public byte[]? GetThumbnail(string filePath, int pageIndex)
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT ThumbBlob FROM ThumbnailCache
                WHERE FilePath = $fp AND PageIndex = $idx;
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
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO ThumbnailCache (FilePath, PageIndex, ThumbBlob)
                VALUES ($fp, $idx, $blob)
                ON CONFLICT(FilePath, PageIndex) DO UPDATE SET ThumbBlob = excluded.ThumbBlob;
                """;
            cmd.Parameters.AddWithValue("$fp", filePath);
            cmd.Parameters.AddWithValue("$idx", pageIndex);
            cmd.Parameters.Add("$blob", SqliteType.Blob).Value = jpegBytes;
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteForComic(string filePath)
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM ThumbnailCache WHERE FilePath = $fp;";
            cmd.Parameters.AddWithValue("$fp", filePath);
            cmd.ExecuteNonQuery();
        }
    }

    public int PurgeOrphansNotInLibrary()
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            int deleted;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "DELETE FROM ThumbnailCache WHERE FilePath NOT IN (SELECT FilePath FROM Library);";
                deleted = cmd.ExecuteNonQuery();
            }

            if (deleted > 0)
            {
                using var vacuum = conn.CreateCommand();
                vacuum.CommandText = "VACUUM;";
                vacuum.ExecuteNonQuery();
            }

            return deleted;
        }
    }

    public int ClearAll()
    {
        lock (_lock)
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
