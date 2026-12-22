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

    /// <summary>
    /// Entrada ligera: metadatos, progreso, favoritos, colecciones y etiquetas
    /// para TODA la librería (sin límite). No incluye CoverBlob: las portadas
    /// se cargan bajo demanda con <see cref="GetCoverBytes"/>.
    /// </summary>
    public List<LibraryEntry> GetAll()
    {
        var list = new List<LibraryEntry>();
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            var tagMap = LoadAllItemTagsMap(conn);

            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT FilePath, CurrentPage, TotalPages, ImageSettingsJson, LastOpenedUtc, MetadataJson, EbookSettingsJson, IsFavorite, ReadingState, CollectionId
                FROM Library
                ORDER BY LastOpenedUtc DESC;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var fp = reader.GetString(0);
                int currentPage = reader.GetInt32(1);
                int totalPages = reader.GetInt32(2);
                var imgJson = reader.IsDBNull(3) ? null : reader.GetString(3);
                var lastUtcStr = reader.GetString(4);
                var metaJson = reader.IsDBNull(5) ? null : reader.GetString(5);
                var ebookJson = reader.IsDBNull(6) ? null : reader.GetString(6);
                bool isFavorite = !reader.IsDBNull(7) && reader.GetInt32(7) != 0;
                int rawState = reader.IsDBNull(8) ? 0 : reader.GetInt32(8);
                long? collectionId = reader.IsDBNull(9) ? null : reader.GetInt64(9);

                var readingState = ResolveReadingState(rawState, currentPage, totalPages);

                ComicImageSettings? imgSettings = null;
                if (!string.IsNullOrWhiteSpace(imgJson))
                {
                    try { imgSettings = JsonSerializer.Deserialize<ComicImageSettings>(imgJson); }
                    catch { /* ignore corrupt json */ }
                }

                EbookReaderSettings? ebookSettings = null;
                if (!string.IsNullOrWhiteSpace(ebookJson))
                {
                    try { ebookSettings = JsonSerializer.Deserialize<EbookReaderSettings>(ebookJson); }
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
                    CurrentPage = currentPage,
                    TotalPages = totalPages,
                    ImageSettings = imgSettings,
                    EbookSettings = ebookSettings,
                    Metadata = metadata,
                    IsFavorite = isFavorite,
                    ReadingState = readingState,
                    CollectionId = collectionId,
                    Tags = tagMap.TryGetValue(fp, out var tags) ? tags : [],
                    LastOpenedUtc = lastUtc
                });
            }
        }
        return list;
    }

    private static readonly string PathWhereClause = OperatingSystem.IsWindows()
        ? "WHERE FilePath = $fp COLLATE NOCASE"
        : "WHERE FilePath = $fp";

    /// <summary>Rutas de elementos con portada almacenada (consulta ligera, sin BLOBs).</summary>
    public HashSet<string> GetCoveredPaths()
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT FilePath FROM Library WHERE CoverBlob IS NOT NULL;";
            using var r = cmd.ExecuteReader();
            var set = new HashSet<string>(OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);
            while (r.Read())
                set.Add(r.GetString(0));
            return set;
        }
    }

    /// <summary>Portada (JPEG) de un elemento, o null si no tiene. Consulta puntual.</summary>
    public byte[]? GetCoverBytes(string filePath)
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT CoverBlob FROM Library {PathWhereClause};";
            cmd.Parameters.AddWithValue("$fp", filePath);
            using var r = cmd.ExecuteReader();
            return r.Read() && !r.IsDBNull(0) ? (byte[])r.GetValue(0) : null;
        }
    }

    public LibraryEntry? GetByPath(string filePath)
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT FilePath, CurrentPage, TotalPages, CoverBlob, ImageSettingsJson, LastOpenedUtc, MetadataJson, EbookSettingsJson, IsFavorite, ReadingState, CollectionId
                FROM Library {PathWhereClause}
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$fp", filePath);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;

            var storedPath = reader.GetString(0);
            int currentPage = reader.GetInt32(1);
            int totalPages = reader.GetInt32(2);
            var cover = reader.IsDBNull(3) ? null : (byte[])reader.GetValue(3);
            var imgJson = reader.IsDBNull(4) ? null : reader.GetString(4);
            var metaJson = reader.IsDBNull(6) ? null : reader.GetString(6);
            var ebookJson = reader.IsDBNull(7) ? null : reader.GetString(7);
            bool isFavorite = !reader.IsDBNull(8) && reader.GetInt32(8) != 0;
            int rawState = reader.IsDBNull(9) ? 0 : reader.GetInt32(9);
            long? collectionId = reader.IsDBNull(10) ? null : reader.GetInt64(10);

            var readingState = ResolveReadingState(rawState, currentPage, totalPages);

            ComicImageSettings? imgSettings = null;
            if (!string.IsNullOrWhiteSpace(imgJson))
            {
                try { imgSettings = JsonSerializer.Deserialize<ComicImageSettings>(imgJson); }
                catch { }
            }

            EbookReaderSettings? ebookSettings = null;
            if (!string.IsNullOrWhiteSpace(ebookJson))
            {
                try { ebookSettings = JsonSerializer.Deserialize<EbookReaderSettings>(ebookJson); }
                catch { }
            }

            ComicMetadata? metadata = null;
            if (!string.IsNullOrWhiteSpace(metaJson))
            {
                try { metadata = JsonSerializer.Deserialize<ComicMetadata>(metaJson); }
                catch { }
            }

            DateTime.TryParse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var lastUtc);

            var tags = LoadItemTags(conn, storedPath);

            return new LibraryEntry
            {
                FilePath = storedPath,
                Title = Directory.Exists(storedPath)
                    ? Path.GetFileName(storedPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                    : Path.GetFileNameWithoutExtension(storedPath),
                CurrentPage = currentPage,
                TotalPages = totalPages,
                CoverBytes = cover,
                ImageSettings = imgSettings,
                EbookSettings = ebookSettings,
                Metadata = metadata,
                IsFavorite = isFavorite,
                ReadingState = readingState,
                CollectionId = collectionId,
                Tags = tags,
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
        var state = ComputeReadingStateFromProgress(currentPage, totalPages);
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO Library (FilePath, CurrentPage, TotalPages, ReadingState, LastOpenedUtc)
                VALUES ($fp, $page, $total, $state, $now)
                ON CONFLICT(FilePath) DO UPDATE SET
                    CurrentPage = excluded.CurrentPage,
                    TotalPages = excluded.TotalPages,
                    ReadingState = excluded.ReadingState,
                    LastOpenedUtc = excluded.LastOpenedUtc;
                """;
            cmd.Parameters.AddWithValue("$fp", filePath);
            cmd.Parameters.AddWithValue("$page", currentPage);
            cmd.Parameters.AddWithValue("$total", totalPages);
            cmd.Parameters.AddWithValue("$state", (int)state);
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
            cmd.CommandText = $"""
                UPDATE Library
                SET ImageSettingsJson = $json
                {PathWhereClause};
                """;
            cmd.Parameters.AddWithValue("$fp", filePath);
            cmd.Parameters.AddWithValue("$json", settings is null ? DBNull.Value : JsonSerializer.Serialize(settings));
            cmd.ExecuteNonQuery();
        }
    }

    public void SaveEbookSettings(string filePath, EbookReaderSettings? settings)
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            var jsonVal = settings is null ? (object)DBNull.Value : JsonSerializer.Serialize(settings);
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = $"""
                    UPDATE Library
                    SET EbookSettingsJson = $json
                    {PathWhereClause};
                    """;
                cmd.Parameters.AddWithValue("$fp", filePath);
                cmd.Parameters.AddWithValue("$json", jsonVal);
                int affected = cmd.ExecuteNonQuery();
                if (affected > 0) return;
            }

            using var insertCmd = conn.CreateCommand();
            insertCmd.CommandText = """
                INSERT INTO Library (FilePath, CurrentPage, TotalPages, EbookSettingsJson, LastOpenedUtc)
                VALUES ($fp, 0, 0, $json, $now)
                ON CONFLICT(FilePath) DO UPDATE SET EbookSettingsJson = excluded.EbookSettingsJson;
                """;
            insertCmd.Parameters.AddWithValue("$fp", filePath);
            insertCmd.Parameters.AddWithValue("$json", jsonVal);
            insertCmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            insertCmd.ExecuteNonQuery();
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
                cmd.CommandText = $"DELETE FROM Library {PathWhereClause};";
                cmd.Parameters.AddWithValue("$fp", filePath);
                cmd.ExecuteNonQuery();
            }
            using (var cmdTags = conn.CreateCommand())
            {
                cmdTags.Transaction = tx;
                cmdTags.CommandText = $"DELETE FROM LibraryItemTags {PathWhereClause};";
                cmdTags.Parameters.AddWithValue("$fp", filePath);
                cmdTags.ExecuteNonQuery();
            }
            using (var cmdCache = conn.CreateCommand())
            {
                cmdCache.Transaction = tx;
                cmdCache.CommandText = "DELETE FROM ThumbnailCache WHERE FilePath = $fp;";
                cmdCache.Parameters.AddWithValue("$fp", filePath);
                cmdCache.ExecuteNonQuery();
            }
            using (var cmdNotes = conn.CreateCommand())
            {
                cmdNotes.Transaction = tx;
                cmdNotes.CommandText = $"""
                    DELETE FROM EbookBookmarks {PathWhereClause};
                    DELETE FROM ComicBookmarks {PathWhereClause};
                    DELETE FROM EbookHighlights {PathWhereClause};
                    """;
                cmdNotes.Parameters.AddWithValue("$fp", filePath);
                cmdNotes.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public void RemoveMany(IEnumerable<string> filePaths)
    {
        var paths = filePaths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (paths.Count == 0) return;
        foreach (var p in paths)
            Remove(p);
    }

    public void ClearAll()
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var tx = conn.BeginTransaction();
            foreach (var sql in new[]
            {
                "DELETE FROM Library;",
                "DELETE FROM LibraryItemTags;",
                "DELETE FROM LibraryTags;",
                "DELETE FROM LibraryCollections;",
                "DELETE FROM ThumbnailCache;",
                "DELETE FROM ComicBookmarks;",
                "DELETE FROM EbookBookmarks;",
                "DELETE FROM EbookHighlights;"
            })
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // FAVORITOS, ESTADO DE LECTURA, COLECCIONES Y ETIQUETAS
    // ═══════════════════════════════════════════════════════════════

    public static LibraryReadingState ComputeReadingStateFromProgress(int currentPage, int totalPages)
    {
        if (currentPage <= 0) return LibraryReadingState.Unread;
        if (totalPages > 0 && currentPage >= totalPages - 1) return LibraryReadingState.Read;
        return LibraryReadingState.Reading;
    }

    private static LibraryReadingState ResolveReadingState(int rawState, int currentPage, int totalPages)
    {
        if (rawState == (int)LibraryReadingState.Read) return LibraryReadingState.Read;
        if (rawState == (int)LibraryReadingState.Reading) return LibraryReadingState.Reading;
        if (currentPage > 0)
            return ComputeReadingStateFromProgress(currentPage, totalPages);
        return LibraryReadingState.Unread;
    }

    public void SetFavorite(string filePath, bool isFavorite) => SetFavorites([filePath], isFavorite);

    public void SetFavorites(IEnumerable<string> filePaths, bool isFavorite)
    {
        var paths = filePaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (paths.Count == 0) return;

        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var tx = conn.BeginTransaction();
            foreach (var fp in paths)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = $"UPDATE Library SET IsFavorite = $fav {PathWhereClause};";
                cmd.Parameters.AddWithValue("$fav", isFavorite ? 1 : 0);
                cmd.Parameters.AddWithValue("$fp", fp);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public void SetReadingState(string filePath, LibraryReadingState state) => SetReadingStates([filePath], state);

    public void SetReadingStates(IEnumerable<string> filePaths, LibraryReadingState state)
    {
        var paths = filePaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (paths.Count == 0) return;

        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var tx = conn.BeginTransaction();
            foreach (var fp in paths)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = state switch
                {
                    LibraryReadingState.Read => $"UPDATE Library SET ReadingState = 2, CurrentPage = CASE WHEN TotalPages > 0 THEN TotalPages ELSE CurrentPage END {PathWhereClause};",
                    LibraryReadingState.Unread => $"UPDATE Library SET ReadingState = 0, CurrentPage = 0 {PathWhereClause};",
                    _ => $"UPDATE Library SET ReadingState = 1 {PathWhereClause};"
                };
                cmd.Parameters.AddWithValue("$fp", fp);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public List<LibraryCollection> GetAllCollections()
    {
        var list = new List<LibraryCollection>();
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT Id, Name, CustomCoverBlob, CreatedUtc, UpdatedUtc, ParentCollectionId
                FROM LibraryCollections
                ORDER BY Name COLLATE NOCASE ASC;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                DateTime.TryParse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var created);
                DateTime.TryParse(reader.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var updated);
                list.Add(new LibraryCollection
                {
                    Id = reader.GetInt64(0),
                    Name = reader.GetString(1),
                    CustomCoverBytes = reader.IsDBNull(2) ? null : (byte[])reader.GetValue(2),
                    CreatedUtc = created,
                    UpdatedUtc = updated,
                    ParentCollectionId = reader.IsDBNull(5) ? null : reader.GetInt64(5)
                });
            }
        }
        return list;
    }

    public LibraryCollection CreateCollection(string name, long? parentCollectionId = null)
    {
        string clean = name.Trim();
        if (string.IsNullOrWhiteSpace(clean))
            throw new ArgumentException("Collection name cannot be empty.", nameof(name));

        var now = DateTime.UtcNow;
        var nowStr = now.ToString("O", CultureInfo.InvariantCulture);

        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using (var existingCmd = conn.CreateCommand())
            {
                existingCmd.CommandText = """
                    SELECT Id, Name, CustomCoverBlob, CreatedUtc, UpdatedUtc, ParentCollectionId
                    FROM LibraryCollections
                    WHERE COALESCE(ParentCollectionId, 0) = COALESCE($pid, 0) AND Name = $name COLLATE NOCASE
                    LIMIT 1;
                    """;
                existingCmd.Parameters.AddWithValue("$pid", parentCollectionId.HasValue ? parentCollectionId.Value : DBNull.Value);
                existingCmd.Parameters.AddWithValue("$name", clean);
                using var r = existingCmd.ExecuteReader();
                if (r.Read())
                {
                    DateTime.TryParse(r.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var c);
                    DateTime.TryParse(r.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var u);
                    return new LibraryCollection
                    {
                        Id = r.GetInt64(0),
                        Name = r.GetString(1),
                        CustomCoverBytes = r.IsDBNull(2) ? null : (byte[])r.GetValue(2),
                        CreatedUtc = c,
                        UpdatedUtc = u,
                        ParentCollectionId = r.IsDBNull(5) ? null : r.GetInt64(5)
                    };
                }
            }

            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO LibraryCollections (Name, ParentCollectionId, CreatedUtc, UpdatedUtc)
                VALUES ($name, $pid, $now, $now);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$name", clean);
            cmd.Parameters.AddWithValue("$pid", parentCollectionId.HasValue ? parentCollectionId.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("$now", nowStr);
            long id = (long)(cmd.ExecuteScalar() ?? 0L);

            return new LibraryCollection
            {
                Id = id,
                Name = clean,
                ParentCollectionId = parentCollectionId,
                CreatedUtc = now,
                UpdatedUtc = now
            };
        }
    }

    public bool MoveCollection(long collectionId, long? newParentCollectionId)
    {
        if (newParentCollectionId == collectionId) return false;

        lock (_lock)
        {
            using var conn = _db.CreateConnection();

            if (newParentCollectionId.HasValue)
            {
                var parentMap = new Dictionary<long, long?>();
                using (var mapCmd = conn.CreateCommand())
                {
                    mapCmd.CommandText = "SELECT Id, ParentCollectionId FROM LibraryCollections;";
                    using var r = mapCmd.ExecuteReader();
                    while (r.Read())
                        parentMap[r.GetInt64(0)] = r.IsDBNull(1) ? null : r.GetInt64(1);
                }

                long? cursor = newParentCollectionId;
                var visited = new HashSet<long>();
                while (cursor.HasValue)
                {
                    if (cursor.Value == collectionId) return false;
                    if (!visited.Add(cursor.Value)) return false;
                    cursor = parentMap.TryGetValue(cursor.Value, out var next) ? next : null;
                }
            }

            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE LibraryCollections SET ParentCollectionId = $pid, UpdatedUtc = $now WHERE Id = $id;";
                cmd.Parameters.AddWithValue("$pid", newParentCollectionId.HasValue ? newParentCollectionId.Value : DBNull.Value);
                cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("$id", collectionId);
                return cmd.ExecuteNonQuery() > 0;
            }
            catch (SqliteException)
            {
                return false;
            }
        }
    }

    public bool RenameCollection(long collectionId, string newName)
    {
        string clean = newName.Trim();
        if (string.IsNullOrWhiteSpace(clean)) return false;

        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE LibraryCollections SET Name = $name, UpdatedUtc = $now WHERE Id = $id;";
                cmd.Parameters.AddWithValue("$name", clean);
                cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("$id", collectionId);
                return cmd.ExecuteNonQuery() > 0;
            }
            catch (SqliteException)
            {
                return false;
            }
        }
    }

    public void SetCollectionCover(long collectionId, byte[]? coverBytes)
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE LibraryCollections SET CustomCoverBlob = $blob, UpdatedUtc = $now WHERE Id = $id;";
            cmd.Parameters.Add("$blob", SqliteType.Blob).Value = coverBytes is { Length: > 0 } ? coverBytes : DBNull.Value;
            cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$id", collectionId);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteCollection(long collectionId)
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var tx = conn.BeginTransaction();

            long? parentId = null;
            using (var cmdParent = conn.CreateCommand())
            {
                cmdParent.Transaction = tx;
                cmdParent.CommandText = "SELECT ParentCollectionId FROM LibraryCollections WHERE Id = $id;";
                cmdParent.Parameters.AddWithValue("$id", collectionId);
                var val = cmdParent.ExecuteScalar();
                if (val is long l) parentId = l;
            }

            using (var cmdItems = conn.CreateCommand())
            {
                cmdItems.Transaction = tx;
                cmdItems.CommandText = "UPDATE Library SET CollectionId = $pid WHERE CollectionId = $id;";
                cmdItems.Parameters.AddWithValue("$pid", parentId.HasValue ? parentId.Value : DBNull.Value);
                cmdItems.Parameters.AddWithValue("$id", collectionId);
                cmdItems.ExecuteNonQuery();
            }

            using (var cmdChildren = conn.CreateCommand())
            {
                cmdChildren.Transaction = tx;
                cmdChildren.CommandText = "UPDATE LibraryCollections SET ParentCollectionId = $pid WHERE ParentCollectionId = $id;";
                cmdChildren.Parameters.AddWithValue("$pid", parentId.HasValue ? parentId.Value : DBNull.Value);
                cmdChildren.Parameters.AddWithValue("$id", collectionId);
                cmdChildren.ExecuteNonQuery();
            }

            using (var cmdDel = conn.CreateCommand())
            {
                cmdDel.Transaction = tx;
                cmdDel.CommandText = "DELETE FROM LibraryCollections WHERE Id = $id;";
                cmdDel.Parameters.AddWithValue("$id", collectionId);
                cmdDel.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    /// <summary>
    /// Cuenta cuántos elementos tiene directamente dentro una colección
    /// (sin contar los de sus subcolecciones).
    /// </summary>
    public int GetCollectionItemCount(long collectionId)
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM Library WHERE CollectionId = $id;";
            cmd.Parameters.AddWithValue("$id", collectionId);
            return Convert.ToInt32(cmd.ExecuteScalar() ?? 0L);
        }
    }

    /// <summary>
    /// Cuenta cuántas colecciones internas (recursivas, sin contar la propia)
    /// y cuántos elementos tiene el subárbol de una colección.
    /// </summary>
    public (int Collections, int Items) GetCollectionSubtreeCounts(long collectionId)
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            var ids = GetSubtreeIds(conn, collectionId);
            int items = 0;
            foreach (var id in ids)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM Library WHERE CollectionId = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                items += Convert.ToInt32(cmd.ExecuteScalar() ?? 0L);
            }
            return (ids.Count - 1, items);
        }
    }

    /// <summary>
    /// Elimina una colección junto con todas sus colecciones internas y todos
    /// sus elementos (elementos, etiquetas, miniaturas y anotaciones).
    /// </summary>
    public void DeleteCollectionWithContents(long collectionId)
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var tx = conn.BeginTransaction();

            // 1. Subárbol completo de colecciones (la propia + descendientes)
            var ids = GetSubtreeIds(conn, collectionId);

            // 2. Rutas de los elementos del subárbol
            var paths = new List<string>();
            foreach (var id in ids)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT FilePath FROM Library WHERE CollectionId = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    paths.Add(r.GetString(0));
            }

            // 3. Eliminar los elementos con todos sus datos asociados
            foreach (var fp in paths)
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = $"""
                        DELETE FROM EbookBookmarks {PathWhereClause};
                        DELETE FROM ComicBookmarks {PathWhereClause};
                        DELETE FROM EbookHighlights {PathWhereClause};
                        DELETE FROM LibraryItemTags {PathWhereClause};
                        DELETE FROM ThumbnailCache WHERE FilePath = $fp;
                        DELETE FROM Library {PathWhereClause};
                        """;
                    cmd.Parameters.AddWithValue("$fp", fp);
                    cmd.ExecuteNonQuery();
                }
            }

            // 4. Eliminar las colecciones del subárbol
            foreach (var id in ids)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM LibraryCollections WHERE Id = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    private static List<long> GetSubtreeIds(SqliteConnection conn, long collectionId)
    {
        var ids = new List<long> { collectionId };
        var frontier = new List<long> { collectionId };
        while (frontier.Count > 0)
        {
            var next = new List<long>();
            foreach (var id in frontier)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT Id FROM LibraryCollections WHERE ParentCollectionId = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    next.Add(r.GetInt64(0));
            }
            ids.AddRange(next);
            frontier = next;
        }
        return ids;
    }

    public void SetItemCollection(string filePath, long? collectionId) => SetItemsCollection([filePath], collectionId);

    public void SetItemsCollection(IEnumerable<string> filePaths, long? collectionId)
    {
        var paths = filePaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (paths.Count == 0) return;

        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var tx = conn.BeginTransaction();
            foreach (var fp in paths)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = $"UPDATE Library SET CollectionId = $cid {PathWhereClause};";
                cmd.Parameters.AddWithValue("$cid", collectionId.HasValue ? collectionId.Value : DBNull.Value);
                cmd.Parameters.AddWithValue("$fp", fp);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public List<string> GetAllTags()
    {
        var list = new List<string>();
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT DISTINCT t.Name
                FROM LibraryTags t
                INNER JOIN LibraryItemTags it ON it.TagId = t.Id
                ORDER BY t.Name COLLATE NOCASE ASC;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                list.Add(reader.GetString(0));
        }
        return list;
    }

    public void SetItemTags(string filePath, IEnumerable<string> tagNames)
    {
        var cleanTags = tagNames
            .Select(t => t.Trim())
            .Where(t => !string.IsNullOrEmpty(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var tx = conn.BeginTransaction();

            string canonicalPath = ResolveCanonicalPath(conn, tx, filePath);

            using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = $"DELETE FROM LibraryItemTags {PathWhereClause};";
                del.Parameters.AddWithValue("$fp", canonicalPath);
                del.ExecuteNonQuery();
            }

            foreach (var tag in cleanTags)
            {
                long tagId = GetOrCreateTagId(conn, tx, tag);
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = "INSERT OR IGNORE INTO LibraryItemTags (FilePath, TagId) VALUES ($fp, $tid);";
                ins.Parameters.AddWithValue("$fp", canonicalPath);
                ins.Parameters.AddWithValue("$tid", tagId);
                ins.ExecuteNonQuery();
            }

            CleanupOrphanTags(conn, tx);
            tx.Commit();
        }
    }

    public void AddTagToItems(IEnumerable<string> filePaths, string tagName)
    {
        string clean = tagName.Trim();
        if (string.IsNullOrEmpty(clean)) return;
        var paths = filePaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (paths.Count == 0) return;

        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var tx = conn.BeginTransaction();
            long tagId = GetOrCreateTagId(conn, tx, clean);
            foreach (var fp in paths)
            {
                string canonicalPath = ResolveCanonicalPath(conn, tx, fp);
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = "INSERT OR IGNORE INTO LibraryItemTags (FilePath, TagId) VALUES ($fp, $tid);";
                ins.Parameters.AddWithValue("$fp", canonicalPath);
                ins.Parameters.AddWithValue("$tid", tagId);
                ins.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public void RemoveTagFromItems(IEnumerable<string> filePaths, string tagName)
    {
        string clean = tagName.Trim();
        if (string.IsNullOrEmpty(clean)) return;
        var paths = filePaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (paths.Count == 0) return;

        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var tx = conn.BeginTransaction();
            long? tagId = FindTagId(conn, tx, clean);
            if (tagId is null) return;

            foreach (var fp in paths)
            {
                using var del = conn.CreateCommand();
                del.Transaction = tx;
                del.CommandText = $"DELETE FROM LibraryItemTags {PathWhereClause} AND TagId = $tid;";
                del.Parameters.AddWithValue("$fp", fp);
                del.Parameters.AddWithValue("$tid", tagId.Value);
                del.ExecuteNonQuery();
            }
            CleanupOrphanTags(conn, tx);
            tx.Commit();
        }
    }

    private static string ResolveCanonicalPath(SqliteConnection conn, SqliteTransaction tx, string filePath)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT FilePath FROM Library {PathWhereClause} LIMIT 1;";
        cmd.Parameters.AddWithValue("$fp", filePath);
        return cmd.ExecuteScalar() as string ?? filePath;
    }

    private static long? FindTagId(SqliteConnection conn, SqliteTransaction tx, string tagName)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Id FROM LibraryTags WHERE Name = $name COLLATE NOCASE LIMIT 1;";
        cmd.Parameters.AddWithValue("$name", tagName);
        var val = cmd.ExecuteScalar();
        return val is long l ? l : null;
    }

    private static long GetOrCreateTagId(SqliteConnection conn, SqliteTransaction tx, string tagName)
    {
        var existing = FindTagId(conn, tx, tagName);
        if (existing.HasValue) return existing.Value;

        using var ins = conn.CreateCommand();
        ins.Transaction = tx;
        ins.CommandText = "INSERT INTO LibraryTags (Name) VALUES ($name); SELECT last_insert_rowid();";
        ins.Parameters.AddWithValue("$name", tagName);
        return (long)(ins.ExecuteScalar() ?? 0L);
    }

    private static void CleanupOrphanTags(SqliteConnection conn, SqliteTransaction tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM LibraryTags WHERE Id NOT IN (SELECT DISTINCT TagId FROM LibraryItemTags);";
        cmd.ExecuteNonQuery();
    }

    private static Dictionary<string, List<string>> LoadAllItemTagsMap(SqliteConnection conn)
    {
        var map = new Dictionary<string, List<string>>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT it.FilePath, t.Name
            FROM LibraryItemTags it
            INNER JOIN LibraryTags t ON t.Id = it.TagId
            ORDER BY t.Name COLLATE NOCASE ASC;
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var fp = reader.GetString(0);
            var tag = reader.GetString(1);
            if (!map.TryGetValue(fp, out var list))
            {
                list = [];
                map[fp] = list;
            }
            list.Add(tag);
        }
        return map;
    }

    private static List<string> LoadItemTags(SqliteConnection conn, string filePath)
    {
        var list = new List<string>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT t.Name
            FROM LibraryItemTags it
            INNER JOIN LibraryTags t ON t.Id = it.TagId
            WHERE it.FilePath = $fp {(OperatingSystem.IsWindows() ? "COLLATE NOCASE" : "")}
            ORDER BY t.Name COLLATE NOCASE ASC;
            """;
        cmd.Parameters.AddWithValue("$fp", filePath);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(reader.GetString(0));
        return list;
    }
}
