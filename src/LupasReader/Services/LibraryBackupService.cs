using System.Globalization;
using System.Text.Json;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services.Epub;
using LupasReader.Services.Sources;
using Microsoft.Data.Sqlite;

namespace LupasReader.Services;

// ═══════════════════════════════════════════════════════════════════
// Modelos del JSON de copia de seguridad de la librería
// (sin portadas: se regeneran desde los ficheros al importar)
// ═══════════════════════════════════════════════════════════════════

public sealed class LibraryBackupData
{
    public int Version { get; set; } = 1;
    public DateTime ExportedUtc { get; set; } = DateTime.UtcNow;
    public List<LibraryBackupCollection> Collections { get; set; } = [];
    public List<LibraryBackupItem> Items { get; set; } = [];
}

public sealed class LibraryBackupCollection
{
    public long Id { get; set; }
    public long? ParentId { get; set; }
    public string Name { get; set; } = "";

    /// <summary>Portada custom de la colección (PERS-01). Nullable: los respaldos
    /// anteriores a este campo no lo incluyen y las colecciones sin portada lo serializan como ausente.</summary>
    public byte[]? CustomCoverBytes { get; set; }
}

public sealed class LibraryBackupItem
{
    public string FilePath { get; set; } = "";
    public int CurrentPage { get; set; }
    public int TotalPages { get; set; }
    public DateTime LastOpenedUtc { get; set; } = DateTime.UtcNow;
    public bool IsFavorite { get; set; }
    public int ReadingState { get; set; }
    public long? CollectionId { get; set; }
    public List<string> Tags { get; set; } = [];
    public ComicImageSettings? ImageSettings { get; set; }
    public EbookReaderSettings? EbookSettings { get; set; }
    public ComicMetadata? Metadata { get; set; }
    public List<LibraryBackupComicBookmark> ComicBookmarks { get; set; } = [];
    public List<LibraryBackupEbookBookmark> EbookBookmarks { get; set; } = [];
    public List<LibraryBackupHighlight> Highlights { get; set; } = [];
}

