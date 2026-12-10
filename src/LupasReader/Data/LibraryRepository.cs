using System.Globalization;
using System.Text.Json;
using LupasReader.Models;
using Microsoft.Data.Sqlite;

namespace LupasReader.Data;

public sealed class LibraryRepository
{
    private readonly AppDatabase _db;
    private readonly object _lock = new();

    public LibraryRepository(AppDatabase db)
    {
        _db = db;
    }

    public List<LibraryEntry> GetAll()
    {
        var list = new List<LibraryEntry>();
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT FilePath, CurrentPage, TotalPages, CoverBlob, ImageSettingsJson, LastOpenedUtc, MetadataJson
                FROM Library
                ORDER BY LastOpenedUtc DESC
                LIMIT 200;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var fp = reader.GetString(0);
                var cover = reader.IsDBNull(3) ? null : (byte[])reader.GetValue(3);
                var imgJson = reader.IsDBNull(4) ? null : reader.GetString(4);
                var lastUtcStr = reader.GetString(5);
                var metaJson = reader.IsDBNull(6) ? null : reader.GetString(6);

                ComicImageSettings? imgSettings = null;
                if (!string.IsNullOrWhiteSpace(imgJson))
                {
                    try { imgSettings = JsonSerializer.Deserialize<ComicImageSettings>(imgJson); }
                    catch { /* ignore corrupt json */ }
                }

                ComicMetadata? metadata = null;
                if (!string.IsNullOrWhiteSpace(metaJson))
                {
                    try { metadata = JsonSerializer.Deserialize<ComicMetadata>(metaJson); }
                    catch { }
                }

                if (!DateTime.TryParse(lastUtcStr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var lastUtc))
                    lastUtc = DateTime.UtcNow;

                list.Add(new LibraryEntry
                {
                    FilePath = fp,
                    Title = Path.GetFileName(fp.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) is var baseName && Directory.Exists(fp)
                        ? baseName
                        : Path.GetFileNameWithoutExtension(fp),
                    CurrentPage = reader.GetInt32(1),
                    TotalPages = reader.GetInt32(2),
                    CoverBytes = cover,
                    ImageSettings = imgSettings,
                    Metadata = metadata,
                    LastOpenedUtc = lastUtc
                });
            }
        }
        return list;
    }

    public LibraryEntry? GetByPath(string filePath)
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT FilePath, CurrentPage, TotalPages, CoverBlob, ImageSettingsJson, LastOpenedUtc, MetadataJson
                FROM Library WHERE FilePath = $fp;
                """;
            cmd.Parameters.AddWithValue("$fp", filePath);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;

            var cover = reader.IsDBNull(3) ? null : (byte[])reader.GetValue(3);
            var imgJson = reader.IsDBNull(4) ? null : reader.GetString(4);
            var metaJson = reader.IsDBNull(6) ? null : reader.GetString(6);

            ComicImageSettings? imgSettings = null;
            if (!string.IsNullOrWhiteSpace(imgJson))
            {
                try { imgSettings = JsonSerializer.Deserialize<ComicImageSettings>(imgJson); }
                catch { }
            }

            ComicMetadata? metadata = null;
            if (!string.IsNullOrWhiteSpace(metaJson))
            {
                try { metadata = JsonSerializer.Deserialize<ComicMetadata>(metaJson); }
                catch { }
            }

            DateTime.TryParse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var lastUtc);

            return new LibraryEntry
            {
                FilePath = filePath,
                Title = Directory.Exists(filePath)
                    ? Path.GetFileName(filePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                    : Path.GetFileNameWithoutExtension(filePath),
                CurrentPage = reader.GetInt32(1),
                TotalPages = reader.GetInt32(2),
                CoverBytes = cover,
                ImageSettings = imgSettings,
                Metadata = metadata,
                LastOpenedUtc = lastUtc
            };
        }
    }

    public void TouchOpened(string filePath, int totalPages, ComicImageSettings defaultImageSettings, ComicMetadata? metadata = null)
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO Library (FilePath, CurrentPage, TotalPages, ImageSettingsJson, MetadataJson, LastOpenedUtc)
                VALUES ($fp, 0, $total, $json, $meta, $now)
                ON CONFLICT(FilePath) DO UPDATE SET
                    TotalPages = excluded.TotalPages,
                    LastOpenedUtc = excluded.LastOpenedUtc,
                    ImageSettingsJson = COALESCE(Library.ImageSettingsJson, excluded.ImageSettingsJson),
                    MetadataJson = COALESCE(excluded.MetadataJson, Library.MetadataJson);
                """;
            cmd.Parameters.AddWithValue("$fp", filePath);
            cmd.Parameters.AddWithValue("$total", totalPages);
            cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(defaultImageSettings));
            cmd.Parameters.AddWithValue("$meta", metadata is null ? DBNull.Value : JsonSerializer.Serialize(metadata));
            cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
        }
    }

    public void UpdateProgress(string filePath, int currentPage, int totalPages)
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO Library (FilePath, CurrentPage, TotalPages, LastOpenedUtc)
                VALUES ($fp, $page, $total, $now)
                ON CONFLICT(FilePath) DO UPDATE SET
                    CurrentPage = excluded.CurrentPage,
                    TotalPages = excluded.TotalPages,
                    LastOpenedUtc = excluded.LastOpenedUtc;
                """;
            cmd.Parameters.AddWithValue("$fp", filePath);
            cmd.Parameters.AddWithValue("$page", currentPage);
            cmd.Parameters.AddWithValue("$total", totalPages);
            cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
        }
    }

    public void UpdateCoverIfMissing(string filePath, byte[] coverJpegBytes)
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE Library
                SET CoverBlob = $blob
                WHERE FilePath = $fp AND CoverBlob IS NULL;
                """;
            cmd.Parameters.AddWithValue("$fp", filePath);
            cmd.Parameters.Add("$blob", SqliteType.Blob).Value = coverJpegBytes;
            cmd.ExecuteNonQuery();
        }
    }

    public void UpdateCover(string filePath, byte[] coverJpegBytes)
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE Library
                SET CoverBlob = $blob
                WHERE FilePath = $fp;
                """;
            cmd.Parameters.AddWithValue("$fp", filePath);
            cmd.Parameters.Add("$blob", SqliteType.Blob).Value = coverJpegBytes;
            cmd.ExecuteNonQuery();
        }
    }

    public void SaveImageSettings(string filePath, ComicImageSettings? settings)
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE Library
                SET ImageSettingsJson = $json
                WHERE FilePath = $fp;
                """;
            cmd.Parameters.AddWithValue("$fp", filePath);
            cmd.Parameters.AddWithValue("$json", settings is null ? DBNull.Value : JsonSerializer.Serialize(settings));
            cmd.ExecuteNonQuery();
        }
    }

    public void Remove(string filePath)
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM Library WHERE FilePath = $fp;";
                cmd.Parameters.AddWithValue("$fp", filePath);
                cmd.ExecuteNonQuery();
            }
            using (var cmdCache = conn.CreateCommand())
            {
                cmdCache.Transaction = tx;
                cmdCache.CommandText = "DELETE FROM ThumbnailCache WHERE FilePath = $fp;";
                cmdCache.Parameters.AddWithValue("$fp", filePath);
                cmdCache.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public void ClearAll()
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM Library;";
                cmd.ExecuteNonQuery();
            }
            using (var cmdCache = conn.CreateCommand())
            {
                cmdCache.Transaction = tx;
                cmdCache.CommandText = "DELETE FROM ThumbnailCache;";
                cmdCache.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }
}
