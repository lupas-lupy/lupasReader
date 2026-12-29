using System.Globalization;
using System.Text.Json;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 4 (Sección 2 — Persistencia, SQLite y copias de seguridad):
/// - DAT-08: SettingsRepository.Load parsea enteros con CultureInfo.InvariantCulture.
/// - DAT-09: Remove / RemoveMany / DeleteCollectionWithContents limpian etiquetas huérfanas.
/// - DAT-11: _upsertsSincePrune usa Interlocked en ExplorerRepository.UpsertCover.
/// - DAT-12: LibraryBackupService limita tamaño, valida campos, no pisa portadas en merge y deduplica anotaciones.
/// - DAT-13: EffectPresetRepository.Save devuelve el casing persistido con RETURNING.
/// - DAT-14: ExplorerRepository.UpsertBookmark rechaza ruta vacía y usa RETURNING.
/// - DAT-15: ThumbnailCacheRepository.PurgeOrphansNotInLibrary preserva pestañas efímeras en SessionTabs.
/// - DAT-16: LibraryBackupService.Import(replace: true) limpia SessionTabs.
/// </summary>
public sealed class Block4DataFixesTests : IDisposable
{
    private readonly string _tempDir;

    public Block4DataFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "lupas_block4_tests_" + Guid.NewGuid().ToString("N"));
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

    private AppDatabase CreateDb(string name) => new(Path.Combine(_tempDir, name));

    private static string SamplePath(string name)
        => OperatingSystem.IsWindows() ? $@"C:\comics\{name}" : $"/comics/{name}";

    // ── DAT-08 ──

    [Fact]
    public void SettingsRepository_Load_ParsesNegativeIntegersUnderNonAsciiMinusCulture()
    {
        var db = CreateDb("dat08.db");
        var repo = new SettingsRepository(db);
        repo.Set(nameof(AppSettings.TtsRate), -7);
        repo.Set(nameof(AppSettings.TtsPitch), -25);
        repo.Set(nameof(AppSettings.WindowX), -100);

        var prev = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("sv-SE");
            var loaded = repo.Load();

            Assert.Equal(-7, loaded.TtsRate);
            Assert.Equal(-25, loaded.TtsPitch);
            Assert.Equal(-100, loaded.WindowX);
        }
        finally
        {
            CultureInfo.CurrentCulture = prev;
        }
    }

    // ── DAT-09 ──

    [Fact]
    public void LibraryRepository_Remove_RemoveMany_DeleteCollectionWithContents_CleanUpOrphanTags()
    {
        var db = CreateDb("dat09.db");
        var lib = new LibraryRepository(db);
        var img = new ComicImageSettings();

        string p1 = SamplePath("a.cbz");
        string p2 = SamplePath("b.cbz");
        string p3 = SamplePath("c.cbz");
        string p4 = SamplePath("d.cbz");
        string pKeep = SamplePath("keep.cbz");

        lib.TouchOpened(p1, 10, img);
        lib.TouchOpened(p2, 10, img);
        lib.TouchOpened(p3, 10, img);
        lib.TouchOpened(p4, 10, img);
        lib.TouchOpened(pKeep, 10, img);

        lib.SetItemTags(p1, ["shared", "only-remove"]);
        lib.SetItemTags(p2, ["only-many-1"]);
        lib.SetItemTags(p3, ["only-many-2"]);
        var col = lib.CreateCollection("ToDelete");
        lib.SetItemCollection(p4, col.Id);
        lib.SetItemTags(p4, ["only-col", "shared"]);
        lib.SetItemTags(pKeep, ["shared"]);

        lib.Remove(p1);
        Assert.DoesNotContain("only-remove", lib.GetAllTags(), StringComparer.OrdinalIgnoreCase);
        Assert.Contains("shared", lib.GetAllTags(), StringComparer.OrdinalIgnoreCase);

        lib.RemoveMany([p2, p3]);
        Assert.DoesNotContain("only-many-1", lib.GetAllTags(), StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("only-many-2", lib.GetAllTags(), StringComparer.OrdinalIgnoreCase);
        Assert.Contains("shared", lib.GetAllTags(), StringComparer.OrdinalIgnoreCase);

        lib.DeleteCollectionWithContents(col.Id);
        Assert.DoesNotContain("only-col", lib.GetAllTags(), StringComparer.OrdinalIgnoreCase);
        Assert.Contains("shared", lib.GetAllTags(), StringComparer.OrdinalIgnoreCase);
    }

    // ── DAT-11 ──

    [Fact]
    public async Task ExplorerRepository_UpsertCover_ConcurrentWorkersPruneSafely()
    {
        var db = CreateDb("dat11.db");
        var repo = new ExplorerRepository(db)
        {
            MaxCachedCovers = 5,
            PruneBatchInterval = 4
        };
        string folder = SamplePath("folder");
        byte[] blob = [1, 2, 3, 4];

        var tasks = Enumerable.Range(0, 20).Select(i => Task.Run(() =>
            repo.UpsertCover(SamplePath($"folder/item_{i}.cbz"), folder, 100 + i, 1000 + i, blob)));
        await Task.WhenAll(tasks);

        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM ExplorerCovers;";
        long count = Convert.ToInt64(cmd.ExecuteScalar());
        Assert.InRange(count, 1, 8);
    }

    // ── DAT-12 & DAT-16 ──

    [Fact]
    public void LibraryBackupService_ImportMerge_DoesNotOverwriteExistingCollectionCustomCover()
    {
        var db = CreateDb("dat12_cover.db");
        var lib = new LibraryRepository(db);
        var backupSvc = new LibraryBackupService(db, lib, new ImageProcessingService(), log: null);

        var existing = lib.CreateCollection("Favorites");
        byte[] originalCover = [10, 20, 30];
        lib.SetCollectionCover(existing.Id, originalCover);

        var data = new LibraryBackupData
        {
            Version = 1,
            Collections =
            [
                new LibraryBackupCollection
                {
                    Id = 1,
                    Name = "Favorites",
                    CustomCoverBytes = [99, 88, 77]
                }
            ],
            Items = []
        };

        backupSvc.Import(data, replace: false);

        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT CustomCoverBlob FROM LibraryCollections WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", existing.Id);
        var saved = (byte[])cmd.ExecuteScalar()!;
        Assert.Equal(originalCover, saved);
    }

    [Fact]
    public void LibraryBackupService_Import_DeduplicatesAnnotationsAndRejectsInvalidIndices()
    {
        var db = CreateDb("dat12_ann.db");
        var lib = new LibraryRepository(db);
        var backupSvc = new LibraryBackupService(db, lib, new ImageProcessingService(), log: null);

        string fp = SamplePath("book.epub");
        var data = new LibraryBackupData
        {
            Version = 1,
            Items =
            [
                new LibraryBackupItem
                {
                    FilePath = fp,
                    TotalPages = 10,
                    ComicBookmarks =
                    [
                        new LibraryBackupComicBookmark { PageIndex = -1, Title = "Bad" },
                        new LibraryBackupComicBookmark { PageIndex = 3, Title = "Good" },
                        new LibraryBackupComicBookmark { PageIndex = 3, Title = "Good" }
                    ],
                    EbookBookmarks =
                    [
                        new LibraryBackupEbookBookmark { ChapterIndex = -1, PageInChapter = 0, Title = "Bad" },
                        new LibraryBackupEbookBookmark { ChapterIndex = 2, PageInChapter = 1, Title = "Ch2" },
                        new LibraryBackupEbookBookmark { ChapterIndex = 2, PageInChapter = 1, Title = "Ch2" }
                    ],
                    Highlights =
                    [
                        new LibraryBackupHighlight { ChapterIndex = 1, BlockIndex = 0, EndBlockIndex = 0, StartChar = 10, EndChar = 5, SelectedText = "Bad" },
                        new LibraryBackupHighlight { ChapterIndex = 1, BlockIndex = 0, EndBlockIndex = 1, StartChar = 2, EndChar = 8, SelectedText = "Good" },
                        new LibraryBackupHighlight { ChapterIndex = 1, BlockIndex = 0, EndBlockIndex = 1, StartChar = 2, EndChar = 8, SelectedText = "Good" }
                    ]
                }
            ]
        };

        backupSvc.Import(data, replace: true);

        using var conn = db.CreateConnection();
        long Count(string table)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM {table};";
            return Convert.ToInt64(cmd.ExecuteScalar());
        }

        Assert.Equal(1, Count("ComicBookmarks"));
        Assert.Equal(1, Count("EbookBookmarks"));
        Assert.Equal(1, Count("EbookHighlights"));
    }

    [Fact]
    public void LibraryBackupService_ReadBackup_RejectsOversizedFileAndClampsFields()
    {
        var db = CreateDb("dat12_read.db");
        var lib = new LibraryRepository(db);
        var backupSvc = new LibraryBackupService(db, lib, new ImageProcessingService(), log: null)
        {
            MaxBackupFileBytesLimit = 512
        };

        string bigPath = Path.Combine(_tempDir, "big_backup.json");
        File.WriteAllText(bigPath, new string(' ', 600));
        Assert.Null(backupSvc.ReadBackup(bigPath));

        backupSvc.MaxBackupFileBytesLimit = LibraryBackupService.MaxBackupFileBytes;
        string validPath = Path.Combine(_tempDir, "clamp_backup.json");
        var raw = new LibraryBackupData
        {
            Version = 1,
            Items =
            [
                new LibraryBackupItem
                {
                    FilePath = SamplePath("x.cbz"),
                    CurrentPage = -5,
                    TotalPages = -1,
                    ReadingState = 99,
                    ComicBookmarks =
                    [
                        new LibraryBackupComicBookmark { PageIndex = -2, Title = "bad" },
                        new LibraryBackupComicBookmark { PageIndex = 1, Title = "ok" }
                    ]
                }
            ]
        };
        File.WriteAllText(validPath, JsonSerializer.Serialize(raw));

        var parsed = backupSvc.ReadBackup(validPath);
        Assert.NotNull(parsed);
        var item = Assert.Single(parsed.Items);
        Assert.Equal(0, item.CurrentPage);
        Assert.Equal(0, item.TotalPages);
        Assert.Equal(2, item.ReadingState);
        Assert.Single(item.ComicBookmarks);
    }

    [Fact]
    public void LibraryBackupService_ImportReplace_ClearsSessionTabs()
    {
        var db = CreateDb("dat16.db");
        var lib = new LibraryRepository(db);
        var session = new SessionRepository(db);
        var backupSvc = new LibraryBackupService(db, lib, new ImageProcessingService(), log: null);

        session.SaveTabs([new SessionTabEntry { FilePath = SamplePath("stale.cbz"), CurrentPage = 2, IsActive = true, AddToLibrary = true }]);
        Assert.Single(session.GetTabs());

        backupSvc.Import(new LibraryBackupData { Version = 1 }, replace: true);
        Assert.Empty(session.GetTabs());
    }

    // ── DAT-13 ──

    [Fact]
    public void EffectPresetRepository_Save_ReturnsPersistedCasingOnCaseInsensitiveConflict()
    {
        var db = CreateDb("dat13.db");
        var repo = new EffectPresetRepository(db);

        var first = repo.Save("Manga", new ComicImageSettings { Contrast = 120 });
        var second = repo.Save("manga", new ComicImageSettings { Contrast = 140 });

        Assert.Equal("Manga", first.Name);
        Assert.Equal("Manga", second.Name);
        Assert.Equal(first.Id, second.Id);
        var all = repo.GetAll();
        Assert.Single(all);
        Assert.Equal("Manga", all[0].Name);
    }

    // ── DAT-14 ──

    [Fact]
    public void ExplorerRepository_UpsertBookmark_RejectsEmptyPathAndReturnsUpsertedRow()
    {
        var db = CreateDb("dat14.db");
        var repo = new ExplorerRepository(db);

        Assert.Throws<ArgumentException>(() => repo.UpsertBookmark("", "note"));
        Assert.Throws<ArgumentException>(() => repo.UpsertBookmark("   ", "note"));

        string folder = SamplePath("myfolder");
        var b1 = repo.UpsertBookmark(folder, "first");
        var b2 = repo.UpsertBookmark(folder, "updated");

        Assert.Equal(b1.Id, b2.Id);
        Assert.Equal("updated", b2.Comment);
        Assert.Single(repo.GetAllBookmarks());
    }

    // ── DAT-15 ──

    [Fact]
    public void ThumbnailCacheRepository_PurgeOrphansNotInLibrary_PreservesSessionTabThumbnails()
    {
        var db = CreateDb("dat15.db");
        var lib = new LibraryRepository(db);
        var session = new SessionRepository(db);
        var thumbs = new ThumbnailCacheRepository(db);

        string inLib = SamplePath("inlib.cbz");
        string ephemeral = SamplePath("ephemeral.cbz");
        string orphan = SamplePath("orphan.cbz");
        byte[] bytes = [1, 2, 3];

        lib.TouchOpened(inLib, 10, new ComicImageSettings());
        session.SaveTabs([new SessionTabEntry { FilePath = ephemeral, CurrentPage = 0, IsActive = true, AddToLibrary = false }]);

        thumbs.SaveThumbnail(inLib, 0, bytes);
        thumbs.SaveThumbnail(ephemeral, 0, bytes);
        thumbs.SaveThumbnail(orphan, 0, bytes);

        int deleted = thumbs.PurgeOrphansNotInLibrary();

        Assert.Equal(1, deleted);
        Assert.NotNull(thumbs.GetThumbnail(inLib, 0));
        Assert.NotNull(thumbs.GetThumbnail(ephemeral, 0));
        Assert.Null(thumbs.GetThumbnail(orphan, 0));
    }
}
