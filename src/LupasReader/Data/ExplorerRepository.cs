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
    private readonly AppDatabase _db;

    public ExplorerRepository(AppDatabase db)
    {
        _db = db;
    }

    public byte[]? GetCover(string filePath, long fileSize, long modifiedTicks)
    {
        using var conn = _db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT CoverBlob FROM ExplorerCovers
            WHERE FilePath = @path AND FileSize = @size AND ModifiedTicks = @mtime;
            """;
        cmd.Parameters.AddWithValue("@path", filePath);
        cmd.Parameters.AddWithValue("@size", fileSize);
        cmd.Parameters.AddWithValue("@mtime", modifiedTicks);

        var result = cmd.ExecuteScalar();
        return result is byte[] bytes ? bytes : null;
    }

    public void UpsertCover(string filePath, string folderPath, long fileSize, long modifiedTicks, byte[] coverBytes)
    {
        using var conn = _db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO ExplorerCovers (FilePath, FolderPath, FileSize, ModifiedTicks, CoverBlob, UpdatedUtc)
            VALUES (@path, @folder, @size, @mtime, @blob, @now)
            ON CONFLICT(FilePath) DO UPDATE SET
                FolderPath    = excluded.FolderPath,
                FileSize      = excluded.FileSize,
                ModifiedTicks = excluded.ModifiedTicks,
                CoverBlob     = excluded.CoverBlob,
                UpdatedUtc    = excluded.UpdatedUtc;
            """;
        cmd.Parameters.AddWithValue("@path", filePath);
        cmd.Parameters.AddWithValue("@folder", NormalizeFolder(folderPath));
        cmd.Parameters.AddWithValue("@size", fileSize);
        cmd.Parameters.AddWithValue("@mtime", modifiedTicks);
        cmd.Parameters.Add("@blob", SqliteType.Blob).Value = coverBytes;
        cmd.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public int DeleteCoversInFolder(string folderPath)
    {
        string normalized = NormalizeFolder(folderPath);
        string prefix = normalized.EndsWith(Path.DirectorySeparatorChar)
            ? normalized + "%"
            : normalized + Path.DirectorySeparatorChar + "%";

        using var conn = _db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            DELETE FROM ExplorerCovers
            WHERE FolderPath = @folder COLLATE NOCASE
               OR FolderPath LIKE @prefix COLLATE NOCASE;
            """;
        cmd.Parameters.AddWithValue("@folder", normalized);
        cmd.Parameters.AddWithValue("@prefix", prefix);
        return cmd.ExecuteNonQuery();
    }

    public int ClearAllCovers()
    {
        using var conn = _db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM ExplorerCovers;";
        return cmd.ExecuteNonQuery();
    }

    public List<ExplorerBookmark> GetAllBookmarks()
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

    public bool IsBookmarked(string folderPath)
    {
        string normalized = NormalizeFolder(folderPath);
        using var conn = _db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM ExplorerBookmarks WHERE FolderPath = @folder;";
        cmd.Parameters.AddWithValue("@folder", normalized);
        return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
    }

    public ExplorerBookmark UpsertBookmark(string folderPath, string comment)
    {
        string normalized = NormalizeFolder(folderPath);
        string now = DateTime.UtcNow.ToString("O");
        using var conn = _db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO ExplorerBookmarks (FolderPath, Comment, CreatedUtc)
            VALUES (@folder, @comment, @now)
            ON CONFLICT(FolderPath) DO UPDATE SET
                Comment = excluded.Comment;
            SELECT Id, FolderPath, Comment, CreatedUtc
            FROM ExplorerBookmarks WHERE FolderPath = @folder;
            """;
        cmd.Parameters.AddWithValue("@folder", normalized);
        cmd.Parameters.AddWithValue("@comment", comment ?? "");
        cmd.Parameters.AddWithValue("@now", now);

        using var r = cmd.ExecuteReader();
        r.Read();
        return new ExplorerBookmark(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3));
    }

    public void UpdateBookmarkComment(long id, string comment)
    {
        using var conn = _db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE ExplorerBookmarks SET Comment = @comment WHERE Id = @id;";
        cmd.Parameters.AddWithValue("@id", id);
        cmd.Parameters.AddWithValue("@comment", comment ?? "");
        cmd.ExecuteNonQuery();
    }

    public void DeleteBookmark(long id)
    {
        using var conn = _db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM ExplorerBookmarks WHERE Id = @id;";
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public void DeleteBookmarkByPath(string folderPath)
    {
        string normalized = NormalizeFolder(folderPath);
        using var conn = _db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM ExplorerBookmarks WHERE FolderPath = @folder;";
        cmd.Parameters.AddWithValue("@folder", normalized);
        cmd.ExecuteNonQuery();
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
