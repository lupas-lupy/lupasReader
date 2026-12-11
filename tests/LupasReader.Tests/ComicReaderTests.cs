using System.IO.Compression;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Sources;
using LupasReader.ViewModels;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class ComicReaderTests : IDisposable
{
    private readonly string _tempDir;

    public ComicReaderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "lupas_tests_" + Guid.NewGuid().ToString("N"));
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

    private static byte[] CreateTestPngBytes(int width, int height, SKColor fill, bool whiteBorder = false)
    {
        using var bmp = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(whiteBorder ? SKColors.White : fill);
        if (whiteBorder && width > 20 && height > 20)
        {
            using var paint = new SKPaint { Color = fill };
            canvas.DrawRect(5, 5, width - 10, height - 10, paint);
        }
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private string CreateSampleCbz(string name = "sample.cbz")
    {
        var path = Path.Combine(_tempDir, name);
        using var fs = new FileStream(path, FileMode.Create);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        var entries = new (string Path, byte[] Bytes)[]
        {
            ("cap1/page10.png", CreateTestPngBytes(40, 60, new SKColor(20, 100, 200))),
            ("cap1/page2.png", CreateTestPngBytes(40, 60, new SKColor(200, 50, 50))),
            ("cover.png", CreateTestPngBytes(50, 70, new SKColor(30, 180, 90))),
            ("cap2/spread.png", CreateTestPngBytes(160, 80, new SKColor(120, 120, 120)))
        };

        foreach (var (entryPath, bytes) in entries)
        {
            var e = zip.CreateEntry(entryPath);
            using var es = e.Open();
            es.Write(bytes);
        }

        return path;
    }

    [Fact]
    public void NaturalSortComparer_OrdersNumbersNaturally()
    {
        var items = new[] { "page10.jpg", "page2.jpg", "page1.jpg", "Page02.jpg" };
        var sorted = items.OrderBy(x => x, NaturalSortComparer.Instance).ToArray();

        Assert.Equal("page1.jpg", sorted[0]);
        Assert.Equal("page2.jpg", sorted[1]);
        Assert.Equal("Page02.jpg", sorted[2]);
        Assert.Equal("page10.jpg", sorted[3]);
    }

    [Fact]
    public async Task ZipComicSource_ReadsPagesOnDemandWithoutTempDir()
    {
        var cbzPath = CreateSampleCbz();
        using var source = ComicSourceFactory.Open(cbzPath);

        Assert.False(source.IsSolidStream);
        Assert.Equal(4, source.Pages.Count);
        Assert.Equal("cap1/page2.png", source.Pages[0].RelativePath);
        Assert.Equal("cap1/page10.png", source.Pages[1].RelativePath);
        Assert.Equal("cap2/spread.png", source.Pages[2].RelativePath);
        Assert.Equal("cover.png", source.Pages[3].RelativePath);

        Assert.Equal(3, source.Chapters.Count);

        var info = await source.GetPageInfoAsync(2);
        Assert.NotNull(info);
        Assert.Equal(160, info!.Width);
        Assert.Equal(80, info.Height);
        Assert.Equal("PNG", info.Format);

        using var bmp = await source.DecodePageAsync(0);
        Assert.NotNull(bmp);
        Assert.Equal(40, bmp!.Width);
        Assert.Equal(60, bmp.Height);
    }

    [Fact]
    public void ImageProcessing_AutoLevelsAndAutoCrop_Work()
    {
        var proc = new ImageProcessingService();
        var pngBytes = CreateTestPngBytes(40, 40, new SKColor(50, 80, 120), whiteBorder: true);
        using var src = SKBitmap.Decode(pngBytes)!;

        using var cropped = proc.ApplyAutoCrop(src);
        Assert.True(cropped.Width < src.Width);
        Assert.True(cropped.Height < src.Height);

        using var leveled = proc.ApplyAutoLevels(src);
        Assert.Equal(src.Width, leveled.Width);
        Assert.Equal(src.Height, leveled.Height);
    }

    [Theory]
    [InlineData("webp", 78)]
    [InlineData("png", 80)]
    public async Task CbzExportService_ExportsValidCbzMultithreaded(string format, int quality)
    {
        var cbzPath = CreateSampleCbz();
        var outPath = Path.Combine(_tempDir, $"exported_{format}.cbz");

        using var source = ComicSourceFactory.Open(cbzPath);
        var exportSvc = new CbzExportService(new ImageProcessingService());

        var opts = new ExportOptions
        {
            OutputPath = outPath,
            Format = format,
            Quality = quality,
            ScaleMode = "percent",
            ScaleValue = 50,
            Threads = 2,
            Filters = new ComicImageSettings
            {
                Brightness = 105,
                Contrast = 110,
                Sharp = 2,
                AutoLevels = true
            }
        };

        int lastReported = 0;
        var progress = new Progress<(int Current, int Total)>(p => lastReported = p.Current);

        await exportSvc.ExportAsync(source, opts, progress, CancellationToken.None);

        Assert.True(File.Exists(outPath));
        using var exported = ComicSourceFactory.Open(outPath);
        Assert.Equal(4, exported.Pages.Count);
        Assert.All(exported.Pages, p => Assert.EndsWith("." + format, p.Name, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DatabaseRepositories_PersistSettingsLibraryAndSession()
    {
        var dbPath = Path.Combine(_tempDir, "test.db");
        var db = new AppDatabase(dbPath);

        var settingsRepo = new SettingsRepository(db);
        var s = settingsRepo.Load();
        s.Theme = "light";
        s.MangaMode = true;
        s.PrecachePages = 50;
        settingsRepo.SaveAll(s);

        var loadedSettings = settingsRepo.Load();
        Assert.Equal("light", loadedSettings.Theme);
        Assert.True(loadedSettings.MangaMode);
        Assert.Equal(50, loadedSettings.PrecachePages);

        var libRepo = new LibraryRepository(db);
        libRepo.TouchOpened("C:\\comics\\test.cbz", 120, new ComicImageSettings { Brightness = 115 });
        libRepo.UpdateProgress("C:\\comics\\test.cbz", 42, 120);

        var entry = libRepo.GetByPath("C:\\comics\\test.cbz");
        Assert.NotNull(entry);
        Assert.Equal(42, entry!.CurrentPage);
        Assert.Equal(120, entry.TotalPages);
        Assert.Equal(115, entry.ImageSettings?.Brightness);

        var sessionRepo = new SessionRepository(db);
        sessionRepo.SaveTabs([new SessionTabEntry { OrderIndex = 0, FilePath = "C:\\comics\\test.cbz", CurrentPage = 42, IsActive = true }]);
        var tabs = sessionRepo.GetTabs();
        Assert.Single(tabs);
        Assert.Equal(42, tabs[0].CurrentPage);
        Assert.True(tabs[0].IsActive);
    }

    [Fact]
    public async Task RealSampleComic_Test3Cbz_OpensAndDecodesPages()
    {
        var test3Path = @"c:\Users\ivana\Downloads\Antigravity\Projects\lupasCBReaderEx\comics\test-3.cbz";
        if (!File.Exists(test3Path)) return;

        using var source = ComicSourceFactory.Open(test3Path);
        Assert.True(source.Pages.Count > 0);

        using var firstPage = await source.DecodePageAsync(0);
        Assert.NotNull(firstPage);
        Assert.True(firstPage!.Width > 0 && firstPage.Height > 0);

        var info = await source.GetPageInfoAsync(0);
        Assert.NotNull(info);
    }

    [Fact]
    public async Task PageCacheManager_SharedBitmapSurvivesEvictionAndDisposeWhileInUse()
    {
        var cbzPath = CreateSampleCbz();
        using var source = ComicSourceFactory.Open(cbzPath);
        var cache = new PageCacheManager(source, new ImageProcessingService());

        // Simular que el hilo de render tiene una referencia viva de la página 0
        var page0 = await cache.GetPageBitmapAsync(0, autoLevels: false, autoCrop: false);
        Assert.NotNull(page0);
        Assert.True(page0!.TryAddRef());

        // Saltar a la última página y disponer el cache inmediatamente
        var lastPage = await cache.GetPageBitmapAsync(source.Pages.Count - 1, autoLevels: false, autoCrop: false);
        Assert.NotNull(lastPage);
        cache.Dispose();

        // La referencia retenida por el compositor sigue siendo válida hasta hacer Release()
        Assert.NotNull(page0.Bitmap);
        Assert.False(page0.Bitmap!.IsNull);

        page0.Release();
        page0.Release();
        lastPage!.Release();
        Assert.Null(page0.Bitmap);
    }

    [Fact]
    public void LocalizationService_SwitchesLanguagesAndNotifiesLiveBindings()
    {
        var loc = new LocalizationService();
        var notified = new List<string?>();
        loc.PropertyChanged += (_, e) => notified.Add(e.PropertyName);

        loc.SetLanguage("es");
        Assert.Equal("Ajustes", loc["settings.title"]);

        notified.Clear();
        loc.SetLanguage("en");
        Assert.Equal("Settings", loc["settings.title"]);
        Assert.Contains("Item[]", notified);
        Assert.Contains("Item", notified);
    }

    [Fact]
    public async Task FolderComicSource_ReadsImagesAndComicInfoXml()
    {
        var folder = Path.Combine(_tempDir, "MyFolderComic");
        Directory.CreateDirectory(Path.Combine(folder, "ch1"));
        await File.WriteAllBytesAsync(Path.Combine(folder, "01.png"), CreateTestPngBytes(30, 40, new SKColor(10, 20, 30)));
        await File.WriteAllBytesAsync(Path.Combine(folder, "ch1", "02.png"), CreateTestPngBytes(30, 40, new SKColor(40, 50, 60)));
        await File.WriteAllTextAsync(Path.Combine(folder, "ComicInfo.xml"), """
            <ComicInfo>
              <Title>El Regreso</Title>
              <Series>Lupas Saga</Series>
              <Number>3</Number>
              <Writer>Ivan</Writer>
              <Year>2026</Year>
            </ComicInfo>
            """);

        using var source = ComicSourceFactory.Open(folder);
        Assert.Equal(2, source.Pages.Count);
        Assert.NotNull(source.Metadata);
        Assert.Equal("El Regreso", source.Metadata!.Title);
        Assert.Equal("Lupas Saga #3", source.Metadata.FormatSubtitle());
        Assert.Equal(2026, source.Metadata.Year);
    }

    [Fact]
    public void ThumbnailCache_PurgesOrphansAndDeletesWithLibraryEntry()
    {
        var dbPath = Path.Combine(_tempDir, "thumb_cache.db");
        var db = new AppDatabase(dbPath);
        var libRepo = new LibraryRepository(db);
        var cacheRepo = new ThumbnailCacheRepository(db);

        libRepo.TouchOpened("C:\\comics\\kept.cbz", 50, new ComicImageSettings());
        cacheRepo.SaveThumbnail("C:\\comics\\kept.cbz", 0, [1, 2, 3, 4]);
        cacheRepo.SaveThumbnail("C:\\comics\\orphan.cbz", 0, [5, 6, 7, 8]);

        int purged = cacheRepo.PurgeOrphansNotInLibrary();
        Assert.Equal(1, purged);
        Assert.NotNull(cacheRepo.GetThumbnail("C:\\comics\\kept.cbz", 0));
        Assert.Null(cacheRepo.GetThumbnail("C:\\comics\\orphan.cbz", 0));

        libRepo.Remove("C:\\comics\\kept.cbz");
        Assert.Null(cacheRepo.GetThumbnail("C:\\comics\\kept.cbz", 0));
        Assert.True(db.GetDatabaseSizeMb() > 0);
    }

    [Fact]
    public void FindSiblingComic_NavigatesNextAndPreviousInNaturalOrder()
    {
        var dir = Path.Combine(_tempDir, "series");
        Directory.CreateDirectory(dir);
        var c1 = Path.Combine(dir, "vol_1.cbz");
        var c2 = Path.Combine(dir, "vol_2.cbz");
        var c10 = Path.Combine(dir, "vol_10.cbz");
        File.WriteAllBytes(c1, []);
        File.WriteAllBytes(c2, []);
        File.WriteAllBytes(c10, []);

        Assert.Equal(c2, ComicSourceHelpers.FindSiblingComic(c1, 1));
        Assert.Equal(c10, ComicSourceHelpers.FindSiblingComic(c2, 1));
        Assert.Null(ComicSourceHelpers.FindSiblingComic(c10, 1));
        Assert.Equal(c2, ComicSourceHelpers.FindSiblingComic(c10, -1));
        Assert.Null(ComicSourceHelpers.FindSiblingComic(c1, -1));
    }

    [Fact]
    public void DatabaseCompact_ClearAll_And_EndOfComicAction_WorkCorrectly()
    {
        var dbPath = Path.Combine(_tempDir, "compact_test.db");
        var db = new AppDatabase(dbPath);
        var settingsRepo = new SettingsRepository(db);
        var cacheRepo = new ThumbnailCacheRepository(db);

        settingsRepo.Set(nameof(AppSettings.EndOfComicAction), EndOfComicBehavior.Auto);
        var loaded = settingsRepo.Load();
        Assert.Equal(EndOfComicBehavior.Auto, loaded.EndOfComicAction);

        cacheRepo.SaveThumbnail("C:\\comics\\a.cbz", 0, new byte[4096]);
        cacheRepo.SaveThumbnail("C:\\comics\\a.cbz", 1, new byte[4096]);
        int cleared = cacheRepo.ClearAll();
        Assert.Equal(2, cleared);
        Assert.Null(cacheRepo.GetThumbnail("C:\\comics\\a.cbz", 0));

        db.CompactDatabase();
        Assert.True(db.GetDatabaseSizeMb() >= 0);
    }

    [Fact]
    public void ThumbColumnSizing_DefaultsLimitsAdaptationAndPersistence_WorkCorrectly()
    {
        Assert.Equal(5, ViewModels.ReaderViewModel.GetDefaultThumbColumns(ThumbSizePreset.Small));
        Assert.Equal(3, ViewModels.ReaderViewModel.GetDefaultThumbColumns(ThumbSizePreset.Normal));
        Assert.Equal(2, ViewModels.ReaderViewModel.GetDefaultThumbColumns(ThumbSizePreset.Large));

        Assert.Equal(10, ViewModels.ReaderViewModel.GetMaxThumbColumns(ThumbSizePreset.Small));
        Assert.Equal(5, ViewModels.ReaderViewModel.GetMaxThumbColumns(ThumbSizePreset.Normal));
        Assert.Equal(3, ViewModels.ReaderViewModel.GetMaxThumbColumns(ThumbSizePreset.Large));

        // Normal: thumbW = 155, slot = 173. 2 full cols = 346 + 32 = 378.
        // Missing less than half thumb (155/2 = 77.5) => rounds up to 3 cols.
        double nearThreeCols = 32 + 2 * 173 + (173 - 60);
        Assert.Equal(3, ViewModels.ReaderViewModel.CalculateColumnsForPanelWidth(ThumbSizePreset.Normal, nearThreeCols));

        // Missing more than half thumb => stays at 2 cols.
        double nearTwoCols = 32 + 2 * 173 + 20;
        Assert.Equal(2, ViewModels.ReaderViewModel.CalculateColumnsForPanelWidth(ThumbSizePreset.Normal, nearTwoCols));

        // Never exceeds preset max or drops below 1
        Assert.Equal(3, ViewModels.ReaderViewModel.CalculateColumnsForPanelWidth(ThumbSizePreset.Large, 5000));
        Assert.Equal(1, ViewModels.ReaderViewModel.CalculateColumnsForPanelWidth(ThumbSizePreset.Large, 50));

        // Per-comic ThumbColumns persistence
        var db = new AppDatabase(Path.Combine(_tempDir, "thumb_cols.db"));
        var libRepo = new LibraryRepository(db);
        const string comicPath = @"C:\comics\custom_cols.cbz";
        var img = new ComicImageSettings { ThumbColumns = 4 };
        libRepo.TouchOpened(comicPath, 25, img);

        var saved = libRepo.GetByPath(comicPath);
        Assert.NotNull(saved?.ImageSettings);
        Assert.Equal(4, saved!.ImageSettings!.ThumbColumns);
    }

    [Fact]
    public void Epub_TextBook_ParsesTocHtmlPaginationAndSettings()
    {
        var epubPath = Path.Combine(_tempDir, "novel.epub");
        var pngBytes = CreateSamplePngBytes(20, 30);

        using (var fs = File.Create(epubPath))
        using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
        {
            WriteZipText(zip, "mimetype", "application/epub+zip");
            WriteZipText(zip, "META-INF/container.xml", """
                <?xml version="1.0" encoding="utf-8"?>
                <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                  <rootfiles>
                    <rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml" />
                  </rootfiles>
                </container>
                """);
            WriteZipText(zip, "OEBPS/content.opf", """
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://www.idpf.org/2007/opf" version="3.0">
                  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                    <dc:title>Novela de Prueba</dc:title>
                    <dc:creator>Autor Ejemplo</dc:creator>
                    <dc:date>2024-05-10</dc:date>
                  </metadata>
                  <manifest>
                    <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav" />
                    <item id="ch1" href="ch1.xhtml" media-type="application/xhtml+xml" />
                    <item id="ch2" href="ch2.xhtml" media-type="application/xhtml+xml" />
                    <item id="cov" href="images/cover.png" media-type="image/png" properties="cover-image" />
                  </manifest>
                  <spine>
                    <itemref idref="ch1" />
                    <itemref idref="ch2" />
                  </spine>
                </package>
                """);
            WriteZipText(zip, "OEBPS/nav.xhtml", """
                <?xml version="1.0" encoding="utf-8"?>
                <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops">
                  <body>
                    <nav epub:type="toc">
                      <ol>
                        <li><a href="ch1.xhtml">Capítulo 1: Inicio</a>
                          <ol><li><a href="ch2.xhtml">Capítulo 2: Desenlace</a></li></ol>
                        </li>
                      </ol>
                    </nav>
                  </body>
                </html>
                """);
            WriteZipText(zip, "OEBPS/ch1.xhtml", """
                <html xmlns="http://www.w3.org/1999/xhtml">
                  <body>
                    <h1>Capítulo 1</h1>
                    <p>Este es un texto <b>importante</b> y <i>cursiva</i> con suficiente contenido para detectarse como libro electrónico estándar.</p>
                    <p>Segundo párrafo de prueba con más texto narrativo para paginación.</p>
                  </body>
                </html>
                """);
            WriteZipText(zip, "OEBPS/ch2.xhtml", """
                <html xmlns="http://www.w3.org/1999/xhtml">
                  <body>
                    <h2>Capítulo 2</h2>
                    <blockquote>Una cita memorable del segundo capítulo.</blockquote>
                    <p>Fin de la historia con otro párrafo completo de lectura.</p>
                  </body>
                </html>
                """);
            var covEntry = zip.CreateEntry("OEBPS/images/cover.png");
            using var cs = covEntry.Open();
            cs.Write(pngBytes, 0, pngBytes.Length);
        }

        using var book = Services.Epub.EpubBook.Open(epubPath);
        Assert.False(book.IsComicLike);
        Assert.Equal("Novela de Prueba", book.Title);
        Assert.Equal("Autor Ejemplo", book.Metadata.Writer);
        Assert.Equal(2024, book.Metadata.Year);
        Assert.NotNull(book.CoverBytes);
        Assert.Equal(2, book.Chapters.Count);
        Assert.Single(book.Toc);
        Assert.Single(book.Toc[0].Children);
        Assert.Equal("Capítulo 1: Inicio", book.Toc[0].Title);
        Assert.Equal(1, book.Toc[0].Children[0].ChapterIndex);

        var blocks = Services.Epub.EpubHtmlParser.Parse(book.ReadChapterHtml(0), book.Chapters[0].Href);
        Assert.Equal(3, blocks.Count);
        Assert.Equal(Services.Epub.EpubBlockKind.Heading1, blocks[0].Kind);
        Assert.Contains(blocks[1].Inlines, s => s.Bold && s.Text.Contains("importante"));

        var pages = Services.Epub.EpubHtmlParser.PaginateBlocks(blocks, 250, 420, 18, 1.6);
        Assert.True(pages.Count >= 1);

        var db = new AppDatabase(Path.Combine(_tempDir, "epub_settings.db"));
        var settingsRepo = new SettingsRepository(db);
        settingsRepo.Set(nameof(AppSettings.EpubReadingMode), EpubReadingMode.Paginated);
        settingsRepo.Set(nameof(AppSettings.EpubTheme), EpubTheme.Sepia);
        settingsRepo.Set(nameof(AppSettings.EpubFontSize), 22.0);
        var loaded = settingsRepo.Load();
        Assert.Equal(EpubReadingMode.Paginated, loaded.EpubReadingMode);
        Assert.Equal(EpubTheme.Sepia, loaded.EpubTheme);
        Assert.Equal(22.0, loaded.EpubFontSize);
    }

    [Fact]
    public void Epub_Fonts_ParagraphSplitPagination_And_CustomThemeSettings_Work()
    {
        var emptyFontsDir = Path.Combine(_tempDir, "fonts_missing");
        var fonts = Services.Epub.EpubFontService.LoadFonts(emptyFontsDir);
        Assert.True(fonts.Count >= 3);
        Assert.Equal("preset:serif", fonts[0].Key);

        // Long paragraph should split across multiple pages to fill vertical height
        string longText = string.Join(" ", Enumerable.Repeat("palabra", 260));
        var longBlock = new Services.Epub.EpubContentBlock(
            Services.Epub.EpubBlockKind.Paragraph,
            [new Services.Epub.EpubInlineSpan(longText)]);

        var pages = Services.Epub.EpubHtmlParser.PaginateBlocks([longBlock], 260, 420, 18, 1.6);
        Assert.True(pages.Count >= 2);
        Assert.All(pages, p => Assert.NotEmpty(p));

        var db = new AppDatabase(Path.Combine(_tempDir, "epub_custom.db"));
        var repo = new SettingsRepository(db);
        repo.Set(nameof(AppSettings.EpubFontKey), "preset:mono");
        repo.Set(nameof(AppSettings.EpubJustify), true);
        repo.Set(nameof(AppSettings.EpubCustomBg), "#102030");
        repo.Set(nameof(AppSettings.EpubCustomFg), "#F0E0D0");
        repo.Set(nameof(AppSettings.EpubMaxWidth), 1680.0);
        repo.Set(nameof(AppSettings.EpubMarginTop), 40.0);
        repo.Set(nameof(AppSettings.EpubMarginBottom), 32.0);
        repo.Set(nameof(AppSettings.EpubMarginLeft), 60.0);
        repo.Set(nameof(AppSettings.EpubMarginRight), 52.0);

        var loaded = repo.Load();
        Assert.Equal("preset:mono", loaded.EpubFontKey);
        Assert.True(loaded.EpubJustify);
        Assert.Equal("#102030", loaded.EpubCustomBg);
        Assert.Equal("#F0E0D0", loaded.EpubCustomFg);
        Assert.Equal(1680.0, loaded.EpubMaxWidth);
        Assert.Equal(40.0, loaded.EpubMarginTop);
        Assert.Equal(32.0, loaded.EpubMarginBottom);
        Assert.Equal(60.0, loaded.EpubMarginLeft);
        Assert.Equal(52.0, loaded.EpubMarginRight);

        // Exact whole-page measurer prevents any page from exceeding usableHeight
        double maxUsable = 200;
        double FakeMeasurePage(IReadOnlyList<Services.Epub.EpubContentBlock> pageBlocks)
            => pageBlocks.Sum(b => b.Inlines.Sum(s => s.Text.Length) * 0.4) + Math.Max(0, pageBlocks.Count - 1) * 12;

        var exactPages = Services.Epub.EpubHtmlParser.PaginateBlocks([longBlock], maxUsable, 600, 18, 1.6, FakeMeasurePage);
        Assert.True(exactPages.Count >= 2);
        Assert.All(exactPages, p => Assert.True(FakeMeasurePage(p) <= maxUsable));
        Assert.True(exactPages[0][^1].ContinuesOnNextPage);
        Assert.False(exactPages[^1][^1].ContinuesOnNextPage);

        // SplitInlinesAtCharIndex preserves inline formatting across the split point
        var spans = new[]
        {
            new Services.Epub.EpubInlineSpan("Primera parte "),
            new Services.Epub.EpubInlineSpan("negrita y final", Bold: true)
        };
        var (headSpans, tailSpans) = Services.Epub.EpubHtmlParser.SplitInlinesAtCharIndex(spans, 22);
        Assert.Equal("Primera parte negrita", string.Concat(headSpans.Select(s => s.Text)));
        Assert.Equal("y final", string.Concat(tailSpans.Select(s => s.Text)));
        Assert.True(tailSpans[0].Bold);
    }

    [Fact]
    public void Epub_ComicLike_DetectsImageOnlyAndOpensInComicSource()
    {
        var epubPath = Path.Combine(_tempDir, "manga.epub");
        var img1 = CreateSamplePngBytes(40, 60);
        var img2 = CreateSamplePngBytes(40, 60);

        using (var fs = File.Create(epubPath))
        using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
        {
            WriteZipText(zip, "META-INF/container.xml", """
                <?xml version="1.0" encoding="utf-8"?>
                <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                  <rootfiles><rootfile full-path="content.opf" media-type="application/oebps-package+xml" /></rootfiles>
                </container>
                """);
            WriteZipText(zip, "content.opf", """
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://www.idpf.org/2007/opf" version="3.0">
                  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>Manga EPUB</dc:title></metadata>
                  <manifest>
                    <item id="p1" href="p1.xhtml" media-type="application/xhtml+xml" />
                    <item id="p2" href="p2.xhtml" media-type="application/xhtml+xml" />
                  </manifest>
                  <spine><itemref idref="p1" /><itemref idref="p2" /></spine>
                </package>
                """);
            WriteZipText(zip, "p1.xhtml", """<html xmlns="http://www.w3.org/1999/xhtml"><body><img src="img/001.png" alt="p1" /></body></html>""");
            WriteZipText(zip, "p2.xhtml", """<html xmlns="http://www.w3.org/1999/xhtml"><body><img src="img/002.png" alt="p2" /></body></html>""");

            var e1 = zip.CreateEntry("img/001.png");
            using (var s1 = e1.Open()) s1.Write(img1, 0, img1.Length);
            var e2 = zip.CreateEntry("img/002.png");
            using (var s2 = e2.Open()) s2.Write(img2, 0, img2.Length);
        }

        using var source = ComicSourceFactory.Open(epubPath);
        Assert.IsType<EpubComicSource>(source);
        Assert.Equal(2, source.Pages.Count);
    }

    [Fact]
    public void ComicSourceHelpers_RecognizesNewFormats()
    {
        Assert.True(ComicSourceHelpers.IsSupportedComicFile("vol1.cbt"));
        Assert.True(ComicSourceHelpers.IsSupportedComicFile("vol1.tar"));
        Assert.True(ComicSourceHelpers.IsSupportedComicFile("novel.fb2"));
        Assert.True(ComicSourceHelpers.IsSupportedComicFile("notes.md"));
        Assert.True(ComicSourceHelpers.IsSupportedComicFile("notes.markdown"));
        Assert.True(ComicSourceHelpers.IsSupportedComicFile("story.txt"));

        Assert.True(ComicSourceHelpers.IsEbookFile("book.epub"));
        Assert.True(ComicSourceHelpers.IsEbookFile("novel.fb2"));
        Assert.True(ComicSourceHelpers.IsEbookFile("novel.fb2.zip"));
        Assert.True(ComicSourceHelpers.IsEbookFile("notes.md"));
        Assert.True(ComicSourceHelpers.IsEbookFile("notes.markdown"));
        Assert.True(ComicSourceHelpers.IsEbookFile("story.txt"));
        Assert.False(ComicSourceHelpers.IsEbookFile("vol1.cbt"));
    }

    [Fact]
    public async Task TarComicSource_ReadsCbtPagesInNaturalOrder()
    {
        var cbtPath = Path.Combine(_tempDir, "sample.cbt");
        var img1 = CreateTestPngBytes(30, 40, new SKColor(10, 20, 30));
        var img2 = CreateTestPngBytes(30, 40, new SKColor(40, 50, 60));

        using (var fs = File.Create(cbtPath))
        using (var writer = SharpCompress.Writers.WriterFactory.OpenWriter(
            fs,
            SharpCompress.Common.ArchiveType.Tar,
            new SharpCompress.Writers.WriterOptions(SharpCompress.Common.CompressionType.None)))
        {
            using var ms10 = new MemoryStream(img2);
            writer.Write("p10.png", ms10, DateTime.UtcNow);
            using var ms2 = new MemoryStream(img1);
            writer.Write("p2.png", ms2, DateTime.UtcNow);
        }

        using var source = ComicSourceFactory.Open(cbtPath);
        Assert.IsType<TarComicSource>(source);
        Assert.Equal(2, source.Pages.Count);
        Assert.Equal("p2.png", source.Pages[0].Name);
        Assert.Equal("p10.png", source.Pages[1].Name);

        using var bmp = await source.DecodePageAsync(0);
        Assert.NotNull(bmp);
        Assert.Equal(30, bmp!.Width);
    }

    [Fact]
    public void Fb2Parser_ReadsFb2AndFb2Zip_WithMetadataCoverAndChapters()
    {
        var coverPng = CreateSamplePngBytes(40, 60);
        var coverB64 = Convert.ToBase64String(coverPng);

        string fb2Xml = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0" xmlns:l="http://www.w3.org/1999/xlink">
              <description>
                <title-info>
                  <author><first-name>Ana</first-name><last-name>López</last-name></author>
                  <book-title>Crónicas de Prueba</book-title>
                  <coverpage><image l:href="#cover.png" /></coverpage>
                </title-info>
                <publish-info>
                  <publisher>Lupas Press</publisher>
                  <year>2026</year>
                </publish-info>
              </description>
              <body>
                <section>
                  <title><p>Capítulo 1</p></title>
                  <p>Texto con <strong>negrita</strong> y <emphasis>cursiva</emphasis>.</p>
                  <empty-line />
                  <image l:href="#cover.png" />
                </section>
                <section>
                  <title><p>Capítulo 2</p></title>
                  <epigraph><p>Una cita breve.</p></epigraph>
                  <p>Segundo capítulo.</p>
                </section>
              </body>
              <binary id="cover.png" content-type="image/png">{coverB64}</binary>
            </FictionBook>
            """;

        var fb2Path = Path.Combine(_tempDir, "libro.fb2");
        File.WriteAllText(fb2Path, fb2Xml, new System.Text.UTF8Encoding(false));

        using (var book = EpubBook.OpenDocument(fb2Path))
        {
            Assert.Equal("Crónicas de Prueba", book.Title);
            Assert.Equal("Ana López", book.Metadata.Writer);
            Assert.Equal("Lupas Press", book.Metadata.Publisher);
            Assert.Equal(2026, book.Metadata.Year);
            Assert.NotNull(book.CoverBytes);
            Assert.Equal(2, book.Chapters.Count);
            Assert.Equal("Capítulo 1", book.Chapters[0].Title);
            Assert.NotNull(book.ReadResourceBytes("cover.png"));

            var blocks = book.ReadChapterBlocks(0);
            Assert.Contains(blocks, b => b.Kind == EpubBlockKind.Heading1);
            Assert.Contains(blocks, b => b.Kind == EpubBlockKind.Paragraph && b.Inlines.Any(s => s.Bold) && b.Inlines.Any(s => s.Italic));
            Assert.Contains(blocks, b => b.Kind == EpubBlockKind.Image && b.ImagePath == "cover.png");
        }

        var fb2ZipPath = Path.Combine(_tempDir, "libro.fb2.zip");
        using (var fs = File.Create(fb2ZipPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipText(zip, "libro.fb2", fb2Xml);
        }

        using (var zipBook = EpubBook.OpenDocument(fb2ZipPath))
        {
            Assert.Equal("Crónicas de Prueba", zipBook.Title);
            Assert.Equal(2, zipBook.Chapters.Count);
        }
    }

    [Fact]
    public void MarkdownBookParser_SplitsChaptersAndParsesInlinesAndImages()
    {
        var imgBytes = CreateSamplePngBytes(24, 24);
        File.WriteAllBytes(Path.Combine(_tempDir, "pic.png"), imgBytes);

        var mdPath = Path.Combine(_tempDir, "manual.md");
        File.WriteAllText(mdPath, """
            # Introducción

            Un párrafo con **negrita**, *cursiva*, `código` y [enlace](https://example.com).

            > Nota importante.

            - Elemento uno
            - Elemento dos

            ---

            ![Ilustración](pic.png)

            # Segundo Capítulo

            ```csharp
            var x = 1;
            ```
            """);

        using var book = EpubBook.OpenDocument(mdPath);
        Assert.Equal("Introducción", book.Title);
        Assert.Equal(2, book.Chapters.Count);
        Assert.Equal("Segundo Capítulo", book.Chapters[1].Title);

        var ch0 = book.ReadChapterBlocks(0);
        Assert.Contains(ch0, b => b.Kind == EpubBlockKind.Paragraph && b.Inlines.Any(s => s.Bold) && b.Inlines.Any(s => s.Italic) && b.Inlines.Any(s => s.Code));
        Assert.Contains(ch0, b => b.Kind == EpubBlockKind.Quote);
        Assert.Contains(ch0, b => b.Kind == EpubBlockKind.ListItem);
        Assert.Contains(ch0, b => b.Kind == EpubBlockKind.Divider);
        Assert.Contains(ch0, b => b.Kind == EpubBlockKind.Image && b.ImagePath == "pic.png");
        Assert.NotNull(book.ReadResourceBytes("pic.png"));
    }

    [Fact]
    public void TextBookParser_DetectsChaptersAndDividers()
    {
        var txtPath = Path.Combine(_tempDir, "novela.txt");
        File.WriteAllText(txtPath, """
            Capítulo 1: El comienzo

            Primer párrafo de prueba.

            ***

            Segundo párrafo de prueba.

            Capítulo 2: El desenlace

            Último párrafo.
            """);

        using var book = EpubBook.OpenDocument(txtPath);
        Assert.Equal(2, book.Chapters.Count);
        Assert.Equal("Capítulo 1: El comienzo", book.Chapters[0].Title);
        Assert.Equal("Capítulo 2: El desenlace", book.Chapters[1].Title);

        var ch0 = book.ReadChapterBlocks(0);
        Assert.Contains(ch0, b => b.Kind == EpubBlockKind.Heading1);
        Assert.Contains(ch0, b => b.Kind == EpubBlockKind.Divider);
        Assert.Contains(ch0, b => b.Kind == EpubBlockKind.Paragraph);
    }

    [Fact]
    public void ImageProcessing_CreateCoverJpeg_LetterboxesLandscapeImages()
    {
        var proc = new ImageProcessingService();
        var pngBytes = CreateTestPngBytes(400, 200, new SKColor(60, 120, 220));
        using var src = SKBitmap.Decode(pngBytes)!;

        var jpegBytes = proc.CreateCoverJpeg(src);
        using var cover = SKBitmap.Decode(jpegBytes)!;

        Assert.Equal(540, cover.Width);
        Assert.Equal(720, cover.Height);

        var topPx = cover.GetPixel(270, 5);
        var bottomPx = cover.GetPixel(270, 714);
        var centerPx = cover.GetPixel(270, 360);

        Assert.True(topPx.Red < 15 && topPx.Green < 15 && topPx.Blue < 15);
        Assert.True(bottomPx.Red < 15 && bottomPx.Green < 15 && bottomPx.Blue < 15);
        Assert.True(centerPx.Blue > 150);
    }

    [Fact]
    public async Task CbzExport_IgnoresMacOsxAndInvalidImageFiles()
    {
        var inputCbz = Path.Combine(_tempDir, "with_junk.cbz");
        var outputCbz = Path.Combine(_tempDir, "clean_out.cbz");

        var valid1 = CreateTestPngBytes(40, 60, new SKColor(200, 40, 40));
        var valid2 = CreateTestPngBytes(40, 60, new SKColor(40, 200, 40));
        var fakeBytes = System.Text.Encoding.UTF8.GetBytes("AppleDouble fake metadata not an image");

        using (var fs = File.Create(inputCbz))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var e1 = zip.CreateEntry("01.png");
            using (var s = e1.Open()) s.Write(valid1);

            var mac = zip.CreateEntry("__MACOSX/._01.png");
            using (var s = mac.Open()) s.Write(fakeBytes);

            var bad = zip.CreateEntry("02_corrupt.jpg");
            using (var s = bad.Open()) s.Write(fakeBytes);

            var e2 = zip.CreateEntry("03.png");
            using (var s = e2.Open()) s.Write(valid2);
        }

        var proc = new ImageProcessingService();
        var exportSvc = new CbzExportService(proc);

        using var source = ComicSourceFactory.Open(inputCbz);
        await exportSvc.ExportAsync(source, new ExportOptions
        {
            OutputPath = outputCbz,
            Format = "png",
            Quality = 90,
            ScaleMode = "original",
            Threads = 2
        }, progress: null, ct: CancellationToken.None);

        using var outZip = ZipFile.OpenRead(outputCbz);
        var names = outZip.Entries.Select(e => e.FullName).OrderBy(n => n).ToArray();
        Assert.Equal(["01.png", "03.png"], names);
    }

    [Fact]
    public void AppDatabase_DeleteDatabaseFiles_RemovesDatabaseAndWalFiles()
    {
        var dbPath = Path.Combine(_tempDir, "reset_test.db");
        var db = new AppDatabase(dbPath);
        var settingsRepo = new SettingsRepository(db);
        settingsRepo.Set(nameof(AppSettings.Theme), "light");

        Assert.True(File.Exists(dbPath));

        AppDatabase.DeleteDatabaseFiles(dbPath);

        Assert.False(File.Exists(dbPath));
        Assert.False(File.Exists(dbPath + "-wal"));
        Assert.False(File.Exists(dbPath + "-shm"));

        var freshDb = new AppDatabase(dbPath);
        var freshSettings = new SettingsRepository(freshDb).Load();
        Assert.Equal("dark", freshSettings.Theme);
    }

    [Fact]
    public async Task SingleInstanceService_ForwardsFilePathAndActivationOverPipe()
    {
        string pipeName = "LupasReader_Test_" + Guid.NewGuid().ToString("N");
        var received = new List<string?>();
        var tcs1 = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tcs2 = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var server = SingleInstanceService.CreateServerForTest(pipeName);
        server.StartListening(msg =>
        {
            received.Add(msg);
            if (received.Count == 1) tcs1.TrySetResult(msg);
            else if (received.Count == 2) tcs2.TrySetResult(msg);
        });

        Assert.True(SingleInstanceService.SendMessage(pipeName, @"C:\comics\demo.cbz"));
        Assert.Equal(@"C:\comics\demo.cbz", await tcs1.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.True(SingleInstanceService.SendMessage(pipeName, null));
        Assert.Null(await tcs2.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void LibraryRepository_ClearAll_RemovesAllEntriesAndThumbnails()
    {
        var dbPath = Path.Combine(_tempDir, "clear_lib.db");
        var db = new AppDatabase(dbPath);
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);

        libRepo.TouchOpened(@"C:\a.cbz", 10, new ComicImageSettings(), null);
        libRepo.TouchOpened(@"C:\b.epub", 5, new ComicImageSettings(), null);
        thumbRepo.SaveThumbnail(@"C:\a.cbz", 0, [1, 2, 3]);

        Assert.Equal(2, libRepo.GetAll().Count);
        Assert.NotNull(thumbRepo.GetThumbnail(@"C:\a.cbz", 0));

        libRepo.ClearAll();

        Assert.Empty(libRepo.GetAll());
        Assert.Null(thumbRepo.GetThumbnail(@"C:\a.cbz", 0));
    }

    [Fact]
    public void SettingsRepository_PersistsWindowFullscreenAndBounds()
    {
        var dbPath = Path.Combine(_tempDir, "win_state.db");
        var db = new AppDatabase(dbPath);
        var repo = new SettingsRepository(db);

        var settings = repo.Load();
        settings.WindowFullscreen = true;
        settings.WindowMaximized = false;
        settings.WindowX = 120;
        settings.WindowY = 80;
        settings.WindowWidth = 1400;
        settings.WindowHeight = 900;
        repo.SaveAll(settings);

        var reloaded = repo.Load();
        Assert.True(reloaded.WindowFullscreen);
        Assert.False(reloaded.WindowMaximized);
        Assert.Equal(120, reloaded.WindowX);
        Assert.Equal(80, reloaded.WindowY);
        Assert.Equal(1400, reloaded.WindowWidth);
        Assert.Equal(900, reloaded.WindowHeight);
    }

    [Fact]
    public void LogService_WritesMeasuresAndDeletesLogFile()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "log_test.db"));
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var logPath = Path.Combine(_tempDir, "logs", "custom.log");
        settings.LogFilePath = logPath;

        var log = new LogService(settings, settingsRepo);
        log.Error("UnitTest", "Fallo simulado", new InvalidOperationException("detalle"));

        Assert.True(File.Exists(logPath));
        Assert.True(log.GetLogSizeMb() > 0);
        Assert.Contains("Fallo simulado", File.ReadAllText(logPath));

        log.DeleteLog();
        Assert.False(File.Exists(logPath));
        Assert.Equal(0, log.GetLogSizeMb());
    }

    [Fact]
    public void EbookAnnotationRepository_ManagesBookmarksAndHighlightsWithNotes()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "annot_test.db"));
        var repo = new EbookAnnotationRepository(db);
        string bookPath = Path.Combine(_tempDir, "libro.epub");

        var bm = repo.AddBookmark(bookPath, chapterIndex: 2, pageInChapter: 3, title: "Cap 3 — Inicio");
        Assert.Single(repo.GetBookmarks(bookPath));

        var hl = repo.AddHighlight(bookPath, chapterIndex: 2, blockIndex: 4, startChar: 5, endChar: 15, "#FFE066", "texto clave", "nota inicial");
        Assert.Single(repo.GetHighlights(bookPath));

        repo.UpdateHighlightNote(hl.Id, "nota editada");
        Assert.Equal("nota editada", repo.GetHighlights(bookPath)[0].Note);

        repo.DeleteBookmark(bm.Id);
        repo.DeleteHighlight(hl.Id);
        Assert.Empty(repo.GetBookmarks(bookPath));
        Assert.Empty(repo.GetHighlights(bookPath));
    }

    [Fact]
    public void EpubReaderViewModel_SearchIsCaseInsensitiveByDefault()
    {
        var mdPath = Path.Combine(_tempDir, "search_book.md");
        File.WriteAllText(mdPath, """
            # Capítulo Uno

            El Dragón dormía bajo la montaña.

            # Capítulo Dos

            Nadie volvió a ver al dragón dorado.
            """);

        var db = new AppDatabase(Path.Combine(_tempDir, "search_test.db"));
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();

        using var book = EpubBook.OpenDocument(mdPath);
        using var vm = new EpubReaderViewModel(book, libRepo, settingsRepo, settings, loc, 0, () => { });

        Assert.False(vm.SearchCaseSensitive);
        vm.SearchQuery = "DRAGÓN";

        Assert.Equal(2, vm.SearchMatches.Count);
        Assert.Equal(0, vm.SearchMatches[0].ChapterIndex);
        Assert.Equal(1, vm.SearchMatches[1].ChapterIndex);

        vm.FindNextCommand.Execute(null);
        Assert.Equal(1, vm.CurrentChapterIndex);
    }

    [Fact]
    public void SettingsRepository_PersistsExportOutputFolder()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "export_cfg.db"));
        var repo = new SettingsRepository(db);
        var s = repo.Load();
        s.ExportFormat = "png";
        s.ExportQuality = 92;
        s.ExportOutputFolder = @"C:\Exports\Comics";
        repo.SaveAll(s);

        var reloaded = repo.Load();
        Assert.Equal("png", reloaded.ExportFormat);
        Assert.Equal(92, reloaded.ExportQuality);
        Assert.Equal(@"C:\Exports\Comics", reloaded.ExportOutputFolder);
    }

    [Fact]
    public void SettingsRepository_PersistsExportFileSuffixAndClickToTurnPage()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "suffix_cfg.db"));
        var repo = new SettingsRepository(db);
        var s = repo.Load();
        s.ExportFileSuffix = "_webp";
        s.EpubClickToTurnPage = false;
        repo.SaveAll(s);

        var reloaded = repo.Load();
        Assert.Equal("_webp", reloaded.ExportFileSuffix);
        Assert.False(reloaded.EpubClickToTurnPage);
    }

    [Fact]
    public void TtsServiceFactory_Create_EnumeratesVoicesOnWindows()
    {
        using var tts = LupasReader.Services.Epub.TtsServiceFactory.Create();
        if (OperatingSystem.IsWindows())
        {
            Assert.True(tts.IsSupported);
            var voices = tts.GetVoices();
            Assert.NotEmpty(voices);
        }
        else
        {
            Assert.False(tts.IsSupported);
            Assert.Empty(tts.GetVoices());
        }
    }

    [Fact]
    public void EpubReaderView_BuildTranslationUrl_FormatsGoogleDeepLAndBingUrls()
    {
        var google = LupasReader.Views.EpubReaderView.BuildTranslationUrl("google", "Hello world!", "es");
        var deepl = LupasReader.Views.EpubReaderView.BuildTranslationUrl("deepl", "Hello/world", "es");
        var bing = LupasReader.Views.EpubReaderView.BuildTranslationUrl("bing", "Hello world!", "fr");

        Assert.Equal("https://translate.google.com/?sl=auto&tl=es&text=Hello%20world%21&op=translate", google);
        Assert.Equal("https://www.deepl.com/translator#auto/es/Hello%2Fworld", deepl);
        Assert.Equal("https://www.bing.com/translator?from=auto&to=fr&text=Hello%20world%21", bing);
    }

    [Fact]
    public void EpubHtmlParser_PreservesAnchorIdsForTocSubItems()
    {
        const string html = """
            <html><body>
              <h1>Chapter 1</h1>
              <section id="sec-2"><h2 id="sub-title">Subsection</h2></section>
              <p><a id="para-anchor"></a>Paragraph text</p>
            </body></html>
            """;

        var blocks = LupasReader.Services.Epub.EpubHtmlParser.Parse(html, "Text/ch1.xhtml");

        Assert.Equal(3, blocks.Count);
        Assert.NotNull(blocks[1].AnchorIds);
        Assert.Contains("sec-2", blocks[1].AnchorIds!);
        Assert.Contains("sub-title", blocks[1].AnchorIds!);
        Assert.NotNull(blocks[2].AnchorIds);
        Assert.Contains("para-anchor", blocks[2].AnchorIds!);
    }

    [Fact]
    public void WindowsTtsService_BuildVoiceDeduplicationKey_NormalizesDesktopSuffix()
    {
        if (!OperatingSystem.IsWindows()) return;
        string k1 = LupasReader.Services.Epub.WindowsTtsService.BuildVoiceDeduplicationKey("Microsoft Helena - Spanish (Spain)", "es-ES");
        string k2 = LupasReader.Services.Epub.WindowsTtsService.BuildVoiceDeduplicationKey("Microsoft Helena Desktop", "es-ES");
        string k3 = LupasReader.Services.Epub.WindowsTtsService.BuildVoiceDeduplicationKey("Microsoft Pablo - Spanish (Spain)", "es-ES");

        Assert.Equal(k1, k2);
        Assert.NotEqual(k1, k3);
    }

    [Fact]
    public void SettingsRepository_PersistsShowThumbFoldersWithFalseDefault()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "thumb_folders_cfg.db"));
        var repo = new SettingsRepository(db);
        var initial = repo.Load();
        Assert.False(initial.ShowThumbFolders);

        initial.ShowThumbFolders = true;
        repo.SaveAll(initial);

        var reloaded = repo.Load();
        Assert.True(reloaded.ShowThumbFolders);
    }

    [Fact]
    public void ComicImageSettings_ClonesNewFiltersAndPerPageRotations()
    {
        var orig = new ComicImageSettings
        {
            Gamma = 140,
            WarmPaperFilter = true,
            GrayscaleCleanFilter = true,
            InvertColorsFilter = true,
            Rotation = 90,
            PageRotations = new Dictionary<int, int> { [3] = 270 }
        };

        var copy = orig.Clone();
        copy.PageRotations![3] = 180;

        Assert.Equal(140, copy.Gamma);
        Assert.True(copy.WarmPaperFilter);
        Assert.True(copy.GrayscaleCleanFilter);
        Assert.True(copy.InvertColorsFilter);
        Assert.Equal(90, copy.Rotation);
        Assert.Equal(270, orig.PageRotations[3]);
    }

    [Fact]
    public void EbookAnnotationRepository_CrudComicBookmarks()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "comic_bookmarks.db"));
        var repo = new EbookAnnotationRepository(db);
        const string comicPath = @"C:\comics\sample.cbz";

        var added = repo.AddComicBookmark(comicPath, 14, "Página 15 / 40");
        var list = repo.GetComicBookmarks(comicPath);
        Assert.Single(list);
        Assert.Equal(14, list[0].PageIndex);
        Assert.Equal("Página 15 / 40", list[0].Title);

        repo.DeleteComicBookmark(added.Id);
        Assert.Empty(repo.GetComicBookmarks(comicPath));
    }

    [Fact]
    public void SkiaGammaTableColorFilter_DrawsWithoutThrowing()
    {
        var alphaLut = new byte[256];
        var lut = new byte[256];
        float invG = 1f / 1.4f;
        for (int i = 0; i < 256; i++)
        {
            alphaLut[i] = (byte)i;
            lut[i] = (byte)Math.Clamp((int)Math.Round(Math.Pow(i / 255.0, invG) * 255.0), 0, 255);
        }

        using var cf = SkiaSharp.SKColorFilter.CreateTable(alphaLut, lut, lut, lut);
        Assert.NotNull(cf);

        using var src = new SkiaSharp.SKBitmap(8, 8);
        using var dst = new SkiaSharp.SKBitmap(8, 8);
        using var canvas = new SkiaSharp.SKCanvas(dst);
        using var paint = new SkiaSharp.SKPaint { ColorFilter = cf };
        canvas.DrawBitmap(src, 0, 0, paint);
    }

    [Fact]
    public void ReaderViewModel_FormatBookmarkTitle_OmitsTotalPagesAndAppendsOptionalText()
    {
        Assert.Equal("Página 5", LupasReader.ViewModels.ReaderViewModel.FormatBookmarkTitle("Página", 4, null));
        Assert.Equal("Página 5", LupasReader.ViewModels.ReaderViewModel.FormatBookmarkTitle("Página", 4, "   "));
        Assert.Equal("Página 5 Batalla final", LupasReader.ViewModels.ReaderViewModel.FormatBookmarkTitle("Página", 4, "  Batalla final  "));
    }

    [Fact]
    public void SettingsRepository_PersistsComicClickToTurnPage()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "comic_click_turn.db"));
        var repo = new SettingsRepository(db);
        var s = repo.Load();
        Assert.True(s.ComicClickToTurnPage);

        s.ComicClickToTurnPage = false;
        repo.SaveAll(s);

        var reloaded = repo.Load();
        Assert.False(reloaded.ComicClickToTurnPage);
    }

    [Fact]
    public void ComicImageSettings_ClonesExposureTempAndSaturation()
    {
        var orig = new ComicImageSettings
        {
            BlackLevel = 8,
            Exposure = 15,
            TempOriginal = 4500,
            TempIntended = 7500,
            Saturation = 135
        };

        var copy = orig.Clone();
        Assert.Equal(8, copy.BlackLevel);
        Assert.Equal(15, copy.Exposure);
        Assert.Equal(4500, copy.TempOriginal);
        Assert.Equal(7500, copy.TempIntended);
        Assert.Equal(135, copy.Saturation);
    }

    [Fact]
    public void ImageProcessingService_ProcessForExport_AppliesNewFiltersAndRotation()
    {
        var imgProc = new ImageProcessingService();
        var raw = CreateSamplePngBytes(8, 4);
        var opts = new ExportOptions
        {
            Format = "png",
            Quality = 90,
            Filters = new ComicImageSettings
            {
                Gamma = 140,
                InvertColorsFilter = true,
                Rotation = 90
            }
        };

        var outBytes = imgProc.ProcessForExport(raw, opts);
        using var outBmp = SkiaSharp.SKBitmap.Decode(outBytes);
        Assert.NotNull(outBmp);
        Assert.Equal(4, outBmp!.Width);
        Assert.Equal(8, outBmp.Height);
    }

    [Fact]
    public void ExportDialogViewModel_BuildFiltersSummary_ListsOnlyModifiedFilters()
    {
        var loc = new LupasReader.Services.LocalizationService();
        loc.SetLanguage("es");

        var defaults = new ComicImageSettings();
        string none = LupasReader.ViewModels.ExportDialogViewModel.BuildFiltersSummary(defaults, loc);
        Assert.Contains("ninguno", none, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Página", loc["reader.page"]);

        var modified = new ComicImageSettings
        {
            AutoCrop = true,
            Gamma = 140,
            Saturation = 120
        };
        string summary = LupasReader.ViewModels.ExportDialogViewModel.BuildFiltersSummary(modified, loc);
        Assert.Contains("1.40", summary);
        Assert.Contains("120%", summary);
        Assert.DoesNotContain("Brillo", summary);
    }

    [Fact]
    public void EffectPresetRepository_SavesLoadsOverwritesAndDeletes()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "presets.db"));
        var repo = new EffectPresetRepository(db);

        var settings = new ComicImageSettings
        {
            Gamma = 145,
            WarmPaperFilter = true,
            Saturation = 85,
            ReaderBg = "#123456"
        };

        var saved = repo.Save("Manga Clásico", settings);
        var all = repo.GetAll();
        Assert.Single(all);
        Assert.Equal("Manga Clásico", all[0].Name);
        Assert.Equal(145, all[0].Settings.Gamma);
        Assert.True(all[0].Settings.WarmPaperFilter);
        Assert.Equal("default", all[0].Settings.ReaderBg);

        settings.Gamma = 160;
        repo.Save("manga clásico", settings);
        all = repo.GetAll();
        Assert.Single(all);
        Assert.Equal(160, all[0].Settings.Gamma);

        repo.Delete(saved.Id);
        Assert.Empty(repo.GetAll());
    }

    [Fact]
    public void BatchExportViewModel_AddFolders_UsesFolderRelativeDisplayNames()
    {
        string root = Path.Combine(_tempDir, "Batman");
        string sub = Path.Combine(root, "YearOne");
        Directory.CreateDirectory(sub);
        File.WriteAllBytes(Path.Combine(root, "issue1.cbz"), [1]);
        File.WriteAllBytes(Path.Combine(sub, "issue2.pdf"), [1]);

        var db = new AppDatabase(Path.Combine(_tempDir, "batch.db"));
        var loc = new LupasReader.Services.LocalizationService();
        var vm = new LupasReader.ViewModels.BatchExportViewModel(
            new CbzExportService(new ImageProcessingService()),
            new AppSettings(),
            loc,
            new EffectPresetRepository(db));

        vm.AddFolders([root], recursive: false);
        Assert.Single(vm.Items);
        Assert.Equal(Path.Combine("Batman", "issue1.cbz"), vm.Items[0].DisplayName);
        Assert.Equal("Batman", vm.Items[0].RelativeFolder);

        vm.AddFolders([root], recursive: true);
        Assert.Equal(2, vm.Items.Count);
        Assert.Equal(Path.Combine("Batman", "YearOne", "issue2.pdf"), vm.Items[1].DisplayName);
        Assert.Equal(Path.Combine("Batman", "YearOne"), vm.Items[1].RelativeFolder);
    }

    [Fact]
    public async Task CbzExportService_PreservesComicInfoXml_WhenPresent()
    {
        string srcZip = Path.Combine(_tempDir, "with_meta.cbz");
        string outZip = Path.Combine(_tempDir, "with_meta_out.cbz");

        using (var fs = File.Create(srcZip))
        using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
        {
            WriteZipText(zip, "ComicInfo.xml", "<ComicInfo><Title>Test Book</Title><Series>Test Series</Series></ComicInfo>");
            var imgEntry = zip.CreateEntry("001.png");
            using var s = imgEntry.Open();
            var png = CreateSamplePngBytes(16, 16);
            s.Write(png, 0, png.Length);
        }

        using var source = ComicSourceFactory.Open(srcZip);
        var exporter = new CbzExportService(new ImageProcessingService());
        await exporter.ExportAsync(source, new ExportOptions { OutputPath = outZip, Format = "webp" }, null, CancellationToken.None);

        using var outSource = ComicSourceFactory.Open(outZip);
        Assert.NotNull(outSource.Metadata);
        Assert.Equal("Test Book", outSource.Metadata!.Title);
        Assert.Equal("Test Series", outSource.Metadata.Series);
    }

    [Fact]
    public async Task BatchExportViewModel_DeletesOriginalAfterSuccessfulConversion()
    {
        string inDir = Path.Combine(_tempDir, "batch_del_in");
        string outDir = Path.Combine(_tempDir, "batch_del_out");
        Directory.CreateDirectory(inDir);
        Directory.CreateDirectory(outDir);

        string srcZip = Path.Combine(inDir, "comic1.cbz");
        using (var fs = File.Create(srcZip))
        using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
        {
            var imgEntry = zip.CreateEntry("001.png");
            using var s = imgEntry.Open();
            var png = CreateSamplePngBytes(16, 16);
            s.Write(png, 0, png.Length);
        }

        var db = new AppDatabase(Path.Combine(_tempDir, "batch_del.db"));
        var vm = new LupasReader.ViewModels.BatchExportViewModel(
            new CbzExportService(new ImageProcessingService()),
            new AppSettings(),
            new LupasReader.Services.LocalizationService(),
            new EffectPresetRepository(db));

        vm.Open();
        vm.OutputFolder = outDir;
        vm.FileSuffix = "_out";
        vm.DeleteOriginal = true;
        vm.AddFiles([srcZip]);

        vm.ConfirmDeleteAndStartCommand.Execute(null);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (vm.IsConverting && DateTime.UtcNow < deadline)
            await Task.Delay(25);

        Assert.False(vm.IsConverting);
        Assert.False(File.Exists(srcZip));
        Assert.True(File.Exists(Path.Combine(outDir, "comic1_out.cbz")));
        Assert.Empty(vm.Items);
    }

    [Fact]
    public async Task CbzExportService_SupportsJpgFormatAndSettingsPersistence()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "jpg_cfg.db"));
        var repo = new SettingsRepository(db);
        var s = repo.Load();
        s.ExportFormat = "jpg";
        repo.SaveAll(s);
        Assert.Equal("jpg", repo.Load().ExportFormat);

        string srcZip = Path.Combine(_tempDir, "jpg_src.cbz");
        string outZip = Path.Combine(_tempDir, "jpg_out.cbz");
        using (var fs = File.Create(srcZip))
        using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
        {
            var e = zip.CreateEntry("001.png");
            using var es = e.Open();
            var png = CreateSamplePngBytes(16, 16);
            es.Write(png, 0, png.Length);
        }

        using var source = ComicSourceFactory.Open(srcZip);
        var exporter = new CbzExportService(new ImageProcessingService());
        await exporter.ExportAsync(source, new ExportOptions { OutputPath = outZip, Format = "jpg", Quality = 85 }, null, CancellationToken.None);

        using var outArchive = new System.IO.Compression.ZipArchive(File.OpenRead(outZip), System.IO.Compression.ZipArchiveMode.Read);
        Assert.Contains(outArchive.Entries, e => e.FullName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase));
    }

    private static void WriteZipText(System.IO.Compression.ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName);
        using var sw = new StreamWriter(entry.Open(), new System.Text.UTF8Encoding(false));
        sw.Write(content);
    }

    private static byte[] CreateSamplePngBytes(int w, int h)
    {
        using var bmp = new SkiaSharp.SKBitmap(w, h);
        using var canvas = new SkiaSharp.SKCanvas(bmp);
        canvas.Clear(SkiaSharp.SKColors.CornflowerBlue);
        using var img = SkiaSharp.SKImage.FromBitmap(bmp);
        using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }
}
