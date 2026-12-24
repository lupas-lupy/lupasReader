using System.IO.Compression;
using System.Text;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Sources;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class SrcMediumFixesTests : IDisposable
{
    private readonly string _tempDir;

    public SrcMediumFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_SrcMed_{Guid.NewGuid():N}");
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

    // ═══════════════════════════════════════════════════════════════
    // SRC-09: PageCacheManager skips caching stale processed bitmaps
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public async Task PageCacheManager_InvalidateDuringProcessing_DoesNotCacheStaleProcessedBitmap()
    {
        using var src = new FakeSource(1);
        using var cache = new PageCacheManager(src, new ImageProcessingService());

        var bmp = await cache.GetPageBitmapAsync(0, autoLevels: true, autoCrop: false);
        Assert.NotNull(bmp);
        bmp!.Release();

        cache.InvalidateProcessedCache();
        var bmp2 = await cache.GetPageBitmapAsync(0, autoLevels: true, autoCrop: false);
        Assert.NotNull(bmp2);
        Assert.NotSame(bmp, bmp2);
        bmp2!.Release();
    }

    // ═══════════════════════════════════════════════════════════════
    // SRC-10 & SRC-14: Atomic export preserves previous target file & sanitizes ZIP paths
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void CbzExportService_SanitizeZipEntryPath_StripsTraversalAndLeadingSlashes()
    {
        Assert.Equal("ch1/001.png", CbzExportService.SanitizeZipEntryPath("/../ch1\\./../001.png", "fallback.png"));
        Assert.Equal("fallback.png", CbzExportService.SanitizeZipEntryPath("../../", "fallback.png"));
    }

    [Fact]
    public async Task Exporters_PreserveExistingDestinationFile_WhenCancelled()
    {
        string cbzOut = Path.Combine(_tempDir, "keep.cbz");
        string epubOut = Path.Combine(_tempDir, "keep.epub");
        string pdfOut = Path.Combine(_tempDir, "keep.pdf");
        byte[] sentinel = Encoding.UTF8.GetBytes("ORIGINAL_FILE_SENTINEL");
        File.WriteAllBytes(cbzOut, sentinel);
        File.WriteAllBytes(epubOut, sentinel);
        File.WriteAllBytes(pdfOut, sentinel);

        using var src = new FakeSource(3);
        var imgProc = new ImageProcessingService();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new CbzExportService(imgProc).ExportAsync(src, new ExportOptions { OutputPath = cbzOut, Format = "webp" }, null, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new EpubExportService(imgProc).ExportAsync(src, new ExportOptions { OutputPath = epubOut, Format = "webp" }, null, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new PdfExportService(imgProc).ExportAsync(src, new ExportOptions { OutputPath = pdfOut, Format = "webp", Threads = 2 }, null, cts.Token));

        Assert.Equal(sentinel, File.ReadAllBytes(cbzOut));
        Assert.Equal(sentinel, File.ReadAllBytes(epubOut));
        Assert.Equal(sentinel, File.ReadAllBytes(pdfOut));
    }

    [Fact]
    public async Task PdfExportService_ParallelWebpExport_ProducesValidPdf()
    {
        using var src = new FakeSource(4);
        string pdfOut = Path.Combine(_tempDir, "parallel.pdf");
        var pdfSvc = new PdfExportService(new ImageProcessingService());

        await pdfSvc.ExportAsync(
            src,
            new ExportOptions { OutputPath = pdfOut, Format = "webp", Threads = 2, Quality = 80 },
            progress: null,
            CancellationToken.None);

        Assert.True(File.Exists(pdfOut));
        byte[] head = File.ReadAllBytes(pdfOut).Take(8).ToArray();
        Assert.StartsWith("%PDF-1.4", Encoding.ASCII.GetString(head));
        Assert.Contains("/FlateDecode", Encoding.ASCII.GetString(File.ReadAllBytes(pdfOut)));
    }

    // ═══════════════════════════════════════════════════════════════
    // SRC-11: ExplorerCoverService classifies md/markdown/txt as Ebook
    // ═══════════════════════════════════════════════════════════════

    [Theory]
    [InlineData("notes.md")]
    [InlineData("readme.markdown")]
    [InlineData("chapter.txt")]
    [InlineData("book.epub")]
    [InlineData("story.fb2.zip")]
    public void ExplorerCoverService_ClassifyFile_IdentifiesTextDocumentsAsEbook(string fileName)
    {
        Assert.Equal(ExplorerFileKind.Ebook, ExplorerCoverService.ClassifyFile(fileName));
        Assert.True(ExplorerCoverService.IsEbookFileForExplorer(fileName));
    }

    // ═══════════════════════════════════════════════════════════════
    // SRC-12: ComicInfoParser keeps metadata with only Year/Publisher/Penciller/Number
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void ComicInfoParser_PreservesMetadataWithOnlyYearAndPublisher()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <ComicInfo>
              <Publisher>Acme Press</Publisher>
              <Year>2024</Year>
              <Number>7</Number>
            </ComicInfo>
            """;
        var meta = ComicInfoParser.Parse(Encoding.UTF8.GetBytes(xml));
        Assert.NotNull(meta);
        Assert.Equal("Acme Press", meta!.Publisher);
        Assert.Equal(2024, meta.Year);
        Assert.Equal("7", meta.Number);
    }

    // ═══════════════════════════════════════════════════════════════
    // SRC-13: ImageProcessingService null/empty/alpha safety
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void ImageProcessingService_HandlesEmptyBitmapsAndPremulAlpha()
    {
        var svc = new ImageProcessingService();

        using var empty = new SKBitmap();
        Assert.Empty(svc.CreateCoverJpeg(empty));
        using var thumbEmpty = svc.CreateThumbnail(empty, 100, 100);
        Assert.Equal(0, thumbEmpty.Width);

        using var premul = new SKBitmap(new SKImageInfo(20, 20, SKColorType.Bgra8888, SKAlphaType.Premul));
        premul.Erase(new SKColor(100, 120, 140, 128));
        using var leveled = svc.ApplyAutoLevels(premul);
        Assert.Equal(SKAlphaType.Unpremul, leveled.AlphaType);
        Assert.Equal(20, leveled.Width);
        Assert.Equal(20, leveled.Height);
    }

    // ═══════════════════════════════════════════════════════════════
    // SRC-15 & SRC-19: ZipComicSource & FolderComicSource filter __MACOSX entries
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void ZipAndFolderSources_IgnoreMacOsMetadataEntries()
    {
        string zipPath = Path.Combine(_tempDir, "mac_test.cbz");
        byte[] png = CreateTinyPngBytes(20, 30, SKColors.Green);
        using (var fs = File.Create(zipPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var e1 = zip.CreateEntry("001.png");
            using (var s = e1.Open()) s.Write(png);
            var mac = zip.CreateEntry("__MACOSX/._001.png");
            using (var s = mac.Open()) s.Write(png);
        }

        using (var zipSrc = new ZipComicSource(zipPath))
        {
            Assert.Single(zipSrc.Pages);
            Assert.Equal("001.png", zipSrc.Pages[0].RelativePath);
        }

        string folder = Path.Combine(_tempDir, "mac_folder");
        string macDir = Path.Combine(folder, "__MACOSX");
        Directory.CreateDirectory(macDir);
        File.WriteAllBytes(Path.Combine(folder, "001.png"), png);
        File.WriteAllBytes(Path.Combine(macDir, "._001.png"), png);

        using (var folderSrc = new FolderComicSource(folder))
        {
            Assert.Single(folderSrc.Pages);
            Assert.Equal("001.png", folderSrc.Pages[0].RelativePath);
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // SRC-20: EpubComicSource.GetPageBytesAsync runs asynchronously and respects cancellation
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public async Task EpubComicSource_GetPageBytesAsync_RespectsCancellation()
    {
        string epubPath = Path.Combine(_tempDir, "img_comic.epub");
        using var src = new FakeSource(3);
        await new EpubExportService(new ImageProcessingService()).ExportAsync(
            src,
            new ExportOptions { OutputPath = epubPath, Format = "png" },
            null,
            CancellationToken.None);

        using var book = EpubBook.OpenDocument(epubPath);
        using var epubSrc = new EpubComicSource(book);
        Assert.Equal(3, epubSrc.Pages.Count);

        var bytes = await epubSrc.GetPageBytesAsync(0);
        Assert.NotNull(bytes);
        Assert.True(bytes!.Length > 0);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => epubSrc.GetPageBytesAsync(0, cts.Token));
    }

    // ═══════════════════════════════════════════════════════════════
    // SRC-21: ComicPanelDetectorService detects stacked panels on tall Webtoon strip
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void ComicPanelDetectorService_DetectsPanelsOnTallWebtoonStrip()
    {
        const int w = 400;
        const int h = 3200; // 8:1 extreme tall strip
        using var bmp = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = false };
            canvas.DrawRect(20, 60, 360, 600, paint);
            canvas.DrawRect(20, 820, 360, 620, paint);
            canvas.DrawRect(20, 1600, 360, 640, paint);
            canvas.DrawRect(20, 2400, 360, 640, paint);
        }

        var panels = new ComicPanelDetectorService().DetectPanels(bmp, mangaMode: false);
        Assert.Equal(4, panels.Count);
        Assert.True(panels[0].Top < panels[1].Top);
        Assert.True(panels[1].Top < panels[2].Top);
        Assert.True(panels[2].Top < panels[3].Top);
    }

    private static byte[] CreateTinyPngBytes(int w, int h, SKColor color)
    {
        using var bmp = new SKBitmap(w, h);
        bmp.Erase(color);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    private sealed class FakeSource : IComicSource
    {
        private readonly byte[] _png;
        public string FilePath => "fake.cbz";
        public IReadOnlyList<ComicPage> Pages { get; }
        public IReadOnlyList<ChapterInfo> Chapters { get; } = [];
        public ComicMetadata? Metadata => null;
        public bool IsSolidStream => false;

        public FakeSource(int pageCount)
        {
            _png = CreateTinyPngBytes(40, 60, SKColors.RoyalBlue);
            Pages = Enumerable.Range(0, pageCount)
                .Select(i => new ComicPage(i, $"{i + 1:D3}.png", $"{i + 1:D3}.png", "", $"{i + 1:D3}.png"))
                .ToList();
        }

        public Task<byte[]?> GetPageBytesAsync(int pageIndex, CancellationToken ct = default)
            => Task.FromResult<byte[]?>(_png);

        public Task<SKBitmap?> DecodePageAsync(int pageIndex, CancellationToken ct = default)
            => Task.FromResult<SKBitmap?>(SKBitmap.Decode(_png));

        public Task<ImageMetadataInfo?> GetPageInfoAsync(int pageIndex, CancellationToken ct = default)
            => Task.FromResult<ImageMetadataInfo?>(new ImageMetadataInfo(40, 60, 32, "PNG"));

        public void Dispose() { }
    }
}
