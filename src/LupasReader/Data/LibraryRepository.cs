using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using LupasReader.Models;
using LupasReader.Services;
using Microsoft.Data.Sqlite;

namespace LupasReader.Data;

public sealed class LibraryRepository
{
    private readonly AppDatabase _db;
    private readonly LogService? _log;

    public LibraryRepository(AppDatabase db, LogService? log = null)
    {
        _db = db;
        _log = log;
    }

    private const string LibraryBaseSelectColumns =
        "FilePath, CurrentPage, TotalPages, ImageSettingsJson, LastOpenedUtc, MetadataJson, EbookSettingsJson, IsFavorite, ReadingState, CollectionId";

    /// <summary>
    /// Entrada ligera: metadatos, progreso, favoritos, colecciones y etiquetas
    /// para TODA la librería (sin límite). No incluye CoverBlob: las portadas
    /// se cargan bajo demanda con <see cref="GetCoverBytes"/>.
    /// </summary>
    public List<LibraryEntry> GetAll()
    {
        var list = new List<LibraryEntry>();
        using (var conn = _db.CreateConnection())
        {
            var tagMap = LoadAllItemTagsMap(conn);

            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT {LibraryBaseSelectColumns}
                FROM Library
                ORDER BY LastOpenedUtc DESC;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var fp = reader.GetString(0);
                var tags = tagMap.TryGetValue(fp, out var existingTags) ? existingTags : [];
                list.Add(ReadLibraryEntry(reader, tags, includeCover: false, computeTitle: false));
            }
        }

        // DAT-06/PERF-01: el título exige Directory.Exists por fila; se calcula
        // CON LA CONEXIÓN Y EL READER CERRADOS (antes: ~2.000 syscalls con el
        // reader abierto, la mitad duplicados dentro de ReadLibraryEntry).
        foreach (var entry in list)
            entry.Title = ComputeTitle(entry.FilePath);

