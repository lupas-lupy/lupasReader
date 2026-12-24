using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Ocr;
using LupasReader.Services.Sources;
using LupasReader.Services.Translation;
using LupasReader.ViewModels;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class CoreAndDataHighFixesTests : IDisposable
{
    private readonly string _tempDir;

    public CoreAndDataHighFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_CoreDataHigh_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore transient file locks on Windows.
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // CORE-03: Clipboard image file normalization to PNG
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public async Task PlatformService_ReadImageFileAsPngAsync_NormalizesJpegAndRejectsInvalidFiles()
    {
        var jpegPath = Path.Combine(_tempDir, "sample.JPG");
        using (var bmp = new SKBitmap(24, 18, SKColorType.Bgra8888, SKAlphaType.Premul))
        {
            bmp.Erase(SKColors.CornflowerBlue);
            using var img = SKImage.FromBitmap(bmp);
            using var encoded = img.Encode(SKEncodedImageFormat.Jpeg, 90);
            File.WriteAllBytes(jpegPath, encoded.ToArray());
        }

        byte[]? pngBytes = await PlatformService.ReadImageFileAsPngAsync(jpegPath);
        Assert.NotNull(pngBytes);
        Assert.True(pngBytes.Length > 8);
        // PNG signature: 89 50 4E 47 0D 0A 1A 0A
        Assert.Equal([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], pngBytes[..8]);
        using (var decoded = SKBitmap.Decode(pngBytes))
        {
            Assert.NotNull(decoded);
            Assert.Equal(24, decoded.Width);
            Assert.Equal(18, decoded.Height);
        }

        var missing = Path.Combine(_tempDir, "missing.png");
        Assert.Null(await PlatformService.ReadImageFileAsPngAsync(missing));

        var corrupt = Path.Combine(_tempDir, "corrupt.png");
        File.WriteAllBytes(corrupt, [1, 2, 3, 4, 5]);
        Assert.Null(await PlatformService.ReadImageFileAsPngAsync(corrupt));
    }

    // ═══════════════════════════════════════════════════════════════
    // CORE-04: Shutdown disposes open tabs and ServiceProvider
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void App_DisposeShutdownResources_SavesDisposesTabsAndSingletonsIdempotently()
    {
        var events = new List<string>();
        var sc = new ServiceCollection();
        App.ConfigureServices(sc);

        var tempDb = new AppDatabase(Path.Combine(_tempDir, "shutdown.db"));
        sc.AddSingleton(_ => tempDb);
        sc.AddSingleton<ITtsService>(_ => new TrackingTtsService(events));
        sc.AddSingleton<ITranslationService>(_ => new TrackingTranslationService(events));
        var sp = sc.BuildServiceProvider();

        // Force resolution of singletons we expect shutdown to dispose.
        _ = sp.GetRequiredService<ITtsService>();
        _ = sp.GetRequiredService<ITranslationService>();
        _ = sp.GetRequiredService<HybridOcrService>();
        var mwvm = sp.GetRequiredService<MainWindowViewModel>();
        var imgProc = sp.GetRequiredService<ImageProcessingService>();
        var libRepo = sp.GetRequiredService<LibraryRepository>();
        var thumbRepo = sp.GetRequiredService<ThumbnailCacheRepository>();
        var settings = sp.GetRequiredService<AppSettings>();
        var loc = sp.GetRequiredService<LocalizationService>();

        var source = new TrackingComicSource(events);
        var readerVm = new ReaderViewModel(
            source,
            imgProc,
            libRepo,
            thumbRepo,
            settings,
            loc,
            new ComicImageSettings(),
            initialPage: 0,
            onSessionChanged: () => { },
            ocrService: new NoOpOcrService(),
            ttsService: new NullTtsService(),
            isNotInLibrary: true);

        var tab = new TabViewModel(loc) { Reader = readerVm, IsReaderMode = true };
        mwvm.Tabs.Add(tab);
        mwvm.ActiveTab = tab;

        App.DisposeShutdownResources(sp, mwvm, singleInstance: null);
        // Second call must be safe and idempotent.
        App.DisposeShutdownResources(sp, mwvm, singleInstance: null);

        Assert.Empty(mwvm.Tabs);
        Assert.Null(mwvm.ActiveTab);
        Assert.Equal(1, source.DisposeCount);
        Assert.Contains("source.Dispose", events);
        Assert.Contains("tts.Dispose", events);
        Assert.Contains("translation.Dispose", events);
        Assert.True(events.IndexOf("source.Dispose") < events.IndexOf("tts.Dispose"));
        Assert.True(events.IndexOf("source.Dispose") < events.IndexOf("translation.Dispose"));
    }

    // ═══════════════════════════════════════════════════════════════
    // DATA-01: Default cache mode, shared SyncRoot & no startup VACUUM
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public async Task AppDatabase_UsesDefaultCacheAndCoordinatesConcurrentAccess()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "concurrency.db"));
        var connBuilder = new SqliteConnectionStringBuilder(db.ConnectionString);
        Assert.Equal(SqliteCacheMode.Default, connBuilder.Cache);

        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var annRepo = new EbookAnnotationRepository(db);
        var backup = new LibraryBackupService(db, libRepo, new ImageProcessingService(), null);

        var tasks = new List<Task>();
        for (int i = 0; i < 6; i++)
        {
            int worker = i;
            tasks.Add(Task.Run(() =>
            {
                for (int j = 0; j < 15; j++)
                {
                    var path = Path.Combine(_tempDir, $"comic_{worker}_{j}.cbz");
                    libRepo.TouchOpened(path, 20, new ComicImageSettings());
                    libRepo.UpdateProgress(path, j % 20, 20);
                    thumbRepo.SaveThumbnail(path, 0, [1, 2, 3, 4]);
                    annRepo.AddComicBookmark(path, 1, $"BM {j}");
                    if (j % 5 == 0)
                        _ = backup.BuildBackupData();
                }
            }));
        }

        tasks.Add(Task.Run(() =>
        {
            db.CompactDatabase();
            _ = thumbRepo.PurgeOrphansNotInLibrary();
        }));

        await Task.WhenAll(tasks);

        // Orphan purge works with default vacuum=false.
        thumbRepo.SaveThumbnail(Path.Combine(_tempDir, "orphan.cbz"), 0, [9, 9, 9]);
        Assert.Equal(1, thumbRepo.PurgeOrphansNotInLibrary());
        Assert.Null(thumbRepo.GetThumbnail(Path.Combine(_tempDir, "orphan.cbz"), 0));
    }

    // ═══════════════════════════════════════════════════════════════
    // DATA-02: Case-insensitive collation & index plans on Windows
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void Repositories_AlignPathCollationAndUseIndexesOnWindows()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var db = new AppDatabase(Path.Combine(_tempDir, "collation.db"));
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var annRepo = new EbookAnnotationRepository(db);

        string canonical = @"C:\Comics\MySeries\Issue01.cbz";
        string differentCase = @"c:\comics\myseries\issue01.cbz";

        libRepo.TouchOpened(canonical, 30, new ComicImageSettings());
        libRepo.TouchOpened(differentCase, 35, new ComicImageSettings());
        libRepo.UpdateProgress(differentCase, 12, 35);
        libRepo.UpdateCoverIfMissing(differentCase, [0xFF, 0xD8, 1, 2]);
        libRepo.UpdateCover(differentCase.ToUpperInvariant(), [0xFF, 0xD8, 3, 4]);

        var all = libRepo.GetAll();
        var single = Assert.Single(all);
        Assert.Equal(canonical, single.FilePath);
        Assert.Equal(12, single.CurrentPage);
        Assert.Equal(35, single.TotalPages);
        Assert.Equal([0xFF, 0xD8, 3, 4], libRepo.GetCoverBytes(differentCase));

        thumbRepo.SaveThumbnail(differentCase, 0, [10, 20, 30]);
        Assert.Equal([10, 20, 30], thumbRepo.GetThumbnail(canonical, 0));
        Assert.Equal(0, thumbRepo.PurgeOrphansNotInLibrary());
        Assert.Equal([10, 20, 30], thumbRepo.GetThumbnail(canonical, 0));

        var eb = annRepo.AddBookmark(differentCase, 1, 2, "Ch 1");
        var hl = annRepo.AddHighlight(differentCase, 1, 0, 0, 5, "#FFFF00", "hello", "note");
        var cb = annRepo.AddComicBookmark(differentCase, 5, "Page 6");
        Assert.Equal(canonical, eb.FilePath);
        Assert.Equal(canonical, hl.FilePath);
        Assert.Equal(canonical, cb.FilePath);
        Assert.Single(annRepo.GetBookmarks(canonical));
        Assert.Single(annRepo.GetHighlights(canonical));
        Assert.Single(annRepo.GetComicBookmarks(canonical));

        // Verify EXPLAIN QUERY PLAN uses indexes (no full table SCAN) for COLLATE NOCASE queries.
        using (var conn = db.CreateConnection())
        {
            string[] queries =
            [
                "SELECT FilePath FROM Library WHERE FilePath = 'x' COLLATE NOCASE;",
                "SELECT ThumbBlob FROM ThumbnailCache WHERE FilePath = 'x' COLLATE NOCASE AND PageIndex = 0;",
                "SELECT Id FROM EbookBookmarks WHERE FilePath = 'x' COLLATE NOCASE;",
                "SELECT Id FROM ComicBookmarks WHERE FilePath = 'x' COLLATE NOCASE;",
                "SELECT Id FROM EbookHighlights WHERE FilePath = 'x' COLLATE NOCASE;"
            ];

            foreach (var sql in queries)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "EXPLAIN QUERY PLAN " + sql;
                var details = new List<string>();
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    details.Add(reader.GetString(3));

                string plan = string.Join(" | ", details);
                Assert.True(
                    plan.Contains("USING INDEX", StringComparison.OrdinalIgnoreCase) ||
                    plan.Contains("USING COVERING INDEX", StringComparison.OrdinalIgnoreCase),
                    $"Expected index seek for '{sql}', got: {plan}");
                Assert.DoesNotContain("SCAN ", plan, StringComparison.OrdinalIgnoreCase);
            }
        }

        libRepo.Remove(differentCase);
        Assert.Empty(libRepo.GetAll());
        Assert.Null(thumbRepo.GetThumbnail(canonical, 0));
        Assert.Empty(annRepo.GetBookmarks(canonical));
        Assert.Empty(annRepo.GetHighlights(canonical));
        Assert.Empty(annRepo.GetComicBookmarks(canonical));
    }

    // ═══════════════════════════════════════════════════════════════
    // DATA-03: Strict backup validation & null sanitization
    // ═══════════════════════════════════════════════════════════════

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"Version": 1, "Items": []}""")]
    [InlineData("""{"Version": 1, "Collections": []}""")]
    [InlineData("""{"Version": 0, "Collections": [], "Items": []}""")]
    [InlineData("""{"Version": -1, "Collections": [], "Items": []}""")]
    [InlineData("""{"Version": 99, "Collections": [], "Items": []}""")]
    [InlineData("""{"Version": 1, "Collections": null, "Items": []}""")]
    [InlineData("""{"Version": 1, "Collections": [], "Items": null}""")]
    [InlineData("""[]""")]
    public void LibraryBackupService_ReadBackup_RejectsInvalidPayloads(string json)
    {
        var db = new AppDatabase(Path.Combine(_tempDir, $"backup_invalid_{Guid.NewGuid():N}.db"));
        var libRepo = new LibraryRepository(db);
        var backup = new LibraryBackupService(db, libRepo, new ImageProcessingService(), null);

        var path = Path.Combine(_tempDir, $"invalid_{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);

        Assert.Null(backup.ReadBackup(path));
    }

    [Fact]
    public void LibraryBackupService_ReadBackupAndImport_SanitizesNullsAndBlankEntries()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "backup_sanitize.db"));
        var libRepo = new LibraryRepository(db);
        var backup = new LibraryBackupService(db, libRepo, new ImageProcessingService(), null);

        var path = Path.Combine(_tempDir, "dirty_backup.json");
        File.WriteAllText(path, """
            {
              "Version": 1,
              "Collections": [
                null,
                { "Id": 1, "ParentId": null, "Name": "   " },
                { "Id": 2, "ParentId": null, "Name": "ValidCol" }
              ],
              "Items": [
                null,
                { "FilePath": "   " },
                {
                  "FilePath": "C:\\Books\\Valid.epub",
                  "CollectionId": 2,
                  "Tags": [null, "  ", "SciFi"],
                  "ComicBookmarks": [null],
                  "EbookBookmarks": [null, { "ChapterIndex": 1, "PageInChapter": 0, "Title": "Start" }],
                  "Highlights": [null]
                }
              ]
            }
            """);

        var data = backup.ReadBackup(path);
        Assert.NotNull(data);
        Assert.Single(data.Collections);
        Assert.Equal("ValidCol", data.Collections[0].Name);
        Assert.Single(data.Items);

        var stats = backup.Import(data, replace: true);
        Assert.Equal(1, stats.Added);
        Assert.Single(libRepo.GetAllCollections());
        var item = Assert.Single(libRepo.GetAll());
        Assert.Equal(["SciFi"], item.Tags);
    }

    // ═══════════════════════════════════════════════════════════════
    // DATA-04: Collision-safe reparenting in DeleteCollection
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void LibraryRepository_DeleteCollection_ResolvesSubcollectionNameCollisions()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "delete_collision.db"));
        var repo = new LibraryRepository(db);

        // Root siblings: "Action", "Action (2)", "Manga", "Parent"
        _ = repo.CreateCollection("Action");
        _ = repo.CreateCollection("Action (2)");
        _ = repo.CreateCollection("Manga");
        var parent = repo.CreateCollection("Parent");

        // Subcollections under "Parent" that collide with root siblings or deleted parent itself.
        var childAction = repo.CreateCollection("Action", parent.Id);
        var childManga = repo.CreateCollection("manga", parent.Id);
        var childSameAsParent = repo.CreateCollection("Parent", parent.Id);

        // Deleting a non-existent id is a safe no-op.
        repo.DeleteCollection(999999);

        repo.DeleteCollection(parent.Id);

        var collections = repo.GetAllCollections();
        Assert.Equal(6, collections.Count);
        Assert.All(collections, c => Assert.Null(c.ParentCollectionId));
        Assert.Equal("Action (3)", collections.Single(c => c.Id == childAction.Id).Name);
        Assert.Equal("manga (2)", collections.Single(c => c.Id == childManga.Id).Name);
        Assert.Equal("Parent", collections.Single(c => c.Id == childSameAsParent.Id).Name);
    }

    // ═══════════════════════════════════════════════════════════════
    // Test helpers
    // ═══════════════════════════════════════════════════════════════

    private sealed class TrackingComicSource(List<string> events) : IComicSource
    {
        public int DisposeCount { get; private set; }
        public string FilePath => "tracking.cbz";
        public IReadOnlyList<ComicPage> Pages { get; } = [new ComicPage(0, "001.png", "001.png", "", "001.png")];
        public IReadOnlyList<ChapterInfo> Chapters { get; } = [];
        public ComicMetadata? Metadata => null;
        public bool IsSolidStream => false;
        public Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default) => Task.FromResult<byte[]?>(null);
        public Task<SKBitmap?> DecodePageAsync(int index, CancellationToken ct = default) => Task.FromResult<SKBitmap?>(null);
        public Task<ImageMetadataInfo?> GetPageInfoAsync(int index, CancellationToken ct = default) => Task.FromResult<ImageMetadataInfo?>(null);

        public void Dispose()
        {
            DisposeCount++;
            events.Add("source.Dispose");
        }
    }

    private sealed class TrackingTtsService(List<string> events) : ITtsService
    {
        public bool IsSupported => false;
        public event EventHandler? SpeakCompleted { add { } remove { } }
        public IReadOnlyList<TtsVoiceChoice> GetVoices() => [];
        public IReadOnlyList<TtsAudioOutputChoice> GetAudioOutputs() => [];
        public void Speak(string text, string? voiceName, int rate, int volume, int pitchPercent, string? audioOutputId = null) { }
        public void Pause() { }
        public void Resume() { }
        public void Stop() { }
        public void Dispose() => events.Add("tts.Dispose");
    }

    private sealed class TrackingTranslationService(List<string> events) : ITranslationService
    {
        public Task<string> TranslateAsync(
            TranslationRequest request,
            IProgress<TranslationProgress>? progress = null,
            CancellationToken ct = default) => Task.FromResult("");

        public void UnloadCurrentModel() { }
        public void Dispose() => events.Add("translation.Dispose");
    }

    private sealed class NoOpOcrService : IOcrService
    {
        public bool IsSupported => false;
        public IReadOnlyList<OcrLanguageOption> GetAvailableLanguages(string systemLanguageLabel) => [];
        public Task<OcrRecognitionResult> RecognizeAsync(SKBitmap bitmap, string? languageTag, CancellationToken ct = default)
            => Task.FromResult(new OcrRecognitionResult(false, ""));
    }
}
