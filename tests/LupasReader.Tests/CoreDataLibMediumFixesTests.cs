using Avalonia.Input;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.ViewModels;
using Microsoft.Data.Sqlite;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class CoreDataLibMediumFixesTests : IDisposable
{
    private readonly string _tempDir;

    public CoreDataLibMediumFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_CDLMed_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore transient locks on Windows.
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // CORE-06: SingleInstanceService.Acquire & error backoff
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void SingleInstanceService_AcquireAndListen_WorksAndDisposesCleanly()
    {
        string key = $"test_{Guid.NewGuid():N}";
        using var svc = SingleInstanceService.Acquire(key);
        Assert.True(svc.IsPrimaryInstance);

        string? received = null;
        using var evt = new ManualResetEventSlim(false);
        svc.StartListening(p =>
        {
            received = p;
            evt.Set();
        });

        // SEC-07 (B): el payload debe ser una ruta existente con extensión de cómic.
        string comicPath = Path.Combine(_tempDir, "sample.cbz");
        File.WriteAllBytes(comicPath, [1, 2, 3]);

        Assert.True(svc.SendToPrimary(comicPath, timeoutMs: 1000));
        Assert.True(evt.Wait(2000));
        Assert.Equal(comicPath, received);
    }

    // ═══════════════════════════════════════════════════════════════
    // CORE-07: DibToSKBitmap uses Unpremul and honors BI_BITFIELDS masks
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void PlatformService_DibToSKBitmap_UsesUnpremulAndDecodesBitfields()
    {
        // 1x1 32bpp BI_BITFIELDS with swapped R/B masks (ABGR in memory: R=0x000000FF, G=0x0000FF00, B=0x00FF0000)
        byte[] dib = new byte[40 + 12 + 4];
        BitConverter.TryWriteBytes(dib.AsSpan(0, 4), 40);     // biSize
        BitConverter.TryWriteBytes(dib.AsSpan(4, 4), 1);      // biWidth
        BitConverter.TryWriteBytes(dib.AsSpan(8, 4), -1);     // biHeight (top-down)
        BitConverter.TryWriteBytes(dib.AsSpan(12, 2), (short)1);  // biPlanes
        BitConverter.TryWriteBytes(dib.AsSpan(14, 2), (short)32); // biBitCount
        BitConverter.TryWriteBytes(dib.AsSpan(16, 4), 3);     // BI_BITFIELDS

        BitConverter.TryWriteBytes(dib.AsSpan(40, 4), 0x000000FFu); // rMask
        BitConverter.TryWriteBytes(dib.AsSpan(44, 4), 0x0000FF00u); // gMask
        BitConverter.TryWriteBytes(dib.AsSpan(48, 4), 0x00FF0000u); // bMask

        // Pixel: R=200, G=100, B=50, unused=0
        uint pixel = 200u | (100u << 8) | (50u << 16);
        BitConverter.TryWriteBytes(dib.AsSpan(52, 4), pixel);

        using var bmp = PlatformService.DibToSKBitmap(dib);
        Assert.NotNull(bmp);
        Assert.Equal(SKAlphaType.Unpremul, bmp!.AlphaType);
        var c = bmp.GetPixel(0, 0);
        Assert.Equal(200, c.Red);
        Assert.Equal(100, c.Green);
        Assert.Equal(50, c.Blue);
        Assert.Equal(255, c.Alpha);
    }

    // ═══════════════════════════════════════════════════════════════
    // CORE-08: Path segment validation & preserving subdirectories on flatten
    // ═══════════════════════════════════════════════════════════════

    [Theory]
    [InlineData("eng-spa", true)]
    [InlineData("es_ES-davefx-medium", true)]
    [InlineData("", false)]
    [InlineData(".", false)]
    [InlineData("..", false)]
    [InlineData("../escape", false)]
    [InlineData("a/b", false)]
    [InlineData(@"a\b", false)]
    [InlineData("c:bad", false)]
    public void PluginDownloadService_IsSafePathSegment_ValidatesProperly(string segment, bool expected)
    {
        Assert.Equal(expected, PluginDownloadService.IsSafePathSegment(segment));
    }

    [Fact]
    public void PluginDownloadService_FlattenSingleNestedDictionaryFolder_PreservesSubdirectories()
    {
        string dest = Path.Combine(_tempDir, "dict_flat");
        string nested = Path.Combine(dest, "inner");
        string resDir = Path.Combine(nested, "res");
        Directory.CreateDirectory(resDir);
        File.WriteAllText(Path.Combine(nested, "sample.ifo"), "ifo");
        File.WriteAllText(Path.Combine(resDir, "image.png"), "png");

        PluginDownloadService.FlattenSingleNestedDictionaryFolder(dest);

        Assert.True(File.Exists(Path.Combine(dest, "sample.ifo")));
        Assert.True(File.Exists(Path.Combine(dest, "res", "image.png")));
        Assert.False(Directory.Exists(nested));
    }

    [Theory]
    [InlineData("https://example.com/a.zip")]
    [InlineData("HTTPS://example.com/a.zip")]
    public void PluginDownloadService_RequireHttps_AcceptsHttps(string url)
    {
        Assert.Equal(url, PluginDownloadService.RequireHttps(url));
    }

    [Theory]
    [InlineData("http://example.com/a.zip")]
    [InlineData("ftp://example.com/a.zip")]
    [InlineData("file:///c:/a.zip")]
    [InlineData("no-absoluto")]
    public void PluginDownloadService_RequireHttps_RejectsNonHttps(string url)
    {
        Assert.Throws<InvalidOperationException>(() => PluginDownloadService.RequireHttps(url));
    }

    [Fact]
    public async Task PluginDownloadService_DownloadPiperVoice_RejectsOutOfCatalogId()
    {
        // SEC-04: voces fuera del catálogo (sin SHA-256) se rechazan antes de descargar.
        await Assert.ThrowsAsync<ArgumentException>(() =>
            PluginDownloadService.DownloadPiperVoiceAsync(
                "es_ES-noexiste-xhigh", _tempDir, ensureEspeak: false, status: null, CancellationToken.None));
    }

    // ═══════════════════════════════════════════════════════════════
    // CORE-09: ShortcutService multi-conflict & safe transactional swap
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void ShortcutService_FindConflictsAndSafeSwap_WorkAtomically()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "shortcuts_med.db"));
        var repo = new ShortcutRepository(db);
        var svc = new ShortcutService(repo);

        // Assign the same key (F9) to two disjoint scopes: ComicReader and Explorer
        var keyF9 = new ShortcutBinding(Key.F9);
        svc.SetBinding(ShortcutAction.ToggleOcr, 0, keyF9);
        svc.SetBinding(ShortcutAction.ExplorerRefresh, 0, keyF9);

        // A Global action targeting F9 must report BOTH conflicts
        var conflicts = svc.FindConflicts(ShortcutAction.ToggleFullscreen, 0, keyF9);
        Assert.Equal(2, conflicts.Count);
        Assert.Contains(conflicts, c => c.Action == ShortcutAction.ToggleOcr);
        Assert.Contains(conflicts, c => c.Action == ShortcutAction.ExplorerRefresh);

        // Replacing both atomically clears both and sets Global action
        svc.ReplaceConflicts(ShortcutAction.ToggleFullscreen, 0, keyF9, conflicts);
        Assert.Equal(keyF9, svc.GetBinding(ShortcutAction.ToggleFullscreen, 0));
        Assert.True(svc.GetBinding(ShortcutAction.ToggleOcr, 0).IsEmpty);
        Assert.True(svc.GetBinding(ShortcutAction.ExplorerRefresh, 0).IsEmpty);

        // Verify TrySwapConflict rejects swap that would collide in the opposite scope
        var keyF8 = new ShortcutBinding(Key.F8);
        var keyF7 = new ShortcutBinding(Key.F7);
        svc.SetBinding(ShortcutAction.ToggleOcr, 0, keyF8);       // ComicReader
        svc.SetBinding(ShortcutAction.ExplorerRefresh, 0, keyF8); // Explorer (same key, disjoint scope)
        svc.SetBinding(ShortcutAction.Magnifier, 0, keyF7);       // ComicReader

        // Try swapping ToggleFullscreen (Global, currently F9) -> ExplorerRefresh (Explorer, currently F8):
        // Putting F9 into Explorer is safe, but putting F8 into Global would conflict with ToggleOcr (ComicReader)!
        var conflictForSwap = new ShortcutConflict(ShortcutAction.ExplorerRefresh, 0, "shortcut.explorerRefresh");
        Assert.False(svc.CanSwapConflict(ShortcutAction.ToggleFullscreen, 0, conflictForSwap));
        Assert.False(svc.TrySwapConflict(ShortcutAction.ToggleFullscreen, 0, keyF8, conflictForSwap));
        // Unchanged after rejected swap
        Assert.Equal(keyF9, svc.GetBinding(ShortcutAction.ToggleFullscreen, 0));
        Assert.Equal(keyF8, svc.GetBinding(ShortcutAction.ExplorerRefresh, 0));
    }

    // ═══════════════════════════════════════════════════════════════
    // CORE-10: LogService async queue, Flush, rotation & DeleteLog
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void LogService_WritesAsyncFlushesRotatesAndDeletesBothFiles()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "log_med.db"));
        var settingsRepo = new SettingsRepository(db);
        string logPath = Path.Combine(_tempDir, "app.log");
        var settings = new AppSettings { LogFilePath = logPath };

        using (var log = new LogService(settings, settingsRepo) { MaxLogFileBytes = 200 })
        {
            log.Info("Test", new string('A', 220));
            log.Info("Test", "SecondEntryAfterRotation");
            log.Flush();

            Assert.True(File.Exists(logPath));
            Assert.True(File.Exists(logPath + ".1"));
            Assert.Contains("SecondEntryAfterRotation", File.ReadAllText(logPath));

            log.DeleteLog();
            Assert.False(File.Exists(logPath));
            Assert.False(File.Exists(logPath + ".1"));
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // DATA-05: LibraryBackupService duplicate prevention & consistent snapshot
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void LibraryBackupService_ImportWithDuplicatePaths_MergesTagsWithoutDuplicatingAnnotations()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "backup_med.db"));
        var backupSvc = new LibraryBackupService(db, new LibraryRepository(db), new ImageProcessingService(), null);

        string fp = Path.Combine(_tempDir, "book.epub");
        var backup = new LibraryBackupData
        {
            Items =
            [
                new LibraryBackupItem
                {
                    FilePath = fp,
                    TotalPages = 10,
                    Tags = ["SciFi"],
                    EbookBookmarks = [new LibraryBackupEbookBookmark { ChapterIndex = 1, PageInChapter = 0, Title = "BM1" }]
                },
                new LibraryBackupItem
                {
                    FilePath = fp.ToUpperInvariant(),
                    TotalPages = 10,
                    Tags = ["Classic"],
                    EbookBookmarks = [new LibraryBackupEbookBookmark { ChapterIndex = 1, PageInChapter = 0, Title = "BM1" }]
                }
            ]
        };

        // On Windows, case-variant duplicates should be deduplicated on import (replace=false and replace=true)
        var stats = backupSvc.Import(backup, replace: false);
        int expectedAdded = OperatingSystem.IsWindows() ? 1 : 2;
        Assert.Equal(expectedAdded, stats.Added);

        var exported = backupSvc.BuildBackupData();
        Assert.Equal(expectedAdded, exported.Items.Count);
        if (OperatingSystem.IsWindows())
        {
            Assert.Single(exported.Items[0].EbookBookmarks);
            Assert.Contains("SciFi", exported.Items[0].Tags);
            Assert.Contains("Classic", exported.Items[0].Tags);
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // DATA-06: Missing indexes & ExplorerCovers LRU pruning
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void AppDatabase_CreatesExpectedIndexes_AndExplorerRepositoryPrunesLru()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "idx_med.db"));
        var indexes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var conn = db.CreateConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'index';";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                indexes.Add(r.GetString(0));
        }

        Assert.Contains("IX_EbookBookmarks_FilePath", indexes);
        Assert.Contains("IX_ComicBookmarks_FilePath", indexes);
        Assert.Contains("IX_EbookHighlights_FilePath", indexes);
        Assert.Contains("IX_Library_CollectionId", indexes);
        Assert.Contains("IX_LibraryCollections_ParentCollectionId", indexes);
        Assert.Contains("IX_LibraryItemTags_TagId", indexes);
        Assert.Contains("IX_ExplorerCovers_UpdatedUtc", indexes);

        var expRepo = new ExplorerRepository(db) { MaxCachedCovers = 3, PruneBatchInterval = 1 };
        for (int i = 0; i < 6; i++)
        {
            expRepo.UpsertCover($"C:\\dir\\file_{i}.cbz", "C:\\dir", 100, i, [1, 2, 3]);
            Thread.Sleep(5);
        }

        for (int i = 0; i < 3; i++)
            Assert.Null(expRepo.GetCover($"C:\\dir\\file_{i}.cbz", 100, i));
        for (int i = 3; i < 6; i++)
            Assert.NotNull(expRepo.GetCover($"C:\\dir\\file_{i}.cbz", 100, i));
    }

    // ═══════════════════════════════════════════════════════════════
    // DATA-07: GetSubtreeIds cycle safety & atomic RemoveMany
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void LibraryRepository_GetSubtreeIdsHandlesCycles_AndRemoveManyDeletesAll()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "lib_repo_med.db"));
        var repo = new LibraryRepository(db);

        var a = repo.CreateCollection("A", null);
        var b = repo.CreateCollection("B", a.Id);

        // Force a cycle A -> B -> A directly in SQLite
        using (var conn = db.CreateConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "UPDATE LibraryCollections SET ParentCollectionId = $b WHERE Id = $a;";
            cmd.Parameters.AddWithValue("$b", b.Id);
            cmd.Parameters.AddWithValue("$a", a.Id);
            cmd.ExecuteNonQuery();
        }

        var subtree = repo.GetSubtreeIdsForTest(a.Id);
        Assert.Equal(2, subtree.Count);
        Assert.Contains(a.Id, subtree);
        Assert.Contains(b.Id, subtree);

        string p1 = Path.Combine(_tempDir, "one.cbz");
        string p2 = Path.Combine(_tempDir, "two.cbz");
        repo.TouchOpened(p1, 10, new ComicImageSettings(), null);
        repo.TouchOpened(p2, 12, new ComicImageSettings(), null);
        Assert.Equal(2, repo.GetAll().Count);

        repo.RemoveMany([p1, p2]);
        Assert.Empty(repo.GetAll());
    }

    // ═══════════════════════════════════════════════════════════════
    // LIB-07, LIB-08, LIB-09: Location path order, Dispose & lazy collection covers
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void LibraryViewModel_LocationPathOrder_LazyCovers_AndDispose()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "lib_vm_med.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        using var log = new LogService(settings, settingsRepo);

        var parent = libRepo.CreateCollection("Manga", null);
        var child = libRepo.CreateCollection("Shonen", parent.Id);
        var grandChild = libRepo.CreateCollection("OnePiece", child.Id);
        string fp = Path.Combine(_tempDir, "vol1.cbz");
        libRepo.TouchOpened(fp, 20, new ComicImageSettings(), null);
        libRepo.SetItemCollection(fp, parent.Id);
        libRepo.UpdateCoverIfMissing(fp, CreateTinyPngBytes());

        var vm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, log);
        vm.Refresh();

        // LIB-07: top-down order
        string path = vm.GetCollectionLocationPath(grandChild);
        Assert.Equal($"{loc["library.rootPathLabel"]} / Manga / Shonen", path);

        // LIB-09: collection card does not eagerly decode covers on RebuildDisplayItems
        var parentCard = Assert.IsType<LibraryCollectionCardViewModel>(Assert.Single(vm.DisplayItems));
        Assert.False(parentCard.HasStartedCoverLoad);

        // LIB-09: delete dialog uses precomputed counts cleanly
        vm.RequestDeleteCollections([parent.Id]);
        Assert.True(vm.IsDeleteCollectionDialogOpen);
        vm.CancelDeleteCollectionCommand.Execute(null);

        // LIB-08: Dispose clears items and releases state
        vm.Dispose();
        Assert.Empty(vm.DisplayItems);
    }

    private static byte[] CreateTinyPngBytes()
    {
        using var bmp = new SKBitmap(16, 24);
        bmp.Erase(SKColors.CornflowerBlue);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }
}