        return list;
    }

    private static readonly string PathWhereClause = AppDatabase.PathWhereClause;

    /// <summary>Rutas de elementos con portada almacenada (consulta ligera, sin BLOBs).</summary>
    public HashSet<string> GetCoveredPaths()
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

    /// <summary>Portada (JPEG) de un elemento, o null si no tiene. Consulta puntual.</summary>
    public byte[]? GetCoverBytes(string filePath)
    {
        using var conn = _db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT CoverBlob FROM Library {PathWhereClause};";
        cmd.Parameters.AddWithValue("$fp", filePath);
        using var r = cmd.ExecuteReader();
        return r.Read() && !r.IsDBNull(0) ? (byte[])r.GetValue(0) : null;
    }

    public LibraryEntry? GetByPath(string filePath)
    {
        using var conn = _db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT {LibraryBaseSelectColumns}, CoverBlob
            FROM Library {PathWhereClause}
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$fp", filePath);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;

        var storedPath = reader.GetString(0);
        var tags = LoadItemTags(conn, storedPath);
        return ReadLibraryEntry(reader, tags, includeCover: true);
    }

    private LibraryEntry ReadLibraryEntry(SqliteDataReader reader, List<string> tags, bool includeCover, bool computeTitle = true)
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
        var cover = includeCover && !reader.IsDBNull(10) ? (byte[])reader.GetValue(10) : null;

        if (!DateTime.TryParse(lastUtcStr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var lastUtc))
            lastUtc = DateTime.UtcNow;

        return new LibraryEntry
        {
            FilePath = fp,
            Title = computeTitle ? ComputeTitle(fp) : string.Empty,
            CurrentPage = currentPage,
            TotalPages = totalPages,
            CoverBytes = cover,
            ImageSettings = DeserializeJson<ComicImageSettings>(imgJson, fp),
            EbookSettings = DeserializeJson<EbookReaderSettings>(ebookJson, fp),
            Metadata = DeserializeJson<ComicMetadata>(metaJson, fp),
            IsFavorite = isFavorite,
            ReadingState = ResolveReadingState(rawState, currentPage, totalPages),
            CollectionId = collectionId,
            Tags = tags,
            LastOpenedUtc = lastUtc
        };
    }

    /// <summary>
    /// Título de la entrada: nombre de carpeta si la ruta es un directorio,
    /// nombre de archivo sin extensión en caso contrario.
    /// </summary>
    public static string ComputeTitle(string filePath)
    {
        return Directory.Exists(filePath)
            ? Path.GetFileName(filePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            : Path.GetFileNameWithoutExtension(filePath);
    }

    private T? DeserializeJson<T>(string? json, string filePath) where T : class
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<T>(json); }
        catch (JsonException ex)
        {
            if (_log is not null)
                _log.Warn("LibraryRepository", $"JSON inválido ({typeof(T).Name}) para '{filePath}'", ex);
            else
                Trace.TraceWarning($"[LibraryRepository] JSON inválido ({typeof(T).Name}) para '{filePath}': {ex.Message}");
            return null;
        }
    }

    public void TouchOpened(string filePath, int totalPages, ComicImageSettings defaultImageSettings, ComicMetadata? metadata = null)
    {
        using var conn = _db.CreateConnection();
        // DAT-07: resolución canónica + upsert en una sola transacción IMMEDIATE —
        // dos hilos con casing distinto ya no pueden crear filas duplicadas.
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable, deferred: false);
        string canonicalPath = AppDatabase.ResolveCanonicalLibraryPath(conn, tx, filePath);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO Library (FilePath, CurrentPage, TotalPages, ImageSettingsJson, MetadataJson, LastOpenedUtc)
            VALUES ($fp, 0, $total, $json, $meta, $now)
            ON CONFLICT(FilePath) DO UPDATE SET
                TotalPages = excluded.TotalPages,
                LastOpenedUtc = excluded.LastOpenedUtc,
                ImageSettingsJson = COALESCE(Library.ImageSettingsJson, excluded.ImageSettingsJson),
                MetadataJson = COALESCE(Library.MetadataJson, excluded.MetadataJson);
            """;
        cmd.Parameters.AddWithValue("$fp", canonicalPath);
        cmd.Parameters.AddWithValue("$total", totalPages);
        cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(defaultImageSettings));
        cmd.Parameters.AddWithValue("$meta", metadata is null ? DBNull.Value : JsonSerializer.Serialize(metadata));
        cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    public void UpdateProgress(string filePath, int currentPage, int totalPages)
    {
        var state = ComputeReadingStateFromProgress(currentPage, totalPages);
        using var conn = _db.CreateConnection();
        // DAT-07: resolución canónica + upsert en la misma transacción IMMEDIATE.
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable, deferred: false);
        string canonicalPath = AppDatabase.ResolveCanonicalLibraryPath(conn, tx, filePath);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO Library (FilePath, CurrentPage, TotalPages, ReadingState, LastOpenedUtc)
            VALUES ($fp, $page, $total, $state, $now)
            ON CONFLICT(FilePath) DO UPDATE SET
                CurrentPage = excluded.CurrentPage,
                TotalPages = excluded.TotalPages,
                ReadingState = excluded.ReadingState,
                LastOpenedUtc = excluded.LastOpenedUtc;
            """;
        cmd.Parameters.AddWithValue("$fp", canonicalPath);
        cmd.Parameters.AddWithValue("$page", currentPage);
        cmd.Parameters.AddWithValue("$total", totalPages);
        cmd.Parameters.AddWithValue("$state", (int)state);
        cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    public void UpdateCoverIfMissing(string filePath, byte[] coverJpegBytes)
    {
        using var conn = _db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            UPDATE Library
            SET CoverBlob = $blob
            {PathWhereClause} AND CoverBlob IS NULL;
            """;
        cmd.Parameters.AddWithValue("$fp", filePath);
        cmd.Parameters.Add("$blob", SqliteType.Blob).Value = coverJpegBytes;
        cmd.ExecuteNonQuery();
    }

    public void UpdateCover(string filePath, byte[] coverJpegBytes)
    {
        using var conn = _db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            UPDATE Library
            SET CoverBlob = $blob
            {PathWhereClause};
            """;
        cmd.Parameters.AddWithValue("$fp", filePath);
        cmd.Parameters.Add("$blob", SqliteType.Blob).Value = coverJpegBytes;
        cmd.ExecuteNonQuery();
    }

    public void SaveImageSettings(string filePath, ComicImageSettings? settings)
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

    public void SaveEbookSettings(string filePath, EbookReaderSettings? settings)
    {
        using var conn = _db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            UPDATE Library
            SET EbookSettingsJson = $json
            {PathWhereClause};
            """;
        cmd.Parameters.AddWithValue("$fp", filePath);
        cmd.Parameters.AddWithValue("$json", settings is null ? (object)DBNull.Value : JsonSerializer.Serialize(settings));
        // DAT-07: si el UPDATE no afecta filas (el libro se borró durante el
        // debounce de 300 ms) es un no-op. Antes se reinsertaba una fila zombi
        // con TotalPages=0 que reaparecía en la biblioteca.
        cmd.ExecuteNonQuery();
    }

    public void Remove(string filePath)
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
            cmdCache.CommandText = $"DELETE FROM ThumbnailCache {PathWhereClause};";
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
        CleanupOrphanTags(conn, tx);
        tx.Commit();
    }

    public void RemoveMany(IEnumerable<string> filePaths)
    {
        var paths = filePaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToList();
        if (paths.Count == 0) return;

        using var conn = _db.CreateConnection();
        using var tx = conn.BeginTransaction();
        foreach (var fp in paths)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"""
                DELETE FROM Library {PathWhereClause};
                DELETE FROM ThumbnailCache {PathWhereClause};
                DELETE FROM LibraryItemTags {PathWhereClause};
                DELETE FROM EbookBookmarks {PathWhereClause};
                DELETE FROM ComicBookmarks {PathWhereClause};
                DELETE FROM EbookHighlights {PathWhereClause};
                """;
            cmd.Parameters.AddWithValue("$fp", fp);
            cmd.ExecuteNonQuery();
        }
        CleanupOrphanTags(conn, tx);
        tx.Commit();
    }

    public void ClearAll()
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

    public void SetReadingStates(IEnumerable<string> filePaths, LibraryReadingState state)
    {
        var paths = filePaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (paths.Count == 0) return;

        using var conn = _db.CreateConnection();
        using var tx = conn.BeginTransaction();
        foreach (var fp in paths)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = state switch
            {
                LibraryReadingState.Read => $"UPDATE Library SET ReadingState = 2, CurrentPage = CASE WHEN TotalPages > 0 THEN TotalPages - 1 ELSE CurrentPage END {PathWhereClause};",
                LibraryReadingState.Unread => $"UPDATE Library SET ReadingState = 0, CurrentPage = 0 {PathWhereClause};",
                _ => $"UPDATE Library SET ReadingState = 1 {PathWhereClause};"
            };
            cmd.Parameters.AddWithValue("$fp", fp);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>Listado ligero de colecciones: sin BLOBs de portada.
    /// PERF-06: los BLOBs se cargan bajo demanda con <see cref="GetCollectionCover"/>.</summary>
    public List<LibraryCollection> GetAllCollections()
    {
        var list = new List<LibraryCollection>();
        using var conn = _db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, Name, CustomCoverBlob IS NOT NULL, CreatedUtc, UpdatedUtc, ParentCollectionId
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
                HasCustomCover = reader.GetBoolean(2),
                CreatedUtc = created,
                UpdatedUtc = updated,
                ParentCollectionId = reader.IsDBNull(5) ? null : reader.GetInt64(5)
            });
        }
        return list;
    }

    /// <summary>Portada custom (BLOB) de una colección, o null si no tiene.</summary>
    public byte[]? GetCollectionCover(long collectionId)
    {
        using var conn = _db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT CustomCoverBlob FROM LibraryCollections WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", collectionId);
        using var r = cmd.ExecuteReader();
        return r.Read() && !r.IsDBNull(0) ? (byte[])r.GetValue(0) : null;
    }

    public LibraryCollection CreateCollection(string name, long? parentCollectionId = null)
    {
        string clean = name.Trim();
        if (string.IsNullOrWhiteSpace(clean))
            throw new ArgumentException("Collection name cannot be empty.", nameof(name));

        var now = DateTime.UtcNow;
        var nowStr = now.ToString("O", CultureInfo.InvariantCulture);

        using var conn = _db.CreateConnection();
        // DAT-10: check-existente + INSERT en una sola transacción IMMEDIATE
        // (antes: TOCTOU contra UX_LibraryCollections_Parent_Name entre ambas).
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable, deferred: false);

        // DAT-10: validar que el padre exista; si no, la colección nacería huérfana.
        if (parentCollectionId.HasValue)
        {
            using var parentCmd = conn.CreateCommand();
            parentCmd.Transaction = tx;
            parentCmd.CommandText = "SELECT 1 FROM LibraryCollections WHERE Id = $pid;";
            parentCmd.Parameters.AddWithValue("$pid", parentCollectionId.Value);
            if (parentCmd.ExecuteScalar() is null)
                throw new ArgumentException("Parent collection does not exist.", nameof(parentCollectionId));
        }

        using (var existingCmd = conn.CreateCommand())
        {
            existingCmd.Transaction = tx;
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
                    // DAT-10: antes quedaba en false con portada presente y la UI
                    // ocultaba la portada custom al re-invocar CreateCollection.
                    HasCustomCover = !r.IsDBNull(2),
                    CreatedUtc = c,
                    UpdatedUtc = u,
                    ParentCollectionId = r.IsDBNull(5) ? null : r.GetInt64(5)
                };
            }
        }

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO LibraryCollections (Name, ParentCollectionId, CreatedUtc, UpdatedUtc)
            VALUES ($name, $pid, $now, $now);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$name", clean);
        cmd.Parameters.AddWithValue("$pid", parentCollectionId.HasValue ? parentCollectionId.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$now", nowStr);
        long id = (long)(cmd.ExecuteScalar() ?? 0L);
        tx.Commit();

        return new LibraryCollection
        {
            Id = id,
            Name = clean,
            ParentCollectionId = parentCollectionId,
            CreatedUtc = now,
            UpdatedUtc = now
        };
    }

    public bool MoveCollection(long collectionId, long? newParentCollectionId)
    {
        if (newParentCollectionId == collectionId) return false;

        using var conn = _db.CreateConnection();
        // DAT-05: mapa de padres + validación + UPDATE en una sola transacción
        // IMMEDIATE (antes: TOCTOU entre lectura y escritura).
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable, deferred: false);

        if (newParentCollectionId.HasValue)
        {
            var parentMap = new Dictionary<long, long?>();
            using (var mapCmd = conn.CreateCommand())
            {
                mapCmd.Transaction = tx;
                mapCmd.CommandText = "SELECT Id, ParentCollectionId FROM LibraryCollections;";
                using var r = mapCmd.ExecuteReader();
                while (r.Read())
                    parentMap[r.GetInt64(0)] = r.IsDBNull(1) ? null : r.GetInt64(1);
            }

            // DAT-05: el padre destino debe existir; si no, la colección (y su
            // subárbol) desaparecía de la jerarquía visible.
            if (!parentMap.ContainsKey(newParentCollectionId.Value))
                return false;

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
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE LibraryCollections SET ParentCollectionId = $pid, UpdatedUtc = $now WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$pid", newParentCollectionId.HasValue ? newParentCollectionId.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$id", collectionId);
            bool moved = cmd.ExecuteNonQuery() > 0;
            tx.Commit();
            return moved;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19 || ex.SqliteExtendedErrorCode == 2067)
        {
            // DAT-05: 19 = SQLITE_CONSTRAINT, 2067 = SQLITE_CONSTRAINT_UNIQUE
            // (colisión de nombre con un sibling bajo UX_LibraryCollections_Parent_Name):
            // resultado de negocio → false. SQLITE_BUSY (5) / IOERR / CORRUPT se relanzan.
            return false;
        }
        catch (SqliteException ex)
        {
            // DAT-05: BUSY/IOERR/CORRUPT ya no se tragan en silencio.
            Trace.TraceWarning($"[LibraryRepository] MoveCollection({collectionId} → {newParentCollectionId}) falló: SQL code {ex.SqliteErrorCode}: {ex.Message}");
            throw;
        }
    }

    public bool RenameCollection(long collectionId, string newName)
    {
        string clean = newName.Trim();
        if (string.IsNullOrWhiteSpace(clean)) return false;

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
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19 || ex.SqliteExtendedErrorCode == 2067)
        {
            return false;
        }
        catch (SqliteException ex)
        {
            Trace.TraceWarning($"[LibraryRepository] RenameCollection({collectionId}) falló: SQL code {ex.SqliteErrorCode}: {ex.Message}");
            throw;
        }
    }

    public void SetCollectionCover(long collectionId, byte[]? coverBytes)
    {
        using var conn = _db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE LibraryCollections SET CustomCoverBlob = $blob, UpdatedUtc = $now WHERE Id = $id;";
        cmd.Parameters.Add("$blob", SqliteType.Blob).Value = coverBytes is { Length: > 0 } ? coverBytes : DBNull.Value;
        cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$id", collectionId);
        cmd.ExecuteNonQuery();
    }

    public void DeleteCollection(long collectionId)
    {
        using var conn = _db.CreateConnection();
        using var tx = conn.BeginTransaction();

        long? parentId = null;
        using (var cmdParent = conn.CreateCommand())
        {
            cmdParent.Transaction = tx;
            cmdParent.CommandText = "SELECT ParentCollectionId FROM LibraryCollections WHERE Id = $id;";
            cmdParent.Parameters.AddWithValue("$id", collectionId);
            using var r = cmdParent.ExecuteReader();
            if (!r.Read())
                return;
            parentId = r.IsDBNull(0) ? null : r.GetInt64(0);
        }

        var occupiedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cmdSiblings = conn.CreateCommand())
        {
            cmdSiblings.Transaction = tx;
            cmdSiblings.CommandText = """
                SELECT Name FROM LibraryCollections
                WHERE COALESCE(ParentCollectionId, 0) = COALESCE($pid, 0) AND Id <> $id;
                """;
            cmdSiblings.Parameters.AddWithValue("$pid", parentId.HasValue ? parentId.Value : DBNull.Value);
            cmdSiblings.Parameters.AddWithValue("$id", collectionId);
            using var r = cmdSiblings.ExecuteReader();
            while (r.Read())
                occupiedNames.Add(r.GetString(0));
        }

        var children = new List<(long Id, string Name)>();
        using (var cmdListChildren = conn.CreateCommand())
        {
            cmdListChildren.Transaction = tx;
            cmdListChildren.CommandText = """
                SELECT Id, Name FROM LibraryCollections
                WHERE ParentCollectionId = $id
                ORDER BY Id ASC;
                """;
            cmdListChildren.Parameters.AddWithValue("$id", collectionId);
            using var r = cmdListChildren.ExecuteReader();
            while (r.Read())
                children.Add((r.GetInt64(0), r.GetString(1)));
        }

        using (var cmdItems = conn.CreateCommand())
        {
            cmdItems.Transaction = tx;
            cmdItems.CommandText = "UPDATE Library SET CollectionId = $pid WHERE CollectionId = $id;";
            cmdItems.Parameters.AddWithValue("$pid", parentId.HasValue ? parentId.Value : DBNull.Value);
            cmdItems.Parameters.AddWithValue("$id", collectionId);
            cmdItems.ExecuteNonQuery();
        }

        // Delete the parent before reparenting children so a child with the exact
        // same name as the deleted parent can be promoted cleanly without colliding.
        using (var cmdDel = conn.CreateCommand())
        {
            cmdDel.Transaction = tx;
            cmdDel.CommandText = "DELETE FROM LibraryCollections WHERE Id = $id;";
            cmdDel.Parameters.AddWithValue("$id", collectionId);
            cmdDel.ExecuteNonQuery();
        }

        string nowStr = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        foreach (var (childId, childName) in children)
        {
            string targetName = childName;
            int suffix = 2;
            while (occupiedNames.Contains(targetName))
            {
                targetName = $"{childName} ({suffix++})";
            }
            occupiedNames.Add(targetName);

            using var cmdChildren = conn.CreateCommand();
            cmdChildren.Transaction = tx;
            cmdChildren.CommandText = """
                UPDATE LibraryCollections
                SET ParentCollectionId = $pid, Name = $name, UpdatedUtc = $now
                WHERE Id = $cid;
                """;
            cmdChildren.Parameters.AddWithValue("$pid", parentId.HasValue ? parentId.Value : DBNull.Value);
            cmdChildren.Parameters.AddWithValue("$name", targetName);
            cmdChildren.Parameters.AddWithValue("$now", nowStr);
            cmdChildren.Parameters.AddWithValue("$cid", childId);
            cmdChildren.ExecuteNonQuery();
        }

        tx.Commit();
    }

    /// <summary>
    /// Cuenta cuántos elementos tiene directamente dentro una colección
    /// (sin contar los de sus subcolecciones).
    /// </summary>
    public int GetCollectionItemCount(long collectionId)
    {
        using var conn = _db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM Library WHERE CollectionId = $id;";
        cmd.Parameters.AddWithValue("$id", collectionId);
        return Convert.ToInt32(cmd.ExecuteScalar() ?? 0L);
    }

    /// <summary>
    /// Elimina una colección junto con todas sus colecciones internas y todos
    /// sus elementos (elementos, etiquetas, miniaturas y anotaciones).
    /// </summary>
    public void DeleteCollectionWithContents(long collectionId)
    {
        using var conn = _db.CreateConnection();
        using var tx = conn.BeginTransaction();

        // 1. Subárbol completo de colecciones (la propia + descendientes)
        var ids = GetSubtreeIds(conn, collectionId, tx);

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
                    DELETE FROM ThumbnailCache {PathWhereClause};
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

        CleanupOrphanTags(conn, tx);
        tx.Commit();
    }

    internal List<long> GetSubtreeIdsForTest(long collectionId)
    {
        using var conn = _db.CreateConnection();
        return GetSubtreeIds(conn, collectionId);
    }

    internal static List<long> GetSubtreeIds(SqliteConnection conn, long collectionId, SqliteTransaction? tx = null)
    {
        var visited = new HashSet<long> { collectionId };
        var ids = new List<long> { collectionId };
        var frontier = new List<long> { collectionId };
        while (frontier.Count > 0)
        {
            var next = new List<long>();
            foreach (var id in frontier)
            {
                using var cmd = conn.CreateCommand();
                if (tx is not null) cmd.Transaction = tx;
                cmd.CommandText = "SELECT Id FROM LibraryCollections WHERE ParentCollectionId = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    long childId = r.GetInt64(0);
                    if (visited.Add(childId))
                        next.Add(childId);
                }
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

    public List<string> GetAllTags()
    {
        var list = new List<string>();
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
        return list;
    }

    public void SetItemTags(string filePath, IEnumerable<string> tagNames)
    {
        var cleanTags = tagNames
            .Select(t => t.Trim())
            .Where(t => !string.IsNullOrEmpty(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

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

    public void AddTagToItems(IEnumerable<string> filePaths, string tagName)
    {
        string clean = tagName.Trim();
        if (string.IsNullOrEmpty(clean)) return;
        var paths = filePaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (paths.Count == 0) return;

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

    public void RemoveTagFromItems(IEnumerable<string> filePaths, string tagName)
    {
        string clean = tagName.Trim();
        if (string.IsNullOrEmpty(clean)) return;
        var paths = filePaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (paths.Count == 0) return;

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

    private static string ResolveCanonicalPath(SqliteConnection conn, SqliteTransaction tx, string filePath)
        => AppDatabase.ResolveCanonicalLibraryPath(conn, tx, filePath);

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