public sealed class LibraryBackupComicBookmark
{
    public int PageIndex { get; set; }
    public string Title { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class LibraryBackupEbookBookmark
{
    public int ChapterIndex { get; set; }
    public int PageInChapter { get; set; }
    public string Title { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class LibraryBackupHighlight
{
    public int ChapterIndex { get; set; }
    public int BlockIndex { get; set; }
    /// <summary>DAT-03: bloque final de resaltados multi-bloque (-1 = mono-bloque).</summary>
    public int EndBlockIndex { get; set; } = -1;
    public int StartChar { get; set; }
    public int EndChar { get; set; }
    public string ColorHex { get; set; } = "#FFFF00";
    public string SelectedText { get; set; } = "";
    public string Note { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed record LibraryImportStats(int Added, int Skipped, IReadOnlyList<string> AddedPaths);

/// <summary>
/// Exporta e importa la librería completa a/desde un fichero JSON:
/// elementos, progreso, favoritos, estado de lectura, colecciones (carpetas),
/// etiquetas y anotaciones (marcadores y resaltados). Las portadas no se
/// exportan: se regeneran desde los ficheros originales al importar.
/// </summary>
public sealed class LibraryBackupService
{
    private const int BackupVersion = 1;

    private readonly AppDatabase _db;
    private readonly LibraryRepository _libraryRepo;
    private readonly ImageProcessingService _imgProc;
    private readonly LogService? _log;

    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    public LibraryBackupService(AppDatabase db, LibraryRepository libraryRepo, ImageProcessingService imgProc, LogService? log)
    {
        _db = db;
        _libraryRepo = libraryRepo;
        _imgProc = imgProc;
        _log = log;
    }

    private static string NowStr => DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

    // ═══════════════════════════════════════════════════════════════
    // EXPORTAR
    // ═══════════════════════════════════════════════════════════════

    /// <summary>Exporta la librería completa al fichero indicado. Devuelve el número de elementos exportados.</summary>
    public int Export(string jsonPath)
    {
        var data = BuildBackupData();
        var options = new JsonSerializerOptions { WriteIndented = true };
        string? dir = Path.GetDirectoryName(Path.GetFullPath(jsonPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        // Escritura atómica: primero a un .tmp en el mismo directorio (rename
        // atómico en el mismo volumen) y solo al final se reemplaza el destino.
        // Si algo falla a mitad, el backup anterior queda intacto.
        string tmpPath = jsonPath + ".tmp";
        try
        {
            File.WriteAllText(tmpPath, JsonSerializer.Serialize(data, options));
            File.Move(tmpPath, jsonPath, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmpPath); } catch { }
            throw;
        }
        return data.Items.Count;
    }

    public LibraryBackupData BuildBackupData()
    {
        var data = new LibraryBackupData { ExportedUtc = DateTime.UtcNow };

        using (var conn = _db.CreateConnection())
        using (var tx = conn.BeginTransaction())
        {
            // Colecciones
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    SELECT Id, Name, ParentCollectionId, CustomCoverBlob
                    FROM LibraryCollections
                    ORDER BY Id ASC;
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    data.Collections.Add(new LibraryBackupCollection
                    {
                        Id = r.GetInt64(0),
                        Name = r.GetString(1),
                        ParentId = r.IsDBNull(2) ? null : r.GetInt64(2),
                        CustomCoverBytes = r.IsDBNull(3) ? null : (byte[])r.GetValue(3)
                    });
                }
            }

            // Elementos (toda la librería, sin límite)
            var items = new Dictionary<string, LibraryBackupItem>(PathComparer);
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    SELECT FilePath, CurrentPage, TotalPages, ImageSettingsJson, EbookSettingsJson,
                           MetadataJson, LastOpenedUtc, IsFavorite, ReadingState, CollectionId
                    FROM Library
                    ORDER BY FilePath COLLATE NOCASE ASC;
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var fp = r.GetString(0);
                    var item = new LibraryBackupItem
                    {
                        FilePath = fp,
                        CurrentPage = r.GetInt32(1),
                        TotalPages = r.GetInt32(2),
                        ImageSettings = Deserialize<ComicImageSettings>(r.IsDBNull(3) ? null : r.GetString(3)),
                        EbookSettings = Deserialize<EbookReaderSettings>(r.IsDBNull(4) ? null : r.GetString(4)),
                        Metadata = Deserialize<ComicMetadata>(r.IsDBNull(5) ? null : r.GetString(5)),
                        LastOpenedUtc = DateTime.TryParse(r.GetString(6), CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind, out var dt) ? dt : DateTime.UtcNow,
                        IsFavorite = r.GetInt32(7) != 0,
                        ReadingState = r.GetInt32(8),
                        CollectionId = r.IsDBNull(9) ? null : r.GetInt64(9)
                    };
                    items[fp] = item;
                }
            }

            // Etiquetas por elemento
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    SELECT it.FilePath, t.Name
                    FROM LibraryItemTags it
                    INNER JOIN LibraryTags t ON t.Id = it.TagId
                    ORDER BY t.Name COLLATE NOCASE ASC;
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var fp = r.GetString(0);
                    if (items.TryGetValue(fp, out var item))
                        item.Tags.Add(r.GetString(1));
                }
            }

            // Marcadores de cómic
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    SELECT FilePath, PageIndex, Title, CreatedUtc
                    FROM ComicBookmarks
                    ORDER BY FilePath, PageIndex ASC, Id ASC;
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (items.TryGetValue(r.GetString(0), out var item))
                        item.ComicBookmarks.Add(new LibraryBackupComicBookmark
                        {
                            PageIndex = r.GetInt32(1),
                            Title = r.GetString(2),
                            CreatedUtc = ParseDate(r.GetString(3))
                        });
                }
            }

            // Marcadores de ebook
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    SELECT FilePath, ChapterIndex, PageInChapter, Title, CreatedUtc
                    FROM EbookBookmarks
                    ORDER BY FilePath, ChapterIndex ASC, PageInChapter ASC, Id ASC;
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (items.TryGetValue(r.GetString(0), out var item))
                        item.EbookBookmarks.Add(new LibraryBackupEbookBookmark
                        {
                            ChapterIndex = r.GetInt32(1),
                            PageInChapter = r.GetInt32(2),
                            Title = r.GetString(3),
                            CreatedUtc = ParseDate(r.GetString(4))
                        });
                }
            }

            // Resaltados / notas de ebook
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    SELECT FilePath, ChapterIndex, BlockIndex, EndBlockIndex, StartChar, EndChar, ColorHex, SelectedText, Note, CreatedUtc
                    FROM EbookHighlights
                    ORDER BY FilePath, ChapterIndex ASC, BlockIndex ASC, Id ASC;
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (items.TryGetValue(r.GetString(0), out var item))
                        item.Highlights.Add(new LibraryBackupHighlight
                        {
                            ChapterIndex = r.GetInt32(1),
                            BlockIndex = r.GetInt32(2),
                            EndBlockIndex = r.GetInt32(3),
                            StartChar = r.GetInt32(4),
                            EndChar = r.GetInt32(5),
                            ColorHex = r.GetString(6),
                            SelectedText = r.GetString(7),
                            Note = r.GetString(8),
                            CreatedUtc = ParseDate(r.GetString(9))
                        });
                }
            }

            data.Items = items.Values.OrderBy(i => i.FilePath, PathComparer).ToList();
            tx.Commit();
        }

        return data;
    }

    internal const long MaxBackupFileBytes = 64L * 1024 * 1024;
    internal const int MaxCollectionCoverBytes = 10 * 1024 * 1024;
    internal long MaxBackupFileBytesLimit { get; set; } = MaxBackupFileBytes;

    /// <summary>Lee y valida un fichero de copia de seguridad. Devuelve null si no es válido.</summary>
    public LibraryBackupData? ReadBackup(string jsonPath)
    {
        if (!File.Exists(jsonPath)) return null;

        try
        {
            var fi = new FileInfo(jsonPath);
            if (fi.Length > MaxBackupFileBytesLimit)
            {
                _log?.Warn("LibraryBackup", $"La copia de seguridad '{jsonPath}' supera el límite permitido ({fi.Length} bytes > {MaxBackupFileBytesLimit} bytes).");
                return null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.Warn("LibraryBackup", $"No se pudo inspeccionar la copia de seguridad '{jsonPath}'", ex);
            return null;
        }

        LibraryBackupData? data;
        try
        {
            string json = File.ReadAllText(jsonPath);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            if (!root.TryGetProperty("Version", out var versionProp) ||
                versionProp.ValueKind != JsonValueKind.Number ||
                !versionProp.TryGetInt32(out int version) ||
                version < 1 || version > BackupVersion)
                return null;

            if (!root.TryGetProperty("Collections", out var collectionsProp) ||
                collectionsProp.ValueKind != JsonValueKind.Array)
                return null;

            if (!root.TryGetProperty("Items", out var itemsProp) ||
                itemsProp.ValueKind != JsonValueKind.Array)
                return null;

            data = root.Deserialize<LibraryBackupData>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Fichero ilegible, bloqueado o JSON corrupto: se trata como copia no válida.
            _log?.Warn("LibraryBackup", $"No se pudo leer la copia de seguridad '{jsonPath}'", ex);
            return null;
        }

        if (data is null || data.Version < 1 || data.Version > BackupVersion) return null;

        // Normalizar listas y descartar elementos null/vacíos para evitar NREs en Import.
        data.Collections ??= [];
        data.Collections.RemoveAll(c => c is null || string.IsNullOrWhiteSpace(c.Name));
        foreach (var c in data.Collections)
        {
            if (c.CustomCoverBytes is { Length: > MaxCollectionCoverBytes })
                c.CustomCoverBytes = null;
        }
        data.Items ??= [];
        data.Items.RemoveAll(i => i is null || string.IsNullOrWhiteSpace(i.FilePath));
        foreach (var item in data.Items)
        {
            item.CurrentPage = Math.Max(0, item.CurrentPage);
            item.TotalPages = Math.Max(0, item.TotalPages);
            item.ReadingState = Math.Clamp(item.ReadingState, 0, 2);
            item.Tags ??= [];
            item.Tags.RemoveAll(string.IsNullOrWhiteSpace);
            item.ComicBookmarks ??= [];
            item.ComicBookmarks.RemoveAll(b => b is null || b.PageIndex < 0);
            item.EbookBookmarks ??= [];
            item.EbookBookmarks.RemoveAll(b => b is null || b.ChapterIndex < 0 || b.PageInChapter < 0);
            item.Highlights ??= [];
            item.Highlights.RemoveAll(h => h is null || h.ChapterIndex < 0 || h.BlockIndex < 0 || h.StartChar < 0 || h.EndChar < h.StartChar);
        }
        return data;
    }

    // ═══════════════════════════════════════════════════════════════
    // IMPORTAR
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// Importa la librería desde los datos indicados.
    /// replace = true: borra la librería actual y la recrea con los datos del JSON.
    /// replace = false: combina con la librería actual sin duplicar elementos;
    /// en los elementos ya existentes solo se añaden sus etiquetas (sin duplicar).
    /// </summary>
    public LibraryImportStats Import(LibraryBackupData data, bool replace)
    {
        ArgumentNullException.ThrowIfNull(data);

        int added = 0, skipped = 0;
        var addedPaths = new List<string>();
        var validCollections = (data.Collections ?? [])
            .Where(c => c is not null && !string.IsNullOrWhiteSpace(c.Name))
            .ToList();
        var validItems = (data.Items ?? [])
            .Where(i => i is not null && !string.IsNullOrWhiteSpace(i.FilePath))
            .ToList();

        using (var conn = _db.CreateConnection())
        using (var tx = conn.BeginTransaction())
        {
            if (replace)
            {
                foreach (var sql in new[]
                {
                    "DELETE FROM Library;",
                    "DELETE FROM LibraryItemTags;",
                    "DELETE FROM LibraryTags;",
                    "DELETE FROM LibraryCollections;",
                    "DELETE FROM ThumbnailCache;",
                    "DELETE FROM EbookBookmarks;",
                    "DELETE FROM ComicBookmarks;",
                    "DELETE FROM EbookHighlights;",
                    "DELETE FROM SessionTabs;"
                })
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = sql;
                    cmd.ExecuteNonQuery();
                }
            }

            // Mapa de elementos existentes (ruta tal cual está en la BD)
            var existingPaths = new Dictionary<string, string>(PathComparer);
            if (!replace)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT FilePath FROM Library;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    existingPaths[r.GetString(0)] = r.GetString(0);
            }

            // ── Colecciones (padres primero) ──
            var collectionMap = new Dictionary<long, long>();
            var pending = new List<LibraryBackupCollection>(validCollections);
            while (pending.Count > 0)
            {
                int before = pending.Count;
                for (int i = pending.Count - 1; i >= 0; i--)
                {
                    var c = pending[i];
                    long? newParent = null;
                    if (c.ParentId.HasValue)
                    {
                        if (!collectionMap.TryGetValue(c.ParentId.Value, out var mappedParent))
                            continue; // el padre aún no está creado
                        newParent = mappedParent;
                    }
                    long newId = InsertCollection(conn, tx, c.Name, newParent);
                    collectionMap[c.Id] = newId;
                    pending.RemoveAt(i);
                }
                if (pending.Count == before)
                {
                    // Jerarquía rota (padre inexistente o ciclo): crear el resto en la raíz.
                    foreach (var c in pending)
                        collectionMap[c.Id] = InsertCollection(conn, tx, c.Name, null);
                    pending.Clear();
                }
            }

            // ── Portadas custom de colecciones (PERS-01) ──
            // No son regenerables (pueden provenir de un archivo externo arbitrario),
            // así que viajan en el respaldo y se reescriben sobre las filas nuevas.
            foreach (var c in validCollections)
            {
                if (c.CustomCoverBytes is not { Length: > 0 and <= MaxCollectionCoverBytes })
                    continue;
                if (!collectionMap.TryGetValue(c.Id, out var newId))
                    continue;
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = replace
                    ? "UPDATE LibraryCollections SET CustomCoverBlob = $blob WHERE Id = $id;"
                    : "UPDATE LibraryCollections SET CustomCoverBlob = $blob WHERE Id = $id AND CustomCoverBlob IS NULL;";
                cmd.Parameters.Add("$blob", SqliteType.Blob).Value = c.CustomCoverBytes;
                cmd.Parameters.AddWithValue("$id", newId);
                cmd.ExecuteNonQuery();
            }

            // ── Elementos ──
            foreach (var item in validItems)
            {
                if (existingPaths.TryGetValue(item.FilePath, out var canonical))
                {
                    // Ya existe (o duplicado en el mismo respaldo): solo se añaden sus etiquetas
                    // (INSERT OR IGNORE evita duplicados).
                    foreach (var tag in CleanTags(item.Tags))
                        AddTagToItem(conn, tx, canonical, tag);
                    skipped++;
                    continue;
                }

                long? newCollectionId = null;
                if (item.CollectionId.HasValue &&
                    collectionMap.TryGetValue(item.CollectionId.Value, out var mapped))
                    newCollectionId = mapped;

                InsertLibraryItem(conn, tx, item, newCollectionId);
                existingPaths[item.FilePath] = item.FilePath;

                foreach (var tag in CleanTags(item.Tags))
                    AddTagToItem(conn, tx, item.FilePath, tag);

                InsertAnnotations(conn, tx, item);

                added++;
                addedPaths.Add(item.FilePath);
            }

            tx.Commit();
        }

        return new LibraryImportStats(added, skipped, addedPaths);
    }

    // ═══════════════════════════════════════════════════════════════
    // REGENERAR PORTADAS
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// Recrea de forma asíncrona (fuera del hilo de la UI) las portadas de los
    /// elementos indicados abriendo cada fichero y extrayendo su primera página
    /// (o la portada del libro). Devuelve cuántas portadas se han generado.
    /// </summary>
    public Task<int> RegenerateCoversAsync(IEnumerable<string> paths, CancellationToken cancellationToken = default)
    {
        var pathList = paths as IReadOnlyList<string> ?? paths.ToList();
        return Task.Run(async () =>
        {
            int generated = 0;
            foreach (var path in pathList)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (!File.Exists(path) && !Directory.Exists(path)) continue;
                    byte[]? cover = await GenerateCoverBytesAsync(path, cancellationToken).ConfigureAwait(false);
                    if (cover is { Length: > 0 })
                    {
                        _libraryRepo.UpdateCover(path, cover);
                        generated++;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // Fichero dañado o formato no soportado: sin portada, se ignora
                    // (se registra para poder diagnosticar ficheros problemáticos).
                    _log?.Warn("LibraryBackup", $"No se pudo regenerar la portada de '{path}'", ex);
                }
            }
            return generated;
        }, cancellationToken);
    }

    private async Task<byte[]?> GenerateCoverBytesAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Libros (EPUB/FB2/TXT/MD no tipo cómic): portada propia del libro.
        if (ComicSourceHelpers.IsEbookFile(path))
        {
            using var book = EpubBook.OpenDocument(path);
            if (!book.IsComicLike)
                return book.GetOrRenderCoverBytes();
        }

        // Cómics y carpetas: primera página.
        using var source = ComicSourceFactory.Open(path);
        if (source.Pages.Count == 0) return null;
        byte[]? raw = await source.GetPageBytesAsync(0, cancellationToken).ConfigureAwait(false);
        if (raw is not { Length: > 0 }) return null;

        using var bmp = ComicSourceHelpers.DecodeBitmap(raw);
        return bmp is null ? null : _imgProc.CreateCoverJpeg(bmp, 540, 720, 85);
    }

    // ═══════════════════════════════════════════════════════════════
    // SQL auxiliar
    // ═══════════════════════════════════════════════════════════════

    private long InsertCollection(SqliteConnection conn, SqliteTransaction tx, string name, long? parentId)
    {
        string clean = name.Trim();

        // Si ya existe una colección con el mismo nombre bajo el mismo padre
        // (índice único UX_LibraryCollections_Parent_Name), se reutiliza.
        using (var find = conn.CreateCommand())
        {
            find.Transaction = tx;
            find.CommandText = """
                SELECT Id FROM LibraryCollections
                WHERE COALESCE(ParentCollectionId, 0) = COALESCE($pid, 0) AND Name = $name COLLATE NOCASE
                LIMIT 1;
                """;
            find.Parameters.AddWithValue("$pid", parentId.HasValue ? parentId.Value : DBNull.Value);
            find.Parameters.AddWithValue("$name", clean);
            if (find.ExecuteScalar() is long existingId)
                return existingId;
        }

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO LibraryCollections (Name, ParentCollectionId, CreatedUtc, UpdatedUtc)
            VALUES ($name, $pid, $now, $now);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$name", clean);
        cmd.Parameters.AddWithValue("$pid", parentId.HasValue ? parentId.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$now", NowStr);
        return (long)(cmd.ExecuteScalar() ?? 0L);
    }

    private static void InsertLibraryItem(SqliteConnection conn, SqliteTransaction tx, LibraryBackupItem item, long? collectionId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR REPLACE INTO Library
                (FilePath, CurrentPage, TotalPages, CoverBlob, ImageSettingsJson,
                 EbookSettingsJson, MetadataJson, IsFavorite, ReadingState, CollectionId, LastOpenedUtc)
            VALUES
                ($fp, $page, $total, NULL, $img, $ebook, $meta, $fav, $state, $coll, $last);
            """;
        cmd.Parameters.AddWithValue("$fp", item.FilePath);
        cmd.Parameters.AddWithValue("$page", item.CurrentPage);
        cmd.Parameters.AddWithValue("$total", item.TotalPages);
        cmd.Parameters.AddWithValue("$img", item.ImageSettings is null ? DBNull.Value : JsonSerializer.Serialize(item.ImageSettings));
        cmd.Parameters.AddWithValue("$ebook", item.EbookSettings is null ? DBNull.Value : JsonSerializer.Serialize(item.EbookSettings));
        cmd.Parameters.AddWithValue("$meta", item.Metadata is null ? DBNull.Value : JsonSerializer.Serialize(item.Metadata));
        cmd.Parameters.AddWithValue("$fav", item.IsFavorite ? 1 : 0);
        cmd.Parameters.AddWithValue("$state", item.ReadingState);
        cmd.Parameters.AddWithValue("$coll", collectionId.HasValue ? collectionId.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$last", item.LastOpenedUtc == default
            ? NowStr
            : item.LastOpenedUtc.ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }

    private static void AddTagToItem(SqliteConnection conn, SqliteTransaction tx, string filePath, string tagName)
    {
        long tagId = GetOrCreateTagId(conn, tx, tagName);
        using var ins = conn.CreateCommand();
        ins.Transaction = tx;
        ins.CommandText = "INSERT OR IGNORE INTO LibraryItemTags (FilePath, TagId) VALUES ($fp, $tid);";
        ins.Parameters.AddWithValue("$fp", filePath);
        ins.Parameters.AddWithValue("$tid", tagId);
        ins.ExecuteNonQuery();
    }

    private static long GetOrCreateTagId(SqliteConnection conn, SqliteTransaction tx, string tagName)
    {
        using (var find = conn.CreateCommand())
        {
            find.Transaction = tx;
            find.CommandText = "SELECT Id FROM LibraryTags WHERE Name = $name COLLATE NOCASE LIMIT 1;";
            find.Parameters.AddWithValue("$name", tagName);
            if (find.ExecuteScalar() is long id) return id;
        }

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO LibraryTags (Name) VALUES ($name); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$name", tagName);
        return (long)(cmd.ExecuteScalar() ?? 0L);
    }

    private static void InsertAnnotations(SqliteConnection conn, SqliteTransaction tx, LibraryBackupItem item)
    {
        string pathCollation = AppDatabase.PathCollation;

        foreach (var b in item.ComicBookmarks ?? [])
        {
            if (b is null || b.PageIndex < 0) continue;
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"""
                INSERT INTO ComicBookmarks (FilePath, PageIndex, Title, CreatedUtc)
                SELECT $fp, $pi, $title, $now
                WHERE NOT EXISTS (
                    SELECT 1 FROM ComicBookmarks
                    WHERE FilePath = $fp {pathCollation} AND PageIndex = $pi AND Title = $title
                );
                """;
            cmd.Parameters.AddWithValue("$fp", item.FilePath);
            cmd.Parameters.AddWithValue("$pi", b.PageIndex);
            cmd.Parameters.AddWithValue("$title", b.Title ?? "");
            cmd.Parameters.AddWithValue("$now", b.CreatedUtc == default ? NowStr : b.CreatedUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
        }

        foreach (var b in item.EbookBookmarks ?? [])
        {
            if (b is null || b.ChapterIndex < 0 || b.PageInChapter < 0) continue;
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"""
                INSERT INTO EbookBookmarks (FilePath, ChapterIndex, PageInChapter, Title, CreatedUtc)
                SELECT $fp, $ch, $pg, $title, $now
                WHERE NOT EXISTS (
                    SELECT 1 FROM EbookBookmarks
                    WHERE FilePath = $fp {pathCollation} AND ChapterIndex = $ch AND PageInChapter = $pg AND Title = $title
                );
                """;
            cmd.Parameters.AddWithValue("$fp", item.FilePath);
            cmd.Parameters.AddWithValue("$ch", b.ChapterIndex);
            cmd.Parameters.AddWithValue("$pg", b.PageInChapter);
            cmd.Parameters.AddWithValue("$title", b.Title ?? "");
            cmd.Parameters.AddWithValue("$now", b.CreatedUtc == default ? NowStr : b.CreatedUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
        }

        foreach (var h in item.Highlights ?? [])
        {
            if (h is null || h.ChapterIndex < 0 || h.BlockIndex < 0 || h.StartChar < 0 || h.EndChar < h.StartChar) continue;
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"""
                INSERT INTO EbookHighlights (FilePath, ChapterIndex, BlockIndex, EndBlockIndex, StartChar, EndChar, ColorHex, SelectedText, Note, CreatedUtc)
                SELECT $fp, $ch, $blk, $endb, $s, $e, $col, $txt, $note, $now
                WHERE NOT EXISTS (
                    SELECT 1 FROM EbookHighlights
                    WHERE FilePath = $fp {pathCollation}
                      AND ChapterIndex = $ch
                      AND BlockIndex = $blk
                      AND EndBlockIndex = $endb
                      AND StartChar = $s
                      AND EndChar = $e
                );
                """;
            cmd.Parameters.AddWithValue("$fp", item.FilePath);
            cmd.Parameters.AddWithValue("$ch", h.ChapterIndex);
            cmd.Parameters.AddWithValue("$blk", h.BlockIndex);
            cmd.Parameters.AddWithValue("$endb", h.EndBlockIndex);
            cmd.Parameters.AddWithValue("$s", h.StartChar);
            cmd.Parameters.AddWithValue("$e", h.EndChar);
            cmd.Parameters.AddWithValue("$col", string.IsNullOrWhiteSpace(h.ColorHex) ? "#FFFF00" : h.ColorHex);
            cmd.Parameters.AddWithValue("$txt", h.SelectedText ?? "");
            cmd.Parameters.AddWithValue("$note", h.Note ?? "");
            cmd.Parameters.AddWithValue("$now", h.CreatedUtc == default ? NowStr : h.CreatedUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // Utilidades
    // ═══════════════════════════════════════════════════════════════

    private static List<string> CleanTags(IEnumerable<string>? tags) => tags?
        .Where(t => !string.IsNullOrWhiteSpace(t))
        .Select(t => t!.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList() ?? [];

    private static DateTime ParseDate(string s)
        => DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
            ? dt : DateTime.UtcNow;

    private static T? Deserialize<T>(string? json) where T : class
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<T>(json); }
        catch { return null; }
    }
}
