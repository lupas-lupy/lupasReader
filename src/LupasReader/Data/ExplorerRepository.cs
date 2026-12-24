using Microsoft.Data.Sqlite;

namespace LupasReader.Data;

public sealed record ExplorerBookmark(
    long Id,
    string FolderPath,
    string Comment,
    string CreatedUtc);

/// <summary>
/// Repositorio SQLite para la caché de portadas y marcadores de carpetas del Explorador.
/// </summary>
public sealed class ExplorerRepository
{
    public const int DefaultMaxCachedCovers = 5000;

    private readonly AppDatabase _db;
    private static readonly string PathCollation = AppDatabase.PathCollation;
    private int _upsertsSincePrune;

    internal int MaxCachedCovers { get; set; } = DefaultMaxCachedCovers;
    internal int PruneBatchInterval { get; set; } = 64;

    public ExplorerRepository(AppDatabase db)
    {
        _db = db;
    }

    internal static string EscapeLikePattern(string value)
        => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    public byte[]? GetCover(string filePath, long fileSize, long modifiedTicks)
    {
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT CoverBlob FROM ExplorerCovers
                WHERE FilePath = @path {PathCollation} AND FileSize = @size AND ModifiedTicks = @mtime;
                """;
            cmd.Parameters.AddWithValue("@path", filePath);
            cmd.Parameters.AddWithValue("@size", fileSize);
            cmd.Parameters.AddWithValue("@mtime", modifiedTicks);

            var result = cmd.ExecuteScalar();
            return result is byte[] bytes ? bytes : null;
        }
    }

    public void UpsertCover(string filePath, string folderPath, long fileSize, long modifiedTicks, byte[] coverBytes)
    {
        string normalizedFolder = NormalizeFolder(folderPath);
        string now = DateTime.UtcNow.ToString("O");

        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var tx = conn.BeginTransaction();

            int updated;
            using (var updateCmd = conn.CreateCommand())
            {
                updateCmd.Transaction = tx;
                updateCmd.CommandText = $"""
                    UPDATE ExplorerCovers
                    SET FolderPath    = @folder,
                        FileSize      = @size,
                        ModifiedTicks = @mtime,
                        CoverBlob     = @blob,
                        UpdatedUtc    = @now
                    WHERE FilePath = @path {PathCollation};
                    """;
                updateCmd.Parameters.AddWithValue("@path", filePath);
                updateCmd.Parameters.AddWithValue("@folder", normalizedFolder);
                updateCmd.Parameters.AddWithValue("@size", fileSize);
                updateCmd.Parameters.AddWithValue("@mtime", modifiedTicks);
                updateCmd.Parameters.Add("@blob", SqliteType.Blob).Value = coverBytes;
                updateCmd.Parameters.AddWithValue("@now", now);
                updated = updateCmd.ExecuteNonQuery();
            }

            if (updated == 0)
            {
                using var insertCmd = conn.CreateCommand();
                insertCmd.Transaction = tx;
                insertCmd.CommandText = """
                    INSERT INTO ExplorerCovers (FilePath, FolderPath, FileSize, ModifiedTicks, CoverBlob, UpdatedUtc)
                    VALUES (@path, @folder, @size, @mtime, @blob, @now);
                    """;
                insertCmd.Parameters.AddWithValue("@path", filePath);
                insertCmd.Parameters.AddWithValue("@folder", normalizedFolder);
                insertCmd.Parameters.AddWithValue("@size", fileSize);
                insertCmd.Parameters.AddWithValue("@mtime", modifiedTicks);
                insertCmd.Parameters.Add("@blob", SqliteType.Blob).Value = coverBytes;
                insertCmd.Parameters.AddWithValue("@now", now);
                insertCmd.ExecuteNonQuery();
            }

            if (++_upsertsSincePrune >= Math.Max(1, PruneBatchInterval))
            {
                _upsertsSincePrune = 0;
                PruneExcessCoversCore(conn, tx, MaxCachedCovers);
            }

            tx.Commit();
        }
    }

    public int PruneExcessCovers(int? maxEntries = null)
    {
        int limit = Math.Max(0, maxEntries ?? MaxCachedCovers);
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var tx = conn.BeginTransaction();
            int removed = PruneExcessCoversCore(conn, tx, limit);
            tx.Commit();
            return removed;
        }
    }

    private static int PruneExcessCoversCore(SqliteConnection conn, SqliteTransaction tx, int maxEntries)
    {
        if (maxEntries <= 0)
        {
            using var clearCmd = conn.CreateCommand();
            clearCmd.Transaction = tx;
            clearCmd.CommandText = "DELETE FROM ExplorerCovers;";
            return clearCmd.ExecuteNonQuery();
        }

        using var countCmd = conn.CreateCommand();
        countCmd.Transaction = tx;
        countCmd.CommandText = "SELECT COUNT(*) FROM ExplorerCovers;";
        long total = Convert.ToInt64(countCmd.ExecuteScalar());
        long excess = total - maxEntries;
        if (excess <= 0)
            return 0;

        using var deleteCmd = conn.CreateCommand();
        deleteCmd.Transaction = tx;
        deleteCmd.CommandText = """
            DELETE FROM ExplorerCovers
            WHERE FilePath IN (
                SELECT FilePath FROM ExplorerCovers
                ORDER BY UpdatedUtc ASC, rowid ASC
                LIMIT @excess
            );
            """;
        deleteCmd.Parameters.AddWithValue("@excess", excess);
        return deleteCmd.ExecuteNonQuery();
    }

    public int DeleteCoversInFolder(string folderPath)
    {
        string normalized = NormalizeFolder(folderPath);
        string escaped = EscapeLikePattern(normalized);
        string escapedSep = Path.DirectorySeparatorChar == '\\' ? "\\\\" : Path.DirectorySeparatorChar.ToString();
        string prefix = normalized.EndsWith(Path.DirectorySeparatorChar)
            ? escaped + "%"
            : escaped + escapedSep + "%";

        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                DELETE FROM ExplorerCovers
                WHERE FolderPath = @folder {PathCollation}
                   OR FolderPath {PathCollation} LIKE @prefix ESCAPE '\';
                """;
            cmd.Parameters.AddWithValue("@folder", normalized);
            cmd.Parameters.AddWithValue("@prefix", prefix);
            return cmd.ExecuteNonQuery();
        }
    }

    public int ClearAllCovers()
    {
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM ExplorerCovers;";
            return cmd.ExecuteNonQuery();
        }
    }

    public List<ExplorerBookmark> GetAllBookmarks()
    {
        lock (_db.SyncRoot)
        {
            var list = new List<ExplorerBookmark>();
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT Id, FolderPath, Comment, CreatedUtc
                FROM ExplorerBookmarks
                ORDER BY FolderPath COLLATE NOCASE ASC;
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new ExplorerBookmark(
                    r.GetInt64(0),
                    r.GetString(1),
                    r.GetString(2),
                    r.GetString(3)));
            }
            return list;
        }
    }

    public bool IsBookmarked(string folderPath)
    {
        string normalized = NormalizeFolder(folderPath);
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM ExplorerBookmarks WHERE FolderPath = @folder {PathCollation};";
            cmd.Parameters.AddWithValue("@folder", normalized);
            return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
        }
    }

    public ExplorerBookmark UpsertBookmark(string folderPath, string comment)
    {
        string normalized = NormalizeFolder(folderPath);
        string now = DateTime.UtcNow.ToString("O");
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                INSERT INTO ExplorerBookmarks (FolderPath, Comment, CreatedUtc)
                VALUES (@folder, @comment, @now)
                ON CONFLICT(FolderPath) DO UPDATE SET
                    Comment = excluded.Comment;
                SELECT Id, FolderPath, Comment, CreatedUtc
                FROM ExplorerBookmarks WHERE FolderPath = @folder {PathCollation};
                """;
            cmd.Parameters.AddWithValue("@folder", normalized);
            cmd.Parameters.AddWithValue("@comment", comment ?? "");
            cmd.Parameters.AddWithValue("@now", now);

            using var r = cmd.ExecuteReader();
            r.Read();
            return new ExplorerBookmark(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3));
        }
    }

    public void UpdateBookmarkComment(long id, string comment)
    {
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE ExplorerBookmarks SET Comment = @comment WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@id", id);
            cmd.Parameters.AddWithValue("@comment", comment ?? "");
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteBookmark(long id)
    {
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM ExplorerBookmarks WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteBookmarkByPath(string folderPath)
    {
        string normalized = NormalizeFolder(folderPath);
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"DELETE FROM ExplorerBookmarks WHERE FolderPath = @folder {PathCollation};";
            cmd.Parameters.AddWithValue("@folder", normalized);
            cmd.ExecuteNonQuery();
        }
    }

    private static string NormalizeFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        string full = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(full);
        if (!string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return full;
    }
}
