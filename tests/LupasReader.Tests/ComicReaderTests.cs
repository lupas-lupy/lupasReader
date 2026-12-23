using System.IO.Compression;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Sources;
using LupasReader.ViewModels;
using Microsoft.Extensions.DependencyInjection;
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

    [Theory]
    [InlineData("webp", 78)]
    [InlineData("png", 80)]
    public async Task EpubExportService_ExportsFixedLayoutEpubWithComicInfo(string format, int quality)
    {
        var inputCbz = Path.Combine(_tempDir, "epub_src.cbz");
        var outPath = Path.Combine(_tempDir, $"exported_{format}.epub");
        const string comicInfo = """
            <?xml version="1.0" encoding="utf-8"?>
            <ComicInfo>
              <Title>Mi Cómic</Title>
              <Series>Saga Ejemplo</Series>
              <Number>3</Number>
              <Writer>Guionista</Writer>
              <Penciller>Dibujante</Penciller>
              <Publisher>Editorial</Publisher>
              <Year>2020</Year>
              <Summary>Sinopsis de prueba</Summary>
              <LanguageISO>es</LanguageISO>
            </ComicInfo>
            """;

        using (var fs = File.Create(inputCbz))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var info = zip.CreateEntry("ComicInfo.xml");
            using (var s = info.Open())
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(comicInfo);
                s.Write(bytes);
            }
            var e1 = zip.CreateEntry("01.png");
            using (var s = e1.Open()) s.Write(CreateTestPngBytes(40, 60, new SKColor(200, 40, 40)));
            var e2 = zip.CreateEntry("02.png");
            using (var s = e2.Open()) s.Write(CreateTestPngBytes(80, 60, new SKColor(40, 200, 40)));
        }

        using var source = ComicSourceFactory.Open(inputCbz);
        var svc = new EpubExportService(new ImageProcessingService());
        await svc.ExportAsync(source, new ExportOptions
        {
            OutputPath = outPath,
            Format = format,
            Quality = quality,
            ScaleMode = "percent",
            ScaleValue = 50,
            Threads = 2
        }, progress: null, ct: CancellationToken.None);

        Assert.True(File.Exists(outPath));
        using var epub = ZipFile.OpenRead(outPath);

        // mimetype debe ser la primera entrada y sin comprimir
        Assert.Equal("mimetype", epub.Entries[0].FullName);
        using (var reader = new StreamReader(epub.Entries[0].Open()))
            Assert.Equal("application/epub+zip", reader.ReadToEnd());
        Assert.Equal(epub.Entries[0].Length, epub.Entries[0].CompressedLength);

        Assert.NotNull(epub.GetEntry("META-INF/container.xml"));
        Assert.NotNull(epub.GetEntry("OEBPS/nav.xhtml"));
        Assert.NotNull(epub.GetEntry("OEBPS/pages/page0001.xhtml"));
        Assert.NotNull(epub.GetEntry("OEBPS/pages/page0002.xhtml"));
        Assert.NotNull(epub.GetEntry("OEBPS/images/img0001." + format));
        Assert.NotNull(epub.GetEntry("OEBPS/images/img0002." + format));

        // Páginas fixed-layout con viewport del tamaño de la imagen escalada al 50%
        using (var reader = new StreamReader(epub.GetEntry("OEBPS/pages/page0001.xhtml")!.Open()))
            Assert.Contains("width=20, height=30", reader.ReadToEnd());
        using (var reader = new StreamReader(epub.GetEntry("OEBPS/pages/page0002.xhtml")!.Open()))
            Assert.Contains("width=40, height=30", reader.ReadToEnd());

        // OPF: fixed-layout y metadatos convertidos desde ComicInfo.xml
        var opf = System.Xml.Linq.XDocument.Load(epub.GetEntry("OEBPS/content.opf")!.Open());
        System.Xml.Linq.XNamespace pkg = "http://www.idpf.org/2007/opf";
        System.Xml.Linq.XNamespace dc = "http://purl.org/dc/elements/1.1/";
        var metadata = opf.Root!.Element(pkg + "metadata")!;
        Assert.Contains(metadata.Elements(pkg + "meta"),
            m => (string?)m.Attribute("property") == "rendition:layout" && m.Value == "pre-paginated");
        Assert.Equal("Mi Cómic", (string?)metadata.Element(dc + "title"));
        Assert.Equal("es", (string?)metadata.Element(dc + "language"));
        Assert.Equal("Editorial", (string?)metadata.Element(dc + "publisher"));
        Assert.Equal("2020", (string?)metadata.Element(dc + "date"));
        Assert.Equal("Sinopsis de prueba", (string?)metadata.Element(dc + "description"));
        Assert.Contains(metadata.Elements(dc + "creator"), c => c.Value == "Guionista");
        Assert.Contains(metadata.Elements(dc + "creator"), c => c.Value == "Dibujante");
        Assert.Contains(metadata.Elements(pkg + "meta"),
            m => (string?)m.Attribute("property") == "belongs-to-collection" && m.Value == "Saga Ejemplo");
        Assert.Equal(2, opf.Root!.Element(pkg + "spine")!.Elements(pkg + "itemref").Count());
    }

    [Fact]
    public async Task EpubExportService_WithoutComicInfo_UsesFileNameAsTitle()
    {
        var cbzPath = CreateSampleCbz();
        var outPath = Path.Combine(_tempDir, "sin_info.epub");

        using var source = ComicSourceFactory.Open(cbzPath);
        var svc = new EpubExportService(new ImageProcessingService());
        await svc.ExportAsync(source, new ExportOptions
        {
            OutputPath = outPath,
            Format = "png",
            Quality = 80,
            ScaleMode = "original",
            Threads = 2
        }, progress: null, ct: CancellationToken.None);

        using var epub = ZipFile.OpenRead(outPath);
        var opf = System.Xml.Linq.XDocument.Load(epub.GetEntry("OEBPS/content.opf")!.Open());
        System.Xml.Linq.XNamespace pkg = "http://www.idpf.org/2007/opf";
        System.Xml.Linq.XNamespace dc = "http://purl.org/dc/elements/1.1/";
        Assert.Equal("sin_info", (string?)opf.Root!.Element(pkg + "metadata")!.Element(dc + "title"));
        Assert.Equal(4, opf.Root!.Element(pkg + "spine")!.Elements(pkg + "itemref").Count());
    }

    [Fact]
    public async Task PdfExportService_ExportsValidPdfWithMetadata()
    {
        var inputCbz = Path.Combine(_tempDir, "pdf_src.cbz");
        var outPath = Path.Combine(_tempDir, "exported.pdf");
        const string comicInfo = """
            <?xml version="1.0" encoding="utf-8"?>
            <ComicInfo>
              <Title>Mi Cómic PDF</Title>
              <Writer>Guionista</Writer>
              <Penciller>Dibujante</Penciller>
              <Summary>Sinopsis</Summary>
            </ComicInfo>
            """;

        using (var fs = File.Create(inputCbz))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var info = zip.CreateEntry("ComicInfo.xml");
            using (var s = info.Open())
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(comicInfo);
                s.Write(bytes);
            }
            var e1 = zip.CreateEntry("01.png");
            using (var s = e1.Open()) s.Write(CreateTestPngBytes(40, 60, new SKColor(200, 40, 40)));
            var e2 = zip.CreateEntry("02.png");
            using (var s = e2.Open()) s.Write(CreateTestPngBytes(80, 60, new SKColor(40, 200, 40)));
        }

        using var source = ComicSourceFactory.Open(inputCbz);
        var svc = new PdfExportService(new ImageProcessingService());
        int lastReported = 0;
        var progress = new Progress<(int Current, int Total)>(p => lastReported = p.Current);

        await svc.ExportAsync(source, new ExportOptions
        {
            OutputPath = outPath,
            Format = "png",
            Quality = 80,
            ScaleMode = "original",
            Threads = 2
        }, progress, CancellationToken.None);

        Assert.True(File.Exists(outPath));
        Assert.True(lastReported >= 2);

        // Cabecera PDF
        var head = new byte[5];
        using (var fs = File.OpenRead(outPath)) fs.ReadExactly(head);
        Assert.Equal("%PDF-", System.Text.Encoding.ASCII.GetString(head));

        // Incrustación sin pérdida (FlateDecode) y metadatos Info en UTF-16BE hexadecimal
        string pdfText = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(outPath));
        Assert.Contains("/FlateDecode", pdfText);
        string titleHex = string.Concat("Mi Cómic PDF".Select(ch => ((int)ch).ToString("X4")));
        Assert.Contains("FEFF" + titleHex, pdfText, StringComparison.OrdinalIgnoreCase);

        // Una página por imagen, con las dimensiones de cada imagen (renderizado con PDFtoImage)
        var pdfBytes = File.ReadAllBytes(outPath);
        Assert.Equal(2, PDFtoImage.Conversion.GetPageCount(pdfBytes));
        using (var bmp = PDFtoImage.Conversion.ToImage(pdfBytes, page: 0, options: new PDFtoImage.RenderOptions(Dpi: 72)))
        {
            Assert.Equal(40, bmp!.Width);
            Assert.Equal(60, bmp.Height);
            var avg0 = AverageColor(bmp);
            Assert.True(Math.Abs(avg0.R - 200) <= 10 && Math.Abs(avg0.G - 40) <= 10 && Math.Abs(avg0.B - 40) <= 10,
                $"Página 0: color medio inesperado {avg0}");
        }
        using (var bmp = PDFtoImage.Conversion.ToImage(pdfBytes, page: 1, options: new PDFtoImage.RenderOptions(Dpi: 72)))
        {
            Assert.Equal(80, bmp!.Width);
            Assert.Equal(60, bmp.Height);
            var avg1 = AverageColor(bmp);
            Assert.True(Math.Abs(avg1.R - 40) <= 10 && Math.Abs(avg1.G - 200) <= 10 && Math.Abs(avg1.B - 40) <= 10,
                $"Página 1: color medio inesperado {avg1}");
        }
    }

    [Fact]
    public async Task PdfExportService_JpegFormat_EmbedsOriginalJpegWithoutRecompression()
    {
        var inputCbz = Path.Combine(_tempDir, "pdf_jpg_src.cbz");
        var outPath = Path.Combine(_tempDir, "exported_jpg.pdf");

        using (var fs = File.Create(inputCbz))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var e1 = zip.CreateEntry("01.png");
            using (var s = e1.Open()) s.Write(CreateTestPngBytes(40, 60, new SKColor(200, 40, 40)));
        }

        using var source = ComicSourceFactory.Open(inputCbz);
        var svc = new PdfExportService(new ImageProcessingService());
        await svc.ExportAsync(source, new ExportOptions
        {
            OutputPath = outPath,
            Format = "jpg",
            Quality = 90,
            ScaleMode = "original",
            Threads = 1
        }, progress: null, ct: CancellationToken.None);

        var pdfBytes = File.ReadAllBytes(outPath);
        string pdfText = System.Text.Encoding.Latin1.GetString(pdfBytes);
        // El JPEG generado por ProcessForExport se incrusta tal cual, sin re-codificación
        Assert.Contains("/DCTDecode", pdfText);

        Assert.Equal(1, PDFtoImage.Conversion.GetPageCount(pdfBytes));
        using var bmp = PDFtoImage.Conversion.ToImage(pdfBytes, page: 0, options: new PDFtoImage.RenderOptions(Dpi: 72));
        Assert.Equal(40, bmp!.Width);
        Assert.Equal(60, bmp.Height);
        var avg = AverageColor(bmp);
        Assert.True(Math.Abs(avg.R - 200) <= 12 && Math.Abs(avg.G - 40) <= 12 && Math.Abs(avg.B - 40) <= 12,
            $"Color medio inesperado {avg}");
    }

    private static (int R, int G, int B) AverageColor(SKBitmap bmp)
    {
        long r = 0, g = 0, b = 0;
        int count = 0;
        for (int y = 0; y < bmp.Height; y += 2)
        {
            for (int x = 0; x < bmp.Width; x += 2)
            {
                var c = bmp.GetPixel(x, y);
                r += c.Red; g += c.Green; b += c.Blue;
                count++;
            }
        }
        return ((int)(r / count), (int)(g / count), (int)(b / count));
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

    [Fact]
    public void WebtoonPage_CopySkBitmapToBuffer_CopiesBgra8888AndConvertsOtherFormats()
    {
        // 1. Bgra8888 directo con RowBytes distinto (stride con padding)
        using var bgra = new SKBitmap(new SKImageInfo(3, 2, SKColorType.Bgra8888, SKAlphaType.Premul));
        bgra.SetPixel(0, 0, new SKColor(10, 20, 30, 255));
        bgra.SetPixel(2, 1, new SKColor(200, 150, 100, 255));

        int paddedRowBytes = 3 * 4 + 8;
        byte[] dstBgra = new byte[paddedRowBytes * 2];
        var hDst = System.Runtime.InteropServices.GCHandle.Alloc(dstBgra, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            Assert.True(WebtoonPageViewModel.CopySkBitmapToBuffer(bgra, hDst.AddrOfPinnedObject(), paddedRowBytes));
        }
        finally
        {
            hDst.Free();
        }

        // Pixel (0,0) -> BGRA: 30, 20, 10, 255
        Assert.Equal(30, dstBgra[0]);
        Assert.Equal(20, dstBgra[1]);
        Assert.Equal(10, dstBgra[2]);
        Assert.Equal(255, dstBgra[3]);

        // Pixel (2,1) -> offset paddedRowBytes + 2*4 -> BGRA: 100, 150, 200, 255
        int p21 = paddedRowBytes + 8;
        Assert.Equal(100, dstBgra[p21]);
        Assert.Equal(150, dstBgra[p21 + 1]);
        Assert.Equal(200, dstBgra[p21 + 2]);
        Assert.Equal(255, dstBgra[p21 + 3]);

        // 2. Formato distinto (Rgba8888) convertido a Bgra8888 Premul en destino
        using var rgba = new SKBitmap(new SKImageInfo(2, 2, SKColorType.Rgba8888, SKAlphaType.Opaque));
        rgba.SetPixel(1, 0, new SKColor(40, 80, 120, 255));

        byte[] dstConverted = new byte[2 * 4 * 2];
        var hConv = System.Runtime.InteropServices.GCHandle.Alloc(dstConverted, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            Assert.True(WebtoonPageViewModel.CopySkBitmapToBuffer(rgba, hConv.AddrOfPinnedObject(), 2 * 4));
        }
        finally
        {
            hConv.Free();
        }

        // Pixel (1,0) en BGRA -> B=120, G=80, R=40, A=255
        Assert.Equal(120, dstConverted[4]);
        Assert.Equal(80, dstConverted[5]);
        Assert.Equal(40, dstConverted[6]);
        Assert.Equal(255, dstConverted[7]);
    }

    [Fact]
    public void ReaderViewModel_WebtoonPreservesAndRestoresModesAndPersistsWebtoonZoom()
    {
        var cbzPath = CreateSampleCbz("webtoon_state.cbz");
        var db = new AppDatabase(Path.Combine(_tempDir, "webtoon_state.db"));
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var settings = new AppSettings { ViewMode = ViewMode.Double, FitMode = FitMode.Original, MangaMode = true };
        var loc = new LocalizationService();
        var imgProc = new ImageProcessingService();

        libRepo.TouchOpened(cbzPath, 4, new ComicImageSettings());
        var initialEntry = libRepo.GetByPath(cbzPath)!;
        using (var source = ComicSourceFactory.Open(cbzPath))
        using (var vm = new ReaderViewModel(source, imgProc, libRepo, thumbRepo, settings, loc, initialEntry.ImageSettings!, 0, () => { }))
        {
            vm.SetZoomFromDoubleClick(2.0);
            Assert.Equal(ViewMode.Double, vm.ViewMode);
            Assert.Equal(FitMode.Original, vm.FitMode);
            Assert.True(vm.MangaMode);
            Assert.Equal(2.0, vm.ZoomFactor);

            // Primera vez en Webtoon: usa zoom por defecto 1.0 y recuerda los modos anteriores
            vm.SetViewModeCommand.Execute("Webtoon");
            Assert.True(vm.IsWebtoonMode);
            Assert.Equal(1.0, vm.ZoomFactor);

            // En Webtoon, los comandos bloqueados no alteran los modos ni permiten cambiarlos
            vm.SetFitModeCommand.Execute("FitWidth");
            vm.ToggleManga();
            Assert.Equal(FitMode.Original, vm.FitMode);
            Assert.True(vm.MangaMode);

            // Modificar zoom en Webtoon
            vm.SetZoomFromDoubleClick(1.65);
            Assert.Equal(1.65, vm.ZoomFactor);

            // Al salir de Webtoon, restaura FitMode=Original, MangaMode=true y ZoomFactor=2.0
            vm.SetViewModeCommand.Execute("Single");
            Assert.False(vm.IsWebtoonMode);
            Assert.Equal(FitMode.Original, vm.FitMode);
            Assert.True(vm.MangaMode);
            Assert.Equal(2.0, vm.ZoomFactor);

            // Volver a entrar en Webtoon en la misma sesión recupera 1.65
            vm.SetViewModeCommand.Execute("Webtoon");
            Assert.Equal(1.65, vm.ZoomFactor);
        }

        // Reabrir el mismo cómic desde SQLite recupera el último WebtoonZoom guardado (1.65)
        var reloaded = libRepo.GetByPath(cbzPath);
        Assert.NotNull(reloaded?.ImageSettings?.WebtoonZoom);
        Assert.Equal(1.65, reloaded!.ImageSettings!.WebtoonZoom!.Value, 3);

        settings.ViewMode = ViewMode.Single;
        using (var source2 = ComicSourceFactory.Open(cbzPath))
        using (var vm2 = new ReaderViewModel(source2, imgProc, libRepo, thumbRepo, settings, loc, reloaded.ImageSettings!, 0, () => { }))
        {
            vm2.SetViewModeCommand.Execute("Webtoon");
            Assert.Equal(1.65, vm2.ZoomFactor, 3);
        }
    }

    [Fact]
    public void EpubReaderViewModel_PersistsOptionsPerBookIndependently()
    {
        var md1 = Path.Combine(_tempDir, "book1.md");
        var md2 = Path.Combine(_tempDir, "book2.md");
        File.WriteAllText(md1, "# Cap 1\n\nTexto uno.");
        File.WriteAllText(md2, "# Cap 1\n\nTexto dos.");

        var db = new AppDatabase(Path.Combine(_tempDir, "epub_opts.db"));
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var loc = new LocalizationService();
        var globalDefaults = settingsRepo.Load();

        libRepo.TouchOpened(md1, 1, new ComicImageSettings());
        libRepo.TouchOpened(md2, 1, new ComicImageSettings());

        using (var book1 = EpubBook.OpenDocument(md1))
        using (var vm1 = new EpubReaderViewModel(book1, libRepo, settingsRepo, globalDefaults, loc, 0, () => { }))
        {
            vm1.ReadingModeIndex = 1; // Paginated
            vm1.ThemeIndex = 2;       // Sepia
            vm1.JustifyText = true;
            vm1.FontSize = 24;
            vm1.LineHeight = 1.9;
            vm1.MaxReadingWidth = 960;
            vm1.MarginTop = 40;
            vm1.MarginBottom = 44;
            vm1.MarginLeft = 52;
            vm1.MarginRight = 56;
            vm1.SetTocWidth(340, persist: true);
            vm1.IsTocVisible = true;
            vm1.SidePanelTabIndex = 1;
            vm1.ClickToTurnPage = false;
            vm1.ShowHighlights = false;
        }

        // Abrir libro 2 por primera vez: usa los valores por defecto globales, no los del libro 1
        var entry2Init = libRepo.GetByPath(md2)!;
        var ebookOpts2 = entry2Init.EbookSettings?.Clone() ?? EbookReaderSettings.FromDefaults(globalDefaults);
        using (var book2 = EpubBook.OpenDocument(md2))
        using (var vm2 = new EpubReaderViewModel(book2, libRepo, settingsRepo, globalDefaults, loc, 0, () => { }, ebookSettings: ebookOpts2))
        {
            Assert.Equal(0, vm2.ReadingModeIndex);
            Assert.Equal(0, vm2.ThemeIndex);
            Assert.False(vm2.JustifyText);
            Assert.Equal(18, vm2.FontSize);
            vm2.FontSize = 15;
            vm2.ThemeIndex = 1; // Light
        }

        // Reabrir libro 1 desde SQLite: recuerda sus propias opciones
        var reloaded1 = libRepo.GetByPath(md1)!;
        Assert.NotNull(reloaded1.EbookSettings);
        using var book1Again = EpubBook.OpenDocument(md1);
        using var vm1Again = new EpubReaderViewModel(book1Again, libRepo, settingsRepo, globalDefaults, loc, 0, () => { }, ebookSettings: reloaded1.EbookSettings!.Clone());

        Assert.Equal(1, vm1Again.ReadingModeIndex);
        Assert.Equal(2, vm1Again.ThemeIndex);
        Assert.True(vm1Again.JustifyText);
        Assert.Equal(24, vm1Again.FontSize);
        Assert.Equal(1.9, vm1Again.LineHeight, 2);
        Assert.Equal(960, vm1Again.MaxReadingWidth);
        Assert.Equal(40, vm1Again.MarginTop);
        Assert.Equal(44, vm1Again.MarginBottom);
        Assert.Equal(52, vm1Again.MarginLeft);
        Assert.Equal(56, vm1Again.MarginRight);
        Assert.Equal(340, vm1Again.TocWidth);
        Assert.True(vm1Again.IsTocVisible);
        Assert.Equal(1, vm1Again.SidePanelTabIndex);
        Assert.False(vm1Again.ClickToTurnPage);
        Assert.False(vm1Again.ShowHighlights);

        // Reabrir libro 2 desde SQLite: recuerda sus propias opciones
        var reloaded2 = libRepo.GetByPath(md2)!;
        Assert.NotNull(reloaded2.EbookSettings);
        using var book2Again = EpubBook.OpenDocument(md2);
        using var vm2Again = new EpubReaderViewModel(book2Again, libRepo, settingsRepo, globalDefaults, loc, 0, () => { }, ebookSettings: reloaded2.EbookSettings!.Clone());
        Assert.Equal(15, vm2Again.FontSize);
        Assert.Equal(1, vm2Again.ThemeIndex);
    }

    [Fact]
    public void EpubReaderViewModel_RestoresSavedMaxWidthAfterNarrowViewportAndIgnoresDetachReset()
    {
        var readmePath = Path.Combine(_tempDir, "README.md");
        var historyPath = Path.Combine(_tempDir, "HISTORY.md");
        File.WriteAllText(readmePath, "# Readme\n\nContenido largo de prueba para readme.");
        File.WriteAllText(historyPath, "# History\n\nContenido largo de prueba para history.");

        var db = new AppDatabase(Path.Combine(_tempDir, "repro_per_book.db"));
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var loc = new LocalizationService();
        var defaults = settingsRepo.Load();

        libRepo.TouchOpened(readmePath, 1, new ComicImageSettings());
        libRepo.TouchOpened(historyPath, 1, new ComicImageSettings());

        using (var b1 = EpubBook.OpenDocument(readmePath))
        using (var vm1 = new EpubReaderViewModel(b1, libRepo, settingsRepo, defaults, loc, 0, () => { }))
        {
            vm1.UpdateViewportSize(1300, 800);
            vm1.ReadingModeIndex = 1; // Paginated
            vm1.MaxReadingWidth = 1060;
            vm1.JustifyText = true;
            // Simular ComboBox enviando -1 al cerrar/desvincular la vista
            vm1.ReadingModeIndex = -1;
        }

        using (var b2 = EpubBook.OpenDocument(historyPath))
        using (var vm2 = new EpubReaderViewModel(b2, libRepo, settingsRepo, defaults, loc, 0, () => { }))
        {
            vm2.UpdateViewportSize(1300, 800);
            vm2.ReadingModeIndex = 0; // Scroll
            vm2.MaxReadingWidth = 920;
            vm2.JustifyText = false;
        }

        // Reabrir README con viewport inicial estrecho (812px -> 722px) y luego 1300px
        var rEntry = libRepo.GetByPath(readmePath.ToLowerInvariant())!;
        using (var b1Reopen = EpubBook.OpenDocument(readmePath))
        using (var vm1Reopen = new EpubReaderViewModel(b1Reopen, libRepo, settingsRepo, defaults, loc, 0, () => { }, ebookSettings: rEntry.EbookSettings!.Clone()))
        {
            vm1Reopen.UpdateViewportSize(812, 700);
            vm1Reopen.UpdateViewportSize(1300, 800);
            Assert.Equal(1, vm1Reopen.ReadingModeIndex);
            Assert.Equal(1060, vm1Reopen.MaxReadingWidth);
            Assert.True(vm1Reopen.JustifyText);
        }

        // Reabrir HISTORY con viewport inicial estrecho (812px -> 722px) y luego 1300px
        var hEntry = libRepo.GetByPath(historyPath.ToLowerInvariant())!;
        using (var b2Reopen = EpubBook.OpenDocument(historyPath))
        using (var vm2Reopen = new EpubReaderViewModel(b2Reopen, libRepo, settingsRepo, defaults, loc, 0, () => { }, ebookSettings: hEntry.EbookSettings!.Clone()))
        {
            vm2Reopen.UpdateViewportSize(812, 700);
            vm2Reopen.UpdateViewportSize(1300, 800);
            Assert.Equal(0, vm2Reopen.ReadingModeIndex);
            Assert.Equal(920, vm2Reopen.MaxReadingWidth);
            Assert.False(vm2Reopen.JustifyText);
        }
    }

    [Fact]
    public void LibraryViewModel_CollectionsTagsFavoritesStatesSearchAndMultiSelect_Work()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "lib_collections.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();

        var f1 = Path.Combine(_tempDir, "batman_01.cbz");
        var f2 = Path.Combine(_tempDir, "batman_02.cbz");
        var f3 = Path.Combine(_tempDir, "dune.epub");
        File.WriteAllText(f1, "a");
        File.WriteAllText(f2, "b");
        File.WriteAllText(f3, "c");

        libRepo.TouchOpened(f1, 20, new ComicImageSettings(), new ComicMetadata { Title = "Batman Año Uno", Writer = "Frank Miller" });
        libRepo.TouchOpened(f2, 20, new ComicImageSettings(), new ComicMetadata { Title = "Batman El Largo Halloween", Writer = "Jeph Loeb" });
        libRepo.TouchOpened(f3, 10, new ComicImageSettings(), new ComicMetadata { Title = "Dune", Writer = "Frank Herbert" });

        var vm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, null!);
        vm.Refresh();
        Assert.Equal(3, vm.DisplayItems.Count);

        // Crear colección y mover f1 y f2 -> desaparecen de la raíz
        vm.BeginCreateCollectionForPaths([f1, f2]);
        vm.CollectionNameInput = "DC Comics";
        vm.ConfirmCollectionName();

        Assert.Single(vm.DisplayItems.OfType<LibraryCollectionCardViewModel>());
        Assert.Single(vm.DisplayItems.OfType<LibraryCardViewModel>()); // solo Dune en la raíz
        var colVm = vm.DisplayItems.OfType<LibraryCollectionCardViewModel>().Single();
        Assert.Equal("DC Comics", colVm.Name);
        Assert.Equal(2, colVm.ItemCount);

        // Renombrar colección y portada personalizada
        vm.BeginRenameCollection(colVm.Id);
        vm.CollectionNameInput = "Batman Saga";
        vm.ConfirmCollectionName();
        vm.SetCollectionCoverFromBytes(colVm.Id, CreateSamplePngBytes(20, 30));
        colVm = vm.DisplayItems.OfType<LibraryCollectionCardViewModel>().Single();
        Assert.Equal("Batman Saga", colVm.Name);
        Assert.True(colVm.HasCustomCover);

        // Entrar en la colección -> muestra sus 2 obras
        vm.EnterCollection(colVm.Id);
        Assert.True(vm.IsInsideCollection);
        Assert.Equal("Batman Saga", vm.CurrentCollectionName);
        Assert.Equal(2, vm.DisplayItems.Count);

        // Selección múltiple + etiquetas + favorito + estado leído
        vm.SelectAll();
        Assert.Equal(2, vm.SelectedCount);
        var selPaths = vm.GetSelectedFileCards().Select(c => c.FilePath).ToList();
        vm.SetFavoritesForPaths(selPaths, true);
        vm.SetReadingStateForPaths([f1], LibraryReadingState.Read);
        vm.SetReadingStateForPaths([f2], LibraryReadingState.Reading);

        vm.BeginManageTags([f1, f2]);
        vm.NewTagInput = "Clásico";
        vm.AddNewTagChoice();
        vm.ConfirmTags();

        // Volver a Home y probar filtros + búsqueda por todo (autor, etiqueta, colección)
        vm.GoHome();
        Assert.False(vm.IsInsideCollection);

        vm.SearchQuery = "Clásico";
        Assert.Equal(2, vm.DisplayItems.OfType<LibraryCardViewModel>().Count());

        vm.SearchQuery = "Herbert";
        Assert.Single(vm.DisplayItems.OfType<LibraryCardViewModel>());

        vm.SearchQuery = "";
        vm.FavoritesOnly = true;
        Assert.Equal(2, vm.DisplayItems.OfType<LibraryCardViewModel>().Count());

        vm.ReadingStateFilterIndex = 3; // Leídos
        Assert.Single(vm.DisplayItems.OfType<LibraryCardViewModel>());
        Assert.Equal(f1, vm.DisplayItems.OfType<LibraryCardViewModel>().Single().FilePath);

        // Resetear estado de lectura
        vm.SetReadingStateForPaths([f1], LibraryReadingState.Unread);
        Assert.Empty(vm.DisplayItems.OfType<LibraryCardViewModel>());

        // Eliminar colección -> devuelve elementos a la raíz
        vm.FavoritesOnly = false;
        vm.ReadingStateFilterIndex = 0;
        vm.RequestDeleteCollection(colVm.Id);
        vm.ConfirmDeleteCollection();
        Assert.Empty(vm.DisplayItems.OfType<LibraryCollectionCardViewModel>());
        Assert.Equal(3, vm.DisplayItems.OfType<LibraryCardViewModel>().Count());
    }

    [Fact]
    public void LibraryViewModel_ContextMenuRules_RejectsMixedAndMultipleCollections()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "lib_ctx_rules.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();

        var f1 = Path.Combine(_tempDir, "a.cbz");
        var f2 = Path.Combine(_tempDir, "b.cbz");
        File.WriteAllText(f1, "a");
        File.WriteAllText(f2, "b");
        libRepo.TouchOpened(f1, 10, new ComicImageSettings());
        libRepo.TouchOpened(f2, 10, new ComicImageSettings());
        libRepo.CreateCollection("Col 1");
        libRepo.CreateCollection("Col 2");

        var vm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, null!);
        vm.Refresh();

        var cols = vm.DisplayItems.OfType<LibraryCollectionCardViewModel>().ToList();
        var files = vm.DisplayItems.OfType<LibraryCardViewModel>().ToList();
        Assert.Equal(2, cols.Count);
        Assert.Equal(2, files.Count);

        // 1 colección -> permitido
        vm.HandleItemClick(cols[0], ctrl: false, shift: false);
        Assert.True(vm.CanShowContextMenuForSelection());

        // 2 colecciones -> permitido (borrado múltiple)
        vm.HandleItemClick(cols[1], ctrl: true, shift: false);
        Assert.True(vm.CanShowContextMenuForSelection());

        // 1 colección + 1 cómic (mixta) -> sin menú contextual
        vm.HandleItemClick(cols[0], ctrl: false, shift: false);
        vm.HandleItemClick(files[0], ctrl: true, shift: false);
        Assert.False(vm.CanShowContextMenuForSelection());

        // 2 cómics -> permitido
        vm.HandleItemClick(files[0], ctrl: false, shift: false);
        vm.HandleItemClick(files[1], ctrl: true, shift: false);
        Assert.True(vm.CanShowContextMenuForSelection());
    }

    [Fact]
    public async Task ExplorerViewModel_AddFolderToLibraryAsync_AddsAllMatchingFilesToCollection()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "exp_folder_col.db"));
        var explorerRepo = new ExplorerRepository(db);
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        var imgSvc = new ImageProcessingService();
        var coverSvc = new ExplorerCoverService(imgSvc);

        var folderPath = Path.Combine(_tempDir, "SagaFolder");
        Directory.CreateDirectory(folderPath);
        var cbz1 = CreateSampleCbz("vol1.cbz");
        var cbz2 = CreateSampleCbz("vol2.cbz");
        var dest1 = Path.Combine(folderPath, "vol1.cbz");
        var dest2 = Path.Combine(folderPath, "vol2.cbz");
        File.Copy(cbz1, dest1);
        File.Copy(cbz2, dest2);

        var col = libRepo.CreateCollection("Saga");
        var expVm = new ExplorerViewModel(explorerRepo, libRepo, settingsRepo, coverSvc, imgSvc, settings, loc);
        var folderItem = new ExplorerFolderItemViewModel(folderPath, "SagaFolder", DateTime.UtcNow, isBookmarked: false);

        await expVm.AddFolderToLibraryAsync(folderItem, col.Id);

        var entries = libRepo.GetAll();
        Assert.Equal(2, entries.Count);
        Assert.All(entries, e => Assert.Equal(col.Id, e.CollectionId));
    }

    [Fact]
    public async Task ExplorerViewModel_AddSelectedToLibraryInCollectionAsync_AddsSingleFileToCollection()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "exp_file_col.db"));
        var explorerRepo = new ExplorerRepository(db);
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        var imgSvc = new ImageProcessingService();
        var coverSvc = new ExplorerCoverService(imgSvc);

        var folderPath = Path.Combine(_tempDir, "SingleFileFolder");
        Directory.CreateDirectory(folderPath);
        var cbz1 = CreateSampleCbz("single.cbz");
        var dest1 = Path.Combine(folderPath, "single.cbz");
        File.Copy(cbz1, dest1);

        var col = libRepo.CreateCollection("Favoritos");
        var expVm = new ExplorerViewModel(explorerRepo, libRepo, settingsRepo, coverSvc, imgSvc, settings, loc);
        expVm.NavigateTo(folderPath);

        var fileItem = Assert.Single(expVm.DisplayItems.OfType<ExplorerFileItemViewModel>());
        expVm.SelectFile(fileItem, ctrl: false, shift: false, isRightClick: false);

        await expVm.AddSelectedToLibraryInCollectionAsync(col.Id);

        var entry = libRepo.GetByPath(dest1);
        Assert.NotNull(entry);
        Assert.Equal(col.Id, entry!.CollectionId);
        Assert.True(fileItem.IsInLibrary);
    }

    [Fact]
    public void ExplorerViewModel_TypeAheadSelect_SupportsPrefixCyclingAndTimeout()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "exp_typeahead.db"));
        var explorerRepo = new ExplorerRepository(db);
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        var imgSvc = new ImageProcessingService();
        var coverSvc = new ExplorerCoverService(imgSvc);

        var folderPath = Path.Combine(_tempDir, "TypeAheadFolder");
        Directory.CreateDirectory(folderPath);
        Directory.CreateDirectory(Path.Combine(folderPath, "AlphaDir"));
        var sample = CreateSampleCbz("sample_ta.cbz");
        File.Copy(sample, Path.Combine(folderPath, "Asterix.cbz"));
        File.Copy(sample, Path.Combine(folderPath, "Sandman.cbz"));
        File.Copy(sample, Path.Combine(folderPath, "Spider-Man.cbz"));

        var expVm = new ExplorerViewModel(explorerRepo, libRepo, settingsRepo, coverSvc, imgSvc, settings, loc);
        expVm.NavigateTo(folderPath);

        var t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        // Multi-char prefix: "s" -> Sandman.cbz, then "p" -> Spider-Man.cbz
        int idxS = expVm.TypeAheadSelect("s", t0);
        Assert.True(idxS >= 0);
        Assert.Equal("Sandman.cbz", ((ExplorerFileItemViewModel)expVm.DisplayItems[idxS]).Name);

        int idxSp = expVm.TypeAheadSelect("p", t0.AddMilliseconds(200));
        Assert.True(idxSp >= 0);
        Assert.Equal("Spider-Man.cbz", ((ExplorerFileItemViewModel)expVm.DisplayItems[idxSp]).Name);

        // After timeout (>900ms), repeated 'a' cycles AlphaDir -> Asterix.cbz
        int idxA1 = expVm.TypeAheadSelect("a", t0.AddSeconds(2));
        Assert.True(idxA1 >= 0);
        Assert.Equal("AlphaDir", ((ExplorerFolderItemViewModel)expVm.DisplayItems[idxA1]).Name);

        int idxA2 = expVm.TypeAheadSelect("a", t0.AddSeconds(2.2));
        Assert.True(idxA2 >= 0);
        Assert.Equal("Asterix.cbz", ((ExplorerFileItemViewModel)expVm.DisplayItems[idxA2]).Name);
    }

    [Fact]
    public void LibraryViewModel_NestedCollections_HierarchyCoversNavigationAndDelete_Work()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "nested_cols.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();

        var fBat = Path.Combine(_tempDir, "bat.cbz");
        var fSup = Path.Combine(_tempDir, "sup.cbz");
        var fMar = Path.Combine(_tempDir, "spidey.cbz");
        File.WriteAllText(fBat, "a");
        File.WriteAllText(fSup, "b");
        File.WriteAllText(fMar, "c");

        libRepo.TouchOpened(fBat, 10, new ComicImageSettings());
        libRepo.TouchOpened(fSup, 10, new ComicImageSettings());
        libRepo.TouchOpened(fMar, 10, new ComicImageSettings());
        libRepo.UpdateCoverIfMissing(fBat, CreateSamplePngBytes(20, 30));
        libRepo.UpdateCoverIfMissing(fSup, CreateSamplePngBytes(20, 30));

        var dc = libRepo.CreateCollection("DC");
        var marvel = libRepo.CreateCollection("Marvel");
        var batman = libRepo.CreateCollection("Batman", dc.Id);
        var superman = libRepo.CreateCollection("Superman", dc.Id);

        // Mismo nombre permitido bajo padres distintos
        var dcEsp = libRepo.CreateCollection("Especiales", dc.Id);
        var marEsp = libRepo.CreateCollection("Especiales", marvel.Id);
        Assert.NotEqual(dcEsp.Id, marEsp.Id);

        libRepo.SetItemCollection(fBat, batman.Id);
        libRepo.SetItemCollection(fSup, superman.Id);
        libRepo.SetItemCollection(fMar, marEsp.Id);

        // Prevención de ciclos al mover
        Assert.False(libRepo.MoveCollection(dc.Id, dc.Id));
        Assert.False(libRepo.MoveCollection(dc.Id, batman.Id));

        var vm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, null!);
        vm.Refresh();

        // Raíz muestra solo DC y Marvel
        var rootCols = vm.DisplayItems.OfType<LibraryCollectionCardViewModel>().ToList();
        Assert.Equal(2, rootCols.Count);
        var dcCard = rootCols.Single(c => c.Id == dc.Id);
        Assert.Equal(3, dcCard.SubCollectionCount);
        Assert.Equal(2, dcCard.ItemCount);

        // Entrar en DC -> Batman -> migas de pan y GoUp()
        vm.EnterCollection(dc.Id);
        Assert.Single(vm.Breadcrumbs);
        Assert.Equal(3, vm.DisplayItems.OfType<LibraryCollectionCardViewModel>().Count());

        vm.EnterCollection(batman.Id);
        Assert.Equal(2, vm.Breadcrumbs.Count);
        Assert.Equal("DC", vm.Breadcrumbs[0].Label);
        Assert.Equal("Batman", vm.Breadcrumbs[1].Label);
        Assert.Single(vm.DisplayItems.OfType<LibraryCardViewModel>());

        vm.GoUp();
        Assert.Equal(dc.Id, vm.CurrentCollectionId);
        vm.GoUp();
        Assert.Null(vm.CurrentCollectionId);

        // Búsqueda desde raíz encuentra obra dentro de DC > Batman
        vm.SearchQuery = "DC";
        Assert.Contains(vm.DisplayItems.OfType<LibraryCardViewModel>(), c => c.FilePath == fBat);
        vm.SearchQuery = "";

        // Eliminar colección padre DC sube subcolecciones a la raíz sin perder obras
        vm.RequestDeleteCollection(dc.Id);
        vm.ConfirmDeleteCollection();
        Assert.Contains(vm.DisplayItems.OfType<LibraryCollectionCardViewModel>(), c => c.Id == batman.Id);
        Assert.Contains(vm.DisplayItems.OfType<LibraryCollectionCardViewModel>(), c => c.Id == superman.Id);
    }

    [Fact]
    public void EpubBook_GetOrRenderCoverBytes_RendersFirstPageWhenCoverIsMissing()
    {
        var mdPath = Path.Combine(_tempDir, "no_cover.md");
        File.WriteAllText(mdPath, """
            # Prólogo

            En un lugar de la Mancha, de cuyo nombre no quiero acordarme, vivía un hidalgo.
            """);

        using var book = EpubBook.OpenDocument(mdPath);
        Assert.Null(book.CoverBytes);

        byte[]? rendered = book.GetOrRenderCoverBytes();
        Assert.NotNull(rendered);
        Assert.True(rendered!.Length > 100);

        using var bmp = SKBitmap.Decode(rendered);
        Assert.NotNull(bmp);
        Assert.Equal(540, bmp!.Width);
        Assert.Equal(720, bmp.Height);
    }

    [Fact]
    public void EpubReaderViewModel_ChangingMaxReadingWidth_NotifiesActivePanelWidth()
    {
        var mdPath = Path.Combine(_tempDir, "width_notify.md");
        File.WriteAllText(mdPath, "# Título\n\nPárrafo de prueba suficientemente largo para probar el ancho.");

        var db = new AppDatabase(Path.Combine(_tempDir, "width_notify.db"));
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();

        using var book = EpubBook.OpenDocument(mdPath);
        using var vm = new EpubReaderViewModel(book, libRepo, settingsRepo, settings, loc, 0, () => { });

        var changedProps = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not null)
                changedProps.Add(e.PropertyName);
        };

        vm.MaxReadingWidth = 920;

        Assert.Contains(nameof(EpubReaderViewModel.EffectiveColumnWidth), changedProps);
        Assert.Contains(nameof(EpubReaderViewModel.ActivePanelWidth), changedProps);
        Assert.Equal(920, vm.ActivePanelWidth);
    }

    [Fact]
    public void LibraryViewModel_BeginCreateCollectionForMovingCollection_CreatesAndMoves()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "lib_move_new_col.db"));
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();

        var existing = libRepo.CreateCollection("Marvel");
        var vm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, null!);
        vm.Refresh();

        vm.BeginCreateCollectionForMovingCollection(existing.Id);
        Assert.True(vm.IsCollectionNameDialogOpen);

        vm.CollectionNameInput = "Comics";
        vm.ConfirmCollectionName();

        Assert.False(vm.IsCollectionNameDialogOpen);
        var all = vm.Collections;
        var created = Assert.Single(all, c => c.Name == "Comics");
        var moved = Assert.Single(all, c => c.Id == existing.Id);
        Assert.Equal(created.Id, moved.ParentCollectionId);
        Assert.Null(created.ParentCollectionId);
    }

    [Fact]
    public void ReaderAndEpubViewModels_ShowBars_OnlyHidesInFullscreen()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "bars_vis.db"));
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();

        var mdPath = Path.Combine(_tempDir, "bars_vis.md");
        File.WriteAllText(mdPath, "# Título\n\nContenido.");
        using var book = EpubBook.OpenDocument(mdPath);
        using var epubVm = new EpubReaderViewModel(book, libRepo, settingsRepo, settings, loc, 0, () => { });

        Assert.True(epubVm.ShowBars);
        epubVm.SetWindowVisualState(isFullscreen: false, barsHidden: true);
        Assert.True(epubVm.ShowBars);
        epubVm.SetWindowVisualState(isFullscreen: true, barsHidden: false);
        Assert.False(epubVm.ShowBars);
        epubVm.SetWindowVisualState(isFullscreen: false, barsHidden: false);
        Assert.True(epubVm.ShowBars);

        var cbzPath = CreateSampleCbz("bars_vis.cbz");
        var imgSvc = new ImageProcessingService();
        var thumbRepo = new ThumbnailCacheRepository(db);
        using var source = ComicSourceFactory.Open(cbzPath);
        using var readerVm = new ReaderViewModel(source, imgSvc, libRepo, thumbRepo, settings, loc, new ComicImageSettings(), 0, () => { });
        readerVm.SetWindowVisualState(isFullscreen: false, barsHidden: true);
        Assert.True(readerVm.ShowBars);
        readerVm.SetWindowVisualState(isFullscreen: true, barsHidden: false);
        Assert.False(readerVm.ShowBars);
        readerVm.SetWindowVisualState(isFullscreen: false, barsHidden: false);
        Assert.True(readerVm.ShowBars);
    }

    [Fact]
    public async Task WindowsOcrService_And_ReaderViewModel_OcrWorkflow_WorkAndPersist()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "ocr_workflow.db"));
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        var imgSvc = new ImageProcessingService();
        var cbzPath = CreateSampleCbz("ocr_comic.cbz");

        var fakeOcr = new FakeOcrService();
        using var source = ComicSourceFactory.Open(cbzPath);
        using var vm = new ReaderViewModel(
            source, imgSvc, libRepo, thumbRepo, settings, loc,
            new ComicImageSettings(), 0, () => { },
            settingsRepo: settingsRepo, ocrService: fakeOcr);

        vm.MagnifierActive = true;
        vm.ToggleOcrSelection();
        Assert.True(vm.IsOcrSelectionActive);
        Assert.False(vm.MagnifierActive);

        // One-shot mode: turns off selection after crop
        var crop1 = new SKBitmap(100, 40);
        await vm.ProcessOcrCropAsync(crop1);
        Assert.False(vm.IsOcrSelectionActive);
        Assert.True(vm.IsOcrResultOpen);
        Assert.Equal("text-auto", vm.OcrResultText);

        // Changing language re-runs OCR on the same crop and persists
        Assert.True(vm.OcrLanguages.Count >= 2);
        vm.SelectedOcrLanguageIndex = 1;
        await Task.Delay(50);
        Assert.Equal("text-en-us", vm.OcrResultText);
        Assert.Equal("en-US", settingsRepo.Load().OcrLanguageTag);

        // Keep selection mode + OCR TTS settings persist
        vm.OcrKeepSelectionMode = true;
        vm.OcrTtsRate = 3;
        vm.OcrTtsVolume = 85;
        vm.OcrTtsPitch = -10;
        var reloaded = settingsRepo.Load();
        Assert.True(reloaded.OcrKeepSelectionMode);
        Assert.Equal(3, reloaded.OcrTtsRate);
        Assert.Equal(85, reloaded.OcrTtsVolume);
        Assert.Equal(-10, reloaded.OcrTtsPitch);

        vm.ToggleOcrSelection();
        Assert.True(vm.IsOcrSelectionActive);
        var crop2 = new SKBitmap(100, 40);
        await vm.ProcessOcrCropAsync(crop2);
        Assert.True(vm.IsOcrSelectionActive);

        if (OperatingSystem.IsWindows())
        {
            var winOcr = new LupasReader.Services.Ocr.WindowsOcrService();
            var langs = winOcr.GetAvailableLanguages("Sistema");
            Assert.NotEmpty(langs);

            using var textBmp = new SKBitmap(360, 100, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var c = new SKCanvas(textBmp))
            {
                c.Clear(SKColors.White);
                using var font = new SKFont(SKTypeface.Default, 40);
                using var p = new SKPaint { Color = SKColors.Black, IsAntialias = true };
                c.DrawText("HELLO WORLD", 20, 65, font, p);
            }
            var winRes = await winOcr.RecognizeAsync(textBmp, null);
            Assert.True(winRes.Success);
            Assert.Contains("WORLD", winRes.Text, StringComparison.OrdinalIgnoreCase);
            Assert.NotNull(winRes.Regions);
            Assert.NotEmpty(winRes.Regions!);
        }
    }

    [Fact]
    public void ComicPanelDetectorService_DetectsGridAndRespectsMangaOrder()
    {
        var detector = new ComicPanelDetectorService();

        // 2x2 grid with white gutters
        using var bmp = new SKBitmap(400, 600, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(SKColors.White);
            using var p = new SKPaint { Color = SKColors.DarkSlateGray };
            c.DrawRect(20, 20, 160, 260, p);   // Top-Left
            c.DrawRect(220, 20, 160, 260, p);  // Top-Right
            c.DrawRect(20, 320, 160, 260, p);  // Bottom-Left
            c.DrawRect(220, 320, 160, 260, p); // Bottom-Right
        }

        var comicPanels = detector.DetectPanels(bmp, mangaMode: false);
        Assert.Equal(4, comicPanels.Count);
        Assert.True(comicPanels[0].Left < comicPanels[1].Left);
        Assert.True(comicPanels[2].Left < comicPanels[3].Left);

        var mangaPanels = detector.DetectPanels(bmp, mangaMode: true);
        Assert.Equal(4, mangaPanels.Count);
        Assert.True(mangaPanels[0].Left > mangaPanels[1].Left);
        Assert.True(mangaPanels[2].Left > mangaPanels[3].Left);

        // Dark gutter 2-panel vertical split
        using var darkBmp = new SKBitmap(400, 600, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var c = new SKCanvas(darkBmp))
        {
            c.Clear(SKColors.Black);
            using var p = new SKPaint { Color = SKColors.LightGray };
            c.DrawRect(20, 20, 360, 260, p);
            c.DrawRect(20, 320, 360, 260, p);
        }
        var darkPanels = detector.DetectPanels(darkBmp, mangaMode: false);
        Assert.Equal(2, darkPanels.Count);
        Assert.True(darkPanels[0].Top < darkPanels[1].Top);

        // Splash page fallback
        using var splash = new SKBitmap(400, 600, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var c = new SKCanvas(splash))
        {
            c.Clear(SKColors.SteelBlue);
        }
        var splashPanels = detector.DetectPanels(splash, mangaMode: false);
        Assert.Single(splashPanels);
        Assert.Equal(new SKRectI(0, 0, 400, 600), splashPanels[0]);
    }

    [Fact]
    public async Task ReaderViewModel_GuidedView_SavesAndRestoresModesAndNavigatesPanels()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "guided_view.db"));
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var settings = new AppSettings { ViewMode = ViewMode.Double, FitMode = FitMode.Original };
        var loc = new LocalizationService();
        var imgSvc = new ImageProcessingService();

        // Create 2-page CBZ where page 0 has 2 panels
        var cbzPath = Path.Combine(_tempDir, "guided_test.cbz");
        byte[] twoPanelBytes;
        using (var bmp = new SKBitmap(400, 600, SKColorType.Bgra8888, SKAlphaType.Premul))
        {
            using (var c = new SKCanvas(bmp))
            {
                c.Clear(SKColors.White);
                using var p = new SKPaint { Color = SKColors.Navy };
                c.DrawRect(20, 20, 360, 260, p);
                c.DrawRect(20, 320, 360, 260, p);
            }
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 90);
            twoPanelBytes = data.ToArray();
        }
        using (var fs = File.Create(cbzPath))
        using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
        {
            for (int i = 0; i < 2; i++)
            {
                var entry = zip.CreateEntry($"p{i:D2}.png");
                using var es = entry.Open();
                es.Write(twoPanelBytes);
            }
        }

        using var source = ComicSourceFactory.Open(cbzPath);
        using var vm = new ReaderViewModel(
            source, imgSvc, libRepo, thumbRepo, settings, loc,
            new ComicImageSettings(), 0, () => { },
            settingsRepo: settingsRepo, ocrService: new FakeOcrService());

        await vm.RenderCurrentPageAsync();
        vm.SetZoomFromDoubleClick(1.75);

        vm.ToggleGuidedView();
        await Task.Delay(120);

        Assert.True(vm.IsGuidedViewActive);
        Assert.Equal(ViewMode.Single, vm.ViewMode);
        Assert.False(vm.CanSwitchToDoubleOrWebtoon);
        Assert.False(vm.CanChangeFitOrZoom);
        Assert.False(vm.CanZoomManually);
        Assert.Equal(2, vm.TotalPanelsInPage);
        Assert.Equal(0, vm.CurrentPanelIndex);
        Assert.Equal("1 / 2", vm.GuidedPanelLabel);

        vm.NextPanel();
        Assert.Equal(1, vm.CurrentPanelIndex);
        Assert.Equal("2 / 2", vm.GuidedPanelLabel);

        // Persist AutoTts & AutoAdvance
        vm.GuidedViewAutoTts = true;
        vm.GuidedViewAutoAdvance = true;
        var reloaded = settingsRepo.Load();
        Assert.True(reloaded.GuidedViewAutoTts);
        Assert.True(reloaded.GuidedViewAutoAdvance);

        // Exit Guided View restores previous mode/fit/zoom
        vm.ToggleGuidedView();
        Assert.False(vm.IsGuidedViewActive);
        Assert.Equal(ViewMode.Double, vm.ViewMode);
        Assert.Equal(FitMode.Original, vm.FitMode);
        Assert.Equal(1.75, vm.ZoomFactor);
    }

    [Fact]
    public void ReaderViewModel_MapCropRegionsToPage_MapsAndMergesLines()
    {
        var panel = new SKRectI(100, 200, 300, 400); // 200x200
        var regions = new[]
        {
            new LupasReader.Services.Ocr.OcrTextRegion(10, 20, 80, 18),
            new LupasReader.Services.Ocr.OcrTextRegion(12, 42, 76, 18) // close second line in same bubble
        };

        var mapped = ReaderViewModel.MapCropRegionsToPage(regions, panel, 200, 200, 0);
        var merged = Assert.Single(mapped);
        Assert.Equal(110f, merged.Left, 1);
        Assert.Equal(220f, merged.Top, 1);
        Assert.Equal(190f, merged.Right, 1);
        Assert.Equal(260f, merged.Bottom, 1);
    }

    [Fact]
    public void WindowsOcrService_JoinLinesWithParagraphBreaks_SeparatesParagraphs()
    {
        var lines = new (string Text, LupasReader.Services.Ocr.OcrTextRegion? Rect)[]
        {
            ("Primera línea", new(10, 10, 100, 20)),
            ("del primer párrafo.", new(10, 34, 110, 20)), // vGap = 4px (0.2x) -> same paragraph
            ("Segundo párrafo", new(10, 80, 100, 20)),     // vGap = 26px (1.3x) -> new paragraph
            ("Otro bocadillo.", new(220, 80, 90, 20))      // hOverlap <= 0 -> new paragraph
        };

        string joined = LupasReader.Services.Ocr.WindowsOcrService.JoinLinesWithParagraphBreaks(lines);
        string nl = Environment.NewLine;
        Assert.Equal($"Primera línea{nl}del primer párrafo.{nl}{nl}Segundo párrafo{nl}{nl}Otro bocadillo.", joined);
    }

    [Fact]
    public void ReaderViewModel_BuildGuidedSpeechBlocks_GroupsBubblesAndOrdersByMangaMode()
    {
        var panel = new SKRectI(100, 100, 500, 400); // 400x300
        var lines = new LupasReader.Services.Ocr.OcrTextLine[]
        {
            new("Left line 1", new(20, 20, 100, 20)),
            new("Left line 2", new(20, 44, 100, 20)),
            new("Right bubble", new(250, 22, 110, 22))
        };

        var comicBlocks = ReaderViewModel.BuildGuidedSpeechBlocks(lines, panel, 400, 300, 0, mangaMode: false);
        Assert.Equal(2, comicBlocks.Count);
        Assert.Equal("Left line 1 Left line 2", comicBlocks[0].Text);
        Assert.Equal("Right bubble", comicBlocks[1].Text);
        Assert.Equal(120f, comicBlocks[0].PageRect.Left, 1);
        Assert.Equal(120f, comicBlocks[0].PageRect.Top, 1);

        var mangaBlocks = ReaderViewModel.BuildGuidedSpeechBlocks(lines, panel, 400, 300, 0, mangaMode: true);
        Assert.Equal(2, mangaBlocks.Count);
        Assert.Equal("Right bubble", mangaBlocks[0].Text);
        Assert.Equal("Left line 1 Left line 2", mangaBlocks[1].Text);
    }

    [Fact]
    public async Task ReaderViewModel_GetCurrentPageBitmapForActionAsync_AppliesOrSkipsFilters()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "ctx_img_action.db"));
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var settings = new AppSettings { ViewMode = ViewMode.Single };
        var loc = new LocalizationService();
        var imgSvc = new ImageProcessingService();
        var cbzPath = CreateSampleCbz("ctx_img.cbz");

        using var source = ComicSourceFactory.Open(cbzPath);
        using var vm = new ReaderViewModel(
            source, imgSvc, libRepo, thumbRepo, settings, loc,
            new ComicImageSettings { InvertColorsFilter = true }, 0, () => { },
            settingsRepo: settingsRepo, ocrService: new FakeOcrService());

        await vm.RenderCurrentPageAsync();

        using var orig = await vm.GetCurrentPageBitmapForActionAsync(withFilters: false);
        using var filtered = await vm.GetCurrentPageBitmapForActionAsync(withFilters: true);

        Assert.NotNull(orig);
        Assert.NotNull(filtered);
        var origPx = orig!.GetPixel(10, 10);
        var filtPx = filtered!.GetPixel(10, 10);
        Assert.NotEqual(origPx, filtPx);
    }

    [Fact]
    public void ReaderViewModel_GuidedViewLowercaseTts_DefaultsTruePersistsAndTransformsText()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "guided_lowercase.db"));
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        var imgSvc = new ImageProcessingService();
        var cbzPath = CreateSampleCbz("guided_lc.cbz");

        Assert.True(settings.GuidedViewLowercaseTts);

        using var source = ComicSourceFactory.Open(cbzPath);
        using var vm = new ReaderViewModel(
            source, imgSvc, libRepo, thumbRepo, settings, loc,
            new ComicImageSettings(), 0, () => { },
            settingsRepo: settingsRepo, ocrService: new FakeOcrService());

        Assert.True(vm.GuidedViewLowercaseTts);
        Assert.Equal("hola mundo", vm.PrepareTextForOcrTts("  HOLA MUNDO  "));

        vm.GuidedViewLowercaseTts = false;
        Assert.Equal("HOLA MUNDO", vm.PrepareTextForOcrTts("  HOLA MUNDO  "));
        Assert.False(settingsRepo.Load().GuidedViewLowercaseTts);
    }

    [Fact]
    public void ComicPanelDetectorService_HandlesSpeechBubblesTallLayoutsStaggeredAndUnevenPaper()
    {
        var detector = new ComicPanelDetectorService();

        // Test A: 1 tall panel left + 2 stacked panels right (normal vs manga order)
        using (var tallBmp = new SKBitmap(500, 700, SKColorType.Bgra8888, SKAlphaType.Premul))
        {
            using (var c = new SKCanvas(tallBmp))
            {
                c.Clear(SKColors.White);
                using var p = new SKPaint { Color = SKColors.DarkSlateBlue };
                c.DrawRect(20, 20, 210, 660, p);   // tallLeft
                c.DrawRect(260, 20, 220, 315, p);  // topRight
                c.DrawRect(260, 365, 220, 315, p); // bottomRight
            }

            var comic = detector.DetectPanels(tallBmp, mangaMode: false);
            Assert.Equal(3, comic.Count);
            Assert.True(comic[0].Left < comic[1].Left); // tallLeft first
            Assert.True(comic[1].Top < comic[2].Top);   // topRight then bottomRight

            var manga = detector.DetectPanels(tallBmp, mangaMode: true);
            Assert.Equal(3, manga.Count);
            Assert.True(manga[0].Left > manga[2].Left); // topRight, bottomRight, then tallLeft
            Assert.True(manga[0].Top < manga[1].Top);
            Assert.True(manga[1].Left > manga[2].Left);
        }

        // Test B: Panels with large white speech bubbles / white interiors inside black frames
        using (var bubbleBmp = new SKBitmap(500, 700, SKColorType.Bgra8888, SKAlphaType.Premul))
        {
            using (var c = new SKCanvas(bubbleBmp))
            {
                c.Clear(SKColors.White);
                using var frame = new SKPaint { Color = SKColors.Black, Style = SKPaintStyle.Stroke, StrokeWidth = 6 };
                using var fill = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Fill };
                c.DrawRect(30, 30, 440, 290, fill);
                c.DrawRect(30, 30, 440, 290, frame);
                c.DrawRect(30, 360, 440, 310, fill);
                c.DrawRect(30, 360, 440, 310, frame);
            }

            var panels = detector.DetectPanels(bubbleBmp, mangaMode: false);
            Assert.Equal(2, panels.Count);
            Assert.True(panels[0].Top < panels[1].Top);
        }

        // Test C: Staggered / non-guillotine panels (no single straight horizontal or vertical cut)
        using (var staggeredBmp = new SKBitmap(600, 600, SKColorType.Bgra8888, SKAlphaType.Premul))
        {
            using (var c = new SKCanvas(staggeredBmp))
            {
                c.Clear(SKColors.White);
                using var p = new SKPaint { Color = SKColors.DimGray };
                c.DrawRect(20, 20, 260, 340, p);   // Left-top (extends down past y=300)
                c.DrawRect(310, 20, 270, 230, p);  // Right-top
                c.DrawRect(180, 390, 400, 190, p); // Bottom (overlaps X with Left-top)
            }

            var panels = detector.DetectPanels(staggeredBmp, mangaMode: false);
            Assert.Equal(3, panels.Count);
        }

        // Test D: Aged / unevenly lit gray paper (horizontal gradient 230 -> 185) with 2 dark-framed panels
        using (var unevenBmp = new SKBitmap(500, 700, SKColorType.Bgra8888, SKAlphaType.Premul))
        {
            using (var c = new SKCanvas(unevenBmp))
            {
                using var bgPaint = new SKPaint
                {
                    Shader = SKShader.CreateLinearGradient(
                        new SKPoint(0, 0),
                        new SKPoint(500, 0),
                        [new SKColor(230, 230, 230), new SKColor(185, 185, 185)],
                        SKShaderTileMode.Clamp)
                };
                c.DrawRect(0, 0, 500, 700, bgPaint);

                using var frame = new SKPaint { Color = SKColors.Black, Style = SKPaintStyle.Stroke, StrokeWidth = 6 };
                c.DrawRect(30, 30, 440, 290, frame);
                c.DrawRect(30, 360, 440, 310, frame);
            }

            var panels = detector.DetectPanels(unevenBmp, mangaMode: false);
            Assert.Equal(2, panels.Count);
            Assert.True(panels[0].Top < panels[1].Top);
        }
    }

    [Fact]
    public void ComicPanelDetectorService_SampleImage_DetectsTenPanelsInThreeRows()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? samplePath = null;
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "samples", "sample.png");
            if (File.Exists(candidate))
            {
                samplePath = candidate;
                break;
            }
            dir = dir.Parent;
        }
        Assert.NotNull(samplePath);

        using var bmp = SKBitmap.Decode(samplePath!);
        Assert.NotNull(bmp);

        var detector = new ComicPanelDetectorService();

        var panels = detector.DetectPanels(bmp!, mangaMode: false);
        Assert.Equal(10, panels.Count);
        // Row 1: 2 panels (left -> right)
        Assert.True(panels[0].Left < panels[1].Left);
        Assert.True(panels[0].Bottom < panels[2].Top + 20);
        // Row 2: 5 panels (left -> right)
        for (int i = 2; i < 6; i++)
            Assert.True(panels[i].Left < panels[i + 1].Left);
        Assert.True(panels[2].Bottom < panels[7].Top + 20);
        // Row 3: 3 panels (left -> right)
        Assert.True(panels[7].Left < panels[8].Left);
        Assert.True(panels[8].Left < panels[9].Left);

        var mangaPanels = detector.DetectPanels(bmp!, mangaMode: true);
        Assert.Equal(10, mangaPanels.Count);
        // Row 1: right -> left
        Assert.True(mangaPanels[0].Left > mangaPanels[1].Left);
        // Row 2: right -> left
        for (int i = 2; i < 6; i++)
            Assert.True(mangaPanels[i].Left > mangaPanels[i + 1].Left);
        // Row 3: right -> left
        Assert.True(mangaPanels[7].Left > mangaPanels[8].Left);
        Assert.True(mangaPanels[8].Left > mangaPanels[9].Left);
    }

    [Fact]
    public void OcrTextPostProcessor_CleansNoiseDehyphenatesAndNormalizesPunctuation()
    {
        Assert.Equal("", LupasReader.Services.Ocr.OcrTextPostProcessor.CleanLine("|"));
        Assert.Equal("", LupasReader.Services.Ocr.OcrTextPostProcessor.CleanLine("___"));
        Assert.Equal("", LupasReader.Services.Ocr.OcrTextPostProcessor.CleanLine("..."));
        Assert.Equal("HEY?!", LupasReader.Services.Ocr.OcrTextPostProcessor.CleanLine("HEY ?! "));
        Assert.Equal("I AM SORRY.", LupasReader.Services.Ocr.OcrTextPostProcessor.CleanLine("| AM   SORRY ."));

        string joined = LupasReader.Services.Ocr.OcrTextPostProcessor.JoinBlockLinesForSpeech(
        [
            "TRAIN MY SOL-",
            "DIERS NOW !"
        ]);
        Assert.Equal("TRAIN MY SOLDIERS NOW!", joined);
    }

    [Fact]
    public async Task WindowsOcrService_SampleComicPage_RecognizesDialogueInPanels()
    {
        if (!OperatingSystem.IsWindows()) return;

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? samplePath = null;
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "samples", "sample.png");
            if (File.Exists(candidate))
            {
                samplePath = candidate;
                break;
            }
            dir = dir.Parent;
        }
        Assert.NotNull(samplePath);

        using var bmp = SKBitmap.Decode(samplePath!);
        Assert.NotNull(bmp);

        var detector = new ComicPanelDetectorService();
        var panels = detector.DetectPanels(bmp!, mangaMode: false);
        Assert.Equal(10, panels.Count);

        var ocr = new LupasReader.Services.Ocr.WindowsOcrService();
        var langs = ocr.GetAvailableLanguages("System");
        string? enTag = langs.FirstOrDefault(l => l.Tag.StartsWith("en", StringComparison.OrdinalIgnoreCase))?.Tag;

        // Row 1 Panel 1: "HOW IS YOUR LEG?" / "ROXOLANI" / "SOLDIERS"
        var p0 = panels[0];
        using (var crop0 = new SKBitmap(p0.Width, p0.Height, SKColorType.Bgra8888, SKAlphaType.Premul))
        {
            using (var c = new SKCanvas(crop0))
            using (var img = SKImage.FromBitmap(bmp))
                c.DrawImage(img, new SKRect(p0.Left, p0.Top, p0.Right, p0.Bottom), new SKRect(0, 0, p0.Width, p0.Height));

            var res0 = await ocr.RecognizeAsync(crop0, enTag);
            Assert.True(res0.Success);
            Assert.True(
                res0.Text.Contains("LEG", StringComparison.OrdinalIgnoreCase) ||
                res0.Text.Contains("SOLDIERS", StringComparison.OrdinalIgnoreCase) ||
                res0.Text.Contains("ROXOLANI", StringComparison.OrdinalIgnoreCase),
                $"Unexpected OCR text for panel 0: {res0.Text}");
        }

        // Row 3 Panel 2: "HEY?!"
        var p8 = panels[8];
        using (var crop8 = new SKBitmap(p8.Width, p8.Height, SKColorType.Bgra8888, SKAlphaType.Premul))
        {
            using (var c = new SKCanvas(crop8))
            using (var img = SKImage.FromBitmap(bmp))
                c.DrawImage(img, new SKRect(p8.Left, p8.Top, p8.Right, p8.Bottom), new SKRect(0, 0, p8.Width, p8.Height));

            var res8 = await ocr.RecognizeAsync(crop8, enTag);
            Assert.True(res8.Success);
            Assert.Contains("HEY", res8.Text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task WindowsOcrService_OcrSamplePanel2_RecognizesFullSpeechBubbleIncludingAGift()
    {
        if (!OperatingSystem.IsWindows()) return;

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? samplePath = null;
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "samples", "ocr.png");
            if (File.Exists(candidate))
            {
                samplePath = candidate;
                break;
            }
            dir = dir.Parent;
        }
        Assert.NotNull(samplePath);

        using var bmp = SKBitmap.Decode(samplePath!);
        Assert.NotNull(bmp);

        var detector = new ComicPanelDetectorService();
        var panels = detector.DetectPanels(bmp!, mangaMode: false);
        Assert.True(panels.Count >= 5, $"Expected >= 5 panels, got {panels.Count}");

        var ocr = new LupasReader.Services.Ocr.WindowsOcrService();
        var langs = ocr.GetAvailableLanguages("System");
        string? enTag = langs.FirstOrDefault(l => l.Tag.StartsWith("en", StringComparison.OrdinalIgnoreCase))?.Tag;

        var p1 = panels[1];
        using var crop1 = new SKBitmap(p1.Width, p1.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var c = new SKCanvas(crop1))
        using (var img = SKImage.FromBitmap(bmp))
            c.DrawImage(img, new SKRect(p1.Left, p1.Top, p1.Right, p1.Bottom), new SKRect(0, 0, p1.Width, p1.Height));

        var res = await ReaderViewModel.RecognizePanelWithBubbleRefinementAsync(
            ocr, crop1, p1, rotationDeg: 0, mangaMode: false, enTag);
        Assert.Contains("THAT'S A", res, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("MAGNIFICENT", res, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("EMPEROR", res, StringComparison.OrdinalIgnoreCase);
        Assert.True(res.Contains("A GIFT", StringComparison.OrdinalIgnoreCase), $"Full OCR text was: [{res}]");
    }

    [Fact]
    public void OcrModelDiscovery_EmptyFolder_IsNotReady()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ocr_empty_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var inv = LupasReader.Services.Ocr.OcrModelDiscovery.DiscoverModels(dir);
            Assert.False(inv.IsReady);
            Assert.Null(inv.DetModelPath);
            Assert.Empty(inv.RecModels);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void OcrModelDiscovery_DetAndRecModels_DiscoversLanguagesAndDicts()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ocr_models_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "ch_PP-OCRv4_det_infer.onnx"), [1]);
            File.WriteAllBytes(Path.Combine(dir, "en_PP-OCRv3_rec_infer.onnx"), [1]);
            File.WriteAllText(Path.Combine(dir, "en_PP-OCRv3_rec_infer.txt"), "A\nB\n");
            File.WriteAllBytes(Path.Combine(dir, "spanish_rec_v19.onnx"), [1]);
            File.WriteAllText(Path.Combine(dir, "ppocr_keys_es.txt"), "ñ\n");

            var inv = LupasReader.Services.Ocr.OcrModelDiscovery.DiscoverModels(dir);
            Assert.True(inv.IsReady);
            Assert.EndsWith("ch_PP-OCRv4_det_infer.onnx", inv.DetModelPath);
            Assert.Equal(2, inv.RecModels.Count);
            Assert.Contains(inv.RecModels, m => m.Tag == "en" && m.DictPath!.EndsWith("en_PP-OCRv3_rec_infer.txt"));
            Assert.Contains(inv.RecModels, m => m.Tag == "es" && m.DictPath!.EndsWith("ppocr_keys_es.txt"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void OnnxOcrService_DecodeCtcGreedy_CollapsesDuplicatesAndBlanksAndSpace()
    {
        string[] charset = ["H", "E", "L", "O"];
        // numClasses = 6: 0=blank, 1=H, 2=E, 3=L, 4=O, 5=space
        int numClasses = 6;
        int timeSteps = 8;
        float[] logits = new float[timeSteps * numClasses];
        int[] seq = [1, 1, 2, 3, 0, 3, 4, 5]; // H, H(dup), E, L, blank, L, O, space -> "HELLO "
        for (int t = 0; t < timeSteps; t++)
            logits[t * numClasses + seq[t]] = 10f;

        string decoded = LupasReader.Services.Ocr.OnnxOcrService.DecodeCtcGreedy(logits, timeSteps, numClasses, charset);
        Assert.Equal("HELLO ", decoded);
    }

    [Fact]
    public void HybridOcrService_WithoutOnnxModels_FallsBackToWindows()
    {
        var fakeWin = new FakeOcrService();
        var emptyOnnx = new LupasReader.Services.Ocr.OnnxOcrService(() =>
            new LupasReader.Services.Ocr.OcrModelInventory(null, null, [], 0));

        using var hybrid = new LupasReader.Services.Ocr.HybridOcrService(fakeWin, emptyOnnx);
        Assert.True(hybrid.IsWindowsAvailable);
        Assert.False(hybrid.IsOnnxAvailable);
        Assert.False(hybrid.HasMultipleEngines);

        hybrid.ActiveEngine = LupasReader.Services.Ocr.OcrServiceFactory.EngineOnnx;
        Assert.Equal(LupasReader.Services.Ocr.OcrServiceFactory.EngineWindows, hybrid.ActiveEngine);
    }

    [Fact]
    public void SettingsRepository_PersistsOcrEngine()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"settings_ocr_{Guid.NewGuid():N}.db");
        try
        {
            var db = new AppDatabase(dbPath);
            var repo = new SettingsRepository(db);
            var s = repo.Load();
            Assert.Equal("windows", s.OcrEngine);

            s.OcrEngine = "onnx";
            repo.SaveAll(s);

            var reloaded = repo.Load();
            Assert.Equal("onnx", reloaded.OcrEngine);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public void App_ConfigureServices_ResolvesMainWindowAndSettingsViewModels()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"app_di_{Guid.NewGuid():N}.db");
        try
        {
            var sc = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
            App.ConfigureServices(sc);
            sc.AddSingleton(_ => new AppDatabase(dbPath));

            using var sp = sc.BuildServiceProvider();
            var hybrid = sp.GetRequiredService<LupasReader.Services.Ocr.HybridOcrService>();
            var ocr = sp.GetRequiredService<LupasReader.Services.Ocr.IOcrService>();
            var settingsVm = sp.GetRequiredService<SettingsViewModel>();
            var mainVm = sp.GetRequiredService<MainWindowViewModel>();

            Assert.Same(hybrid, ocr);
            Assert.NotNull(settingsVm);
            Assert.NotNull(mainVm);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public void MainWindowViewModel_CloseActiveTab_RestoresPreviouslyVisibleTab()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"tab_hist_{Guid.NewGuid():N}.db");
        try
        {
            var sc = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
            App.ConfigureServices(sc);
            sc.AddSingleton(_ => new AppDatabase(dbPath));

            using var sp = sc.BuildServiceProvider();
            var mainVm = sp.GetRequiredService<MainWindowViewModel>();
            var tab0 = mainVm.ActiveTab!;
            mainVm.NewTab();
            var tab1 = mainVm.ActiveTab!;
            mainVm.NewTab();
            var tab2 = mainVm.ActiveTab!;

            // Switch back to tab0, then to tab2, then close tab2 -> must restore tab0 (not adjacent tab1)
            mainVm.ActivateTab(tab0);
            mainVm.ActivateTab(tab2);
            mainVm.CloseTab(tab2);

            Assert.Same(tab0, mainVm.ActiveTab);
            Assert.Equal(2, mainVm.Tabs.Count);
            Assert.Contains(tab1, mainVm.Tabs);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    private sealed class FakeOcrService : LupasReader.Services.Ocr.IOcrService
    {
        public bool IsSupported => true;

        public IReadOnlyList<LupasReader.Services.Ocr.OcrLanguageOption> GetAvailableLanguages(string systemLanguageLabel) =>
        [
            new("auto", systemLanguageLabel),
            new("en-US", "English (US)")
        ];

        public Task<LupasReader.Services.Ocr.OcrRecognitionResult> RecognizeAsync(SKBitmap bitmap, string? languageTag, CancellationToken ct = default)
            => Task.FromResult(new LupasReader.Services.Ocr.OcrRecognitionResult(true, $"TEXT-{languageTag ?? "auto"}"));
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
