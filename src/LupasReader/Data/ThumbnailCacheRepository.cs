using System.Data;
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

    public void SaveThumbnail(string filePath, int pageIndex, byte[] jpegBytes)
    {
        if (jpegBytes.Length == 0) return;
        using var conn = _db.CreateConnection();
        // DAT-07: resolución canónica + insert en la misma transacción IMMEDIATE,
        // sin ventana TOCTOU entre ambas operaciones.
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable, deferred: false);
        string canonicalPath = ResolveCanonicalThumbnailPath(conn, tx, filePath);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO ThumbnailCache (FilePath, PageIndex, ThumbBlob)
            VALUES ($fp, $idx, $blob)
            ON CONFLICT(FilePath, PageIndex) DO UPDATE SET ThumbBlob = excluded.ThumbBlob;
            """;
        cmd.Parameters.AddWithValue("$fp", canonicalPath);
        cmd.Parameters.AddWithValue("$idx", pageIndex);
        cmd.Parameters.Add("$blob", SqliteType.Blob).Value = jpegBytes;
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    private static string ResolveCanonicalThumbnailPath(SqliteConnection conn, SqliteTransaction tx, string filePath)
    {
        if (!OperatingSystem.IsWindows())
            return filePath;

        // DAT-07: primero Library con detección de existencia REAL (ResolveCanonicalLibraryPath
        // no distingue "no encontrado" de "coincidencia exacta"); sólo si la ruta no está en
        // la biblioteca se consulta ThumbnailCache.
        using (var libCmd = conn.CreateCommand())
        {
            libCmd.Transaction = tx;
            libCmd.CommandText = "SELECT FilePath FROM Library WHERE FilePath = $fp COLLATE NOCASE LIMIT 1;";
            libCmd.Parameters.AddWithValue("$fp", filePath);
            if (libCmd.ExecuteScalar() is string libPath)
                return libPath;
        }

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT FilePath FROM ThumbnailCache WHERE FilePath = $fp COLLATE NOCASE LIMIT 1;";
        cmd.Parameters.AddWithValue("$fp", filePath);
        return cmd.ExecuteScalar() as string ?? filePath;
    }

    public int PurgeOrphansNotInLibrary(bool vacuum = false)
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
                )
                  AND NOT EXISTS (
                    SELECT 1 FROM SessionTabs
                    WHERE SessionTabs.FilePath = ThumbnailCache.FilePath {AppDatabase.PathCollation}
                );
                """;
            deleted = cmd.ExecuteNonQuery();
        }

        if (vacuum && deleted > 0)
        {
            using var vacuumCmd = conn.CreateCommand();
            // DAT-02: el checkpoint TRUNCATE va después del VACUUM para que el WAL
            // compactado no vuelva a ocupar el tamaño completo de la BD.
            vacuumCmd.CommandText = "VACUUM; PRAGMA wal_checkpoint(TRUNCATE);";
            vacuumCmd.ExecuteNonQuery();
        }

        return deleted;
    }

    public int ClearAll()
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
            // DAT-02: orden corregido (VACUUM primero, checkpoint TRUNCATE después).
            vacuum.CommandText = "VACUUM; PRAGMA wal_checkpoint(TRUNCATE);";
            vacuum.ExecuteNonQuery();
        }

        return deleted;
    }
}
