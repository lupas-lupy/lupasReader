using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// DAT-01..07 (+10, +17): capa SQLite — migración legacy sin crash, WAL
/// compactado de verdad, EndBlockIndex en backups, borrado de portadas por
/// carpeta acotado, colecciones sin huérfanos, GetAll sin syscalls con reader
/// abierto, rutas canónicas sin TOCTOU y sin filas zombi.
/// </summary>
public sealed class DataBlockFixesTests : IDisposable
{
    private readonly string _tempDir;

    public DataBlockFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "lupas_data_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private string DbPath(string name) => Path.Combine(_tempDir, name + ".db");

    private static long Scalar(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
    }

    // ═══════════════════════════════════════════════════════════════
    // DAT-01 + DAT-17: arranque con BD legacy y creación de índices
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void AppDatabase_LegacyDbWithoutMigratedColumns_InitializesAndCreatesIndexes()
    {
        string dbPath = DbPath("legacy");

        // BD legacy cruda: Library SIN CollectionId/MetadataJson/..., LibraryCollections
        // con UNIQUE(Name) y SIN ParentCollectionId (esquema pre-migración).
        using (var seed = new SqliteConnection($"Data Source={dbPath}"))
        {
            seed.Open();
            using var cmd = seed.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE Settings (Key TEXT PRIMARY KEY, Value TEXT NOT NULL);
                CREATE TABLE Library (
                    FilePath          TEXT PRIMARY KEY,
                    CurrentPage       INTEGER NOT NULL DEFAULT 0,
                    TotalPages        INTEGER NOT NULL DEFAULT 0,
                    CoverBlob         BLOB NULL,
                    ImageSettingsJson TEXT NULL,
                    LastOpenedUtc     TEXT NOT NULL
                );
                CREATE TABLE LibraryCollections (
                    Id            INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name          TEXT NOT NULL COLLATE NOCASE,
                    CustomCoverBlob BLOB NULL,
                    CreatedUtc    TEXT NOT NULL,
                    UpdatedUtc    TEXT NOT NULL,
                    UNIQUE(Name)
                );
                INSERT INTO Library (FilePath, CurrentPage, TotalPages, LastOpenedUtc)
                VALUES ('C:\legacy\old.cbz', 3, 10, '2024-01-01T00:00:00Z');
                INSERT INTO LibraryCollections (Name, CreatedUtc, UpdatedUtc)
                VALUES ('Legacy', '2024-01-01T00:00:00Z', '2024-01-01T00:00:00Z');
                """;
            cmd.ExecuteNonQuery();
        }

        // Sin el fix: el CREATE INDEX prematuro aborta el lote DDL y
        // EnsureColumnExists reventaba con 'no such table: SessionTabs'.
        var db = new AppDatabase(dbPath);

        using var conn = db.CreateConnection();
        foreach (var table in new[]
        {
            "Settings", "Library", "LibraryCollections", "LibraryTags", "LibraryItemTags",
            "SessionTabs", "ThumbnailCache", "EbookBookmarks", "ComicBookmarks",
            "EffectPresets", "EbookHighlights", "ExplorerCovers", "ExplorerBookmarks", "Shortcuts"
        })
            Assert.True(Scalar(conn, $"SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='{table}';") > 0,
                $"Falta la tabla {table} tras la migración legacy.");

        foreach (var idx in new[]
        {
            "IX_Library_CollectionId",
            "IX_LibraryCollections_ParentCollectionId",
            "UX_LibraryCollections_Parent_Name"
        })
            Assert.True(Scalar(conn, $"SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND name='{idx}';") > 0,
                $"Falta el índice {idx} tras la migración legacy.");

        // Datos legacy preservados por la migración DROP+RENAME.
        Assert.Equal(1, Scalar(conn, "SELECT COUNT(*) FROM Library;"));
        Assert.Equal(1, Scalar(conn, "SELECT COUNT(*) FROM LibraryCollections;"));
    }

    [Fact]
    public void AppDatabase_FreshDb_HasCollectionIndexes()
    {
        var db = new AppDatabase(DbPath("fresh"));
        using var conn = db.CreateConnection();
        foreach (var idx in new[] { "IX_Library_CollectionId", "IX_LibraryCollections_ParentCollectionId", "UX_LibraryCollections_Parent_Name" })
            Assert.True(Scalar(conn, $"SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND name='{idx}';") > 0,
                $"Falta el índice {idx} en BD nueva.");
    }

    // ═══════════════════════════════════════════════════════════════
    // DAT-02: el WAL se compacta de verdad tras VACUUM
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void CompactDatabase_ShinksWalFile()
    {
        string dbPath = DbPath("compact");
        var db = new AppDatabase(dbPath);

        // 25 blobs de 120 KB → BD + WAL crecen por encima de 3 MB.
        using (var conn = db.CreateConnection())
        {
            byte[] blob = new byte[120 * 1024];
            new Random(42).NextBytes(blob);
            for (int i = 0; i < 25; i++)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "INSERT INTO ThumbnailCache (FilePath, PageIndex, ThumbBlob) VALUES ($fp, 0, $blob);";
                cmd.Parameters.AddWithValue("$fp", $"C:\\x\\t{i}.cbz");
                cmd.Parameters.Add("$blob", SqliteType.Blob).Value = blob;
                cmd.ExecuteNonQuery();
            }
        }

        long sizeBefore = new FileInfo(dbPath).Length +
            (File.Exists(dbPath + "-wal") ? new FileInfo(dbPath + "-wal").Length : 0);
        Assert.True(sizeBefore > 3 * 1024 * 1024, $"BD+WAL demasiado pequeña para el test: {sizeBefore}");

        db.CompactDatabase();

        long walAfter = File.Exists(dbPath + "-wal") ? new FileInfo(dbPath + "-wal").Length : 0;
        // Sin el fix (checkpoint ANTES del VACUUM) el WAL queda ≈ el tamaño de la BD.
        Assert.True(walAfter < 64 * 1024, $"El WAL quedó en {walAfter} bytes tras CompactDatabase (esperado < 64 KB).");
    }

    // ═══════════════════════════════════════════════════════════════
    // DAT-03: EndBlockIndex sobrevive al ciclo de backup/restore
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void BackupImport_RoundTrip_PreservesEndBlockIndex()
    {
        string dbPath = DbPath("backup");
        var db = new AppDatabase(dbPath);
        var repo = new LibraryRepository(db);
        var backup = new LibraryBackupService(db, repo, new ImageProcessingService(), null);

        const string path = @"C:\lib\multi.epub";
        repo.TouchOpened(path, 10, new ComicImageSettings());
        using (var conn = db.CreateConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO EbookHighlights (FilePath, ChapterIndex, BlockIndex, EndBlockIndex, StartChar, EndChar, ColorHex, SelectedText, Note, CreatedUtc)
                VALUES ($fp, 1, 2, 5, 3, 9, '#FFFF00', 'texto multibloque', '', '2024-01-01T00:00:00Z');
                """;
            cmd.Parameters.AddWithValue("$fp", path);
            cmd.ExecuteNonQuery();
        }

        string jsonPath = Path.Combine(_tempDir, "backup.json");
        backup.Export(jsonPath);
        var data = backup.ReadBackup(jsonPath);
        Assert.NotNull(data);
        var stats = backup.Import(data!, replace: true);
        Assert.Equal(1, stats.Added);

        using (var conn = db.CreateConnection())
        {
            // Sin el fix: EndBlockIndex se perdía en el SELECT/INSERT del backup
            // y SQLite rellenaba -1 (resaltado truncado a mono-bloque).
            Assert.Equal(5, Scalar(conn, "SELECT EndBlockIndex FROM EbookHighlights WHERE FilePath = 'C:\\lib\\multi.epub';"));
            Assert.Equal(2, Scalar(conn, "SELECT BlockIndex FROM EbookHighlights WHERE FilePath = 'C:\\lib\\multi.epub';"));
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // DAT-04: DeleteCoversInFolder acotado y case-sensitive donde toca
    // ═══════════════════════════════════════════════════════════════

    private static void SeedCover(ExplorerRepository repo, string file, string folder)
        => repo.UpsertCover(file, folder, fileSize: 1234, modifiedTicks: 638000000000000000, coverBytes: [1, 2, 3]);

    [Fact]
    public void DeleteCoversInFolder_EmptyPath_DeletesNothing()
    {
        var db = new AppDatabase(DbPath("covers_empty"));
        var repo = new ExplorerRepository(db);
        SeedCover(repo, @"\\nas\comics\a.cbz", @"\\nas\comics");
        SeedCover(repo, @"C:\x\b.cbz", @"C:\x");

        Assert.Equal(0, repo.DeleteCoversInFolder(""));
        Assert.Equal(0, repo.DeleteCoversInFolder("   "));

        using var conn = db.CreateConnection();
        Assert.Equal(2, Scalar(conn, "SELECT COUNT(*) FROM ExplorerCovers;"));
    }

    [Fact]
    public void DeleteCoversInFolder_DeletesExactAndChildrenOnly()
    {
        var db = new AppDatabase(DbPath("covers_range"));
        var repo = new ExplorerRepository(db);
        SeedCover(repo, @"C:\x\Comics\a.cbz", @"C:\x\Comics");
        SeedCover(repo, @"C:\x\Comics\Sub\b.cbz", @"C:\x\Comics\Sub");
        SeedCover(repo, @"C:\x\Comics2\c.cbz", @"C:\x\Comics2");
        SeedCover(repo, @"C:\y\Comics\d.cbz", @"C:\y\Comics");

        Assert.Equal(2, repo.DeleteCoversInFolder(@"C:\x\Comics"));

        using var conn = db.CreateConnection();
        Assert.Equal(2, Scalar(conn, "SELECT COUNT(*) FROM ExplorerCovers;"));
        Assert.Equal(0, Scalar(conn, "SELECT COUNT(*) FROM ExplorerCovers WHERE FolderPath LIKE 'C:\\x\\Comics%' ESCAPE '\\';"));
        Assert.Equal(1, Scalar(conn, "SELECT COUNT(*) FROM ExplorerCovers WHERE FolderPath = 'C:\\x\\Comics2';"));
        Assert.Equal(1, Scalar(conn, "SELECT COUNT(*) FROM ExplorerCovers WHERE FolderPath = 'C:\\y\\Comics';"));
    }

    [Fact]
    public void DeleteCoversInFolder_Windows_PreservesCaseInsensitiveMatch()
    {
        if (!OperatingSystem.IsWindows()) return;

        var db = new AppDatabase(DbPath("covers_nocase"));
        var repo = new ExplorerRepository(db);
        SeedCover(repo, @"C:\X\Comics\a.cbz", @"C:\X\Comics");

        // En Windows el borrado sigue siendo case-insensitive (NOCASE explícito).
        Assert.Equal(1, repo.DeleteCoversInFolder(@"c:\x\comics"));

        using var conn = db.CreateConnection();
        Assert.Equal(0, Scalar(conn, "SELECT COUNT(*) FROM ExplorerCovers;"));
    }

    // ═══════════════════════════════════════════════════════════════
    // DAT-05 + DAT-10: colecciones sin huérfanos, con tx y validaciones
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void MoveCollection_NonexistentParent_ReturnsFalseAndKeepsState()
    {
        var db = new AppDatabase(DbPath("move_orphan"));
        var repo = new LibraryRepository(db);
        var a = repo.CreateCollection("A");

        Assert.False(repo.MoveCollection(a.Id, 999999));

        var aAfter = repo.GetAllCollections().Single(c => c.Id == a.Id);
        Assert.Null(aAfter.ParentCollectionId); // antes: huérfano invisible con padre 999999
    }

    [Fact]
    public void MoveCollection_ValidParent_Works_AndCycleRejected()
    {
        var db = new AppDatabase(DbPath("move_cycle"));
        var repo = new LibraryRepository(db);
        var a = repo.CreateCollection("A");
        var b = repo.CreateCollection("B");

        Assert.True(repo.MoveCollection(a.Id, b.Id));
        Assert.False(repo.MoveCollection(b.Id, a.Id)); // ciclo: A cuelga de B

        Assert.Equal(b.Id, repo.GetAllCollections().Single(c => c.Id == a.Id).ParentCollectionId);
    }

    [Fact]
    public void RenameCollection_SiblingNameCollision_ReturnsFalse()
    {
        var db = new AppDatabase(DbPath("rename_dup"));
        var repo = new LibraryRepository(db);
        var p = repo.CreateCollection("P");
        repo.CreateCollection("dup", p.Id);
        var tmp = repo.CreateCollection("tmp", p.Id);

        // UX_LibraryCollections_Parent_Name lo impide; antes el error se tragaba
        // indistinguiblemente, ahora false explícito (código 2067).
        Assert.False(repo.RenameCollection(tmp.Id, "dup"));
        Assert.Equal("tmp", repo.GetAllCollections().Single(c => c.Id == tmp.Id).Name);
    }

    [Fact]
    public void CreateCollection_ExistingWithCover_ReportsHasCustomCover()
    {
        var db = new AppDatabase(DbPath("create_cover"));
        var repo = new LibraryRepository(db);
        var first = repo.CreateCollection("ConPortada");
        repo.SetCollectionCover(first.Id, [9, 8, 7]);

        var again = repo.CreateCollection("ConPortada"); // rama "ya existe"
        Assert.Equal(first.Id, again.Id);
        Assert.True(again.HasCustomCover); // antes: false → la UI ocultaba la portada
    }

    [Fact]
    public void CreateCollection_NonexistentParent_Throws()
    {
        var repo = new LibraryRepository(new AppDatabase(DbPath("create_parent")));
        Assert.Throws<ArgumentException>(() => repo.CreateCollection("Huerfana", 999999));
    }

    // ═══════════════════════════════════════════════════════════════
    // DAT-06: GetAll con títulos correctos (sin duplicar syscalls)
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void GetAll_ComputesTitlesExactlyOnce()
    {
        var db = new AppDatabase(DbPath("getall"));
        var repo = new LibraryRepository(db);
        repo.TouchOpened(@"C:\lib\Comic One.cbz", 5, new ComicImageSettings());
        repo.TouchOpened(@"C:\lib\Novel.epub", 300, new ComicImageSettings());

        var all = repo.GetAll();
        Assert.Equal(2, all.Count);
        Assert.Contains(all, e => e.FilePath.EndsWith("Comic One.cbz") && e.Title == "Comic One" && e.TotalPages == 5);
        Assert.Contains(all, e => e.FilePath.EndsWith("Novel.epub") && e.Title == "Novel");
    }

    // ═══════════════════════════════════════════════════════════════
    // DAT-07: rutas canónicas sin TOCTOU, sin zombis, casing correcto
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void TouchOpened_DivergentCasing_SingleRow()
    {
        if (!OperatingSystem.IsWindows()) return;

        var db = new AppDatabase(DbPath("canon_touch"));
        var repo = new LibraryRepository(db);
        repo.TouchOpened(@"C:\Comics\A.cbz", 10, new ComicImageSettings());
        repo.TouchOpened(@"c:\comics\a.cbz", 12, new ComicImageSettings());

        using var conn = db.CreateConnection();
        Assert.Equal(1, Scalar(conn, "SELECT COUNT(*) FROM Library;")); // antes: 2 filas
        Assert.Equal(12, Scalar(conn, "SELECT TotalPages FROM Library;"));
    }

    [Fact]
    public void SaveEbookSettings_AfterRemove_DoesNotReinsertZombieRow()
    {
        var db = new AppDatabase(DbPath("zombie"));
        var repo = new LibraryRepository(db);
        const string path = @"C:\lib\gone.epub";
        repo.TouchOpened(path, 10, new ComicImageSettings());
        repo.Remove(path);

        // Debounce de 300 ms: la configuración llega después del borrado.
        repo.SaveEbookSettings(path, new EbookReaderSettings());

        using var conn = db.CreateConnection();
        Assert.Equal(0, Scalar(conn, "SELECT COUNT(*) FROM Library;")); // antes: fila zombi TotalPages=0
    }

    [Fact]
    public void SaveThumbnail_LibraryMatch_WinsOverInputCasing()
    {
        if (!OperatingSystem.IsWindows()) return;

        var db = new AppDatabase(DbPath("thumb_canon"));
        var repo = new LibraryRepository(db);
        var thumbs = new ThumbnailCacheRepository(db);
        repo.TouchOpened(@"C:\Comics\A.cbz", 10, new ComicImageSettings());

        thumbs.SaveThumbnail(@"c:\comics\a.cbz", 0, [1, 2, 3, 4]);

        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT FilePath FROM ThumbnailCache;";
        Assert.Equal(@"C:\Comics\A.cbz", cmd.ExecuteScalar() as string);
    }

    [Fact]
    public void SaveThumbnail_NotInLibrary_ReusesExistingThumbnailCacheCasing()
    {
        if (!OperatingSystem.IsWindows()) return;

        var db = new AppDatabase(DbPath("thumb_notlib"));
        var thumbs = new ThumbnailCacheRepository(db);

        thumbs.SaveThumbnail(@"D:\tab\old.cbz", 0, [1]);              // fila inicial, fuera de Library
        thumbs.SaveThumbnail(@"d:\TAB\OLD.cbz", 1, [2]);              // mismo fichero, casing distinto

        using var conn = db.CreateConnection();
        // Ambas páginas se archivan bajo el casing inicial de ThumbnailCache.
        Assert.Equal(1, Scalar(conn, "SELECT COUNT(DISTINCT FilePath) FROM ThumbnailCache;"));
        Assert.Equal(2, Scalar(conn, "SELECT COUNT(*) FROM ThumbnailCache WHERE FilePath = 'D:\\tab\\old.cbz';"));
        Assert.Equal(0, Scalar(conn, "SELECT COUNT(*) FROM ThumbnailCache WHERE FilePath = 'd:\\TAB\\OLD.cbz';"));
    }

    [Fact]
    public void DeleteCoversInFolder_RootDirectory_DeletesRootAndSubfoldersOnly()
    {
        var db = new AppDatabase(DbPath("covers_root"));
        var explorer = new ExplorerRepository(db);

        if (OperatingSystem.IsWindows())
        {
            explorer.UpsertCover(@"C:\root.cbz", @"C:\", 100, 1, [1]);
            explorer.UpsertCover(@"C:\Comics\a.cbz", @"C:\Comics", 100, 1, [1]);
            explorer.UpsertCover(@"C:\Comics\Sub\b.cbz", @"C:\Comics\Sub", 100, 1, [1]);
            explorer.UpsertCover(@"D:\Other\c.cbz", @"D:\Other", 100, 1, [1]);

            int deleted = explorer.DeleteCoversInFolder(@"C:\");
            Assert.Equal(3, deleted);

            using var conn = db.CreateConnection();
            Assert.Equal(1, Scalar(conn, "SELECT COUNT(*) FROM ExplorerCovers;"));
            Assert.Equal(1, Scalar(conn, "SELECT COUNT(*) FROM ExplorerCovers WHERE FolderPath = 'D:\\Other';"));
        }
        else
        {
            explorer.UpsertCover("/root.cbz", "/", 100, 1, [1]);
            explorer.UpsertCover("/comics/a.cbz", "/comics", 100, 1, [1]);
            int deleted = explorer.DeleteCoversInFolder("/");
            Assert.Equal(2, deleted);
        }
    }

    [Fact]
    public async Task TouchOpened_AndCreateCollection_ConcurrentCalls_UseImmediateTxWithoutBusy()
    {
        var db = new AppDatabase(DbPath("concurrent_immediate"));
        var repo = new LibraryRepository(db);

        // Con BEGIN DEFERRED, dos hilos concurrentes en SELECT+INSERT promocionan
        // a la vez y SQLite lanza SQLITE_BUSY inmediatamente sin respetar busy_timeout.
        var touchTasks = Enumerable.Range(0, 12).Select(i => Task.Run(() =>
        {
            string p = i % 2 == 0 ? @"C:\Comics\Same.cbz" : @"c:\comics\same.cbz";
            repo.TouchOpened(p, 10 + i, new ComicImageSettings());
        }));
        await Task.WhenAll(touchTasks);

        var colTasks = Enumerable.Range(0, 12).Select(i => Task.Run(() =>
        {
            string name = i % 2 == 0 ? "Shared" : "shared";
            return repo.CreateCollection(name);
        }));
        var collections = await Task.WhenAll(colTasks);

        using var conn = db.CreateConnection();
        if (OperatingSystem.IsWindows())
            Assert.Equal(1, Scalar(conn, "SELECT COUNT(*) FROM Library;"));
        Assert.Equal(1, Scalar(conn, "SELECT COUNT(*) FROM LibraryCollections;"));
        Assert.Single(collections.Select(c => c.Id).Distinct());
    }
}
