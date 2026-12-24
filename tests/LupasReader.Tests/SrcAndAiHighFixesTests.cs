using System.IO.Compression;
using System.Reflection;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Ocr;
using LupasReader.Services.Sources;
using LupasReader.Services.Translation;
using SharpCompress.Archives;
using SharpCompress.Readers;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class SrcAndAiHighFixesTests : IDisposable
{
    private readonly string _tempDir;

    public SrcAndAiHighFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_SrcAiHigh_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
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
    // SRC-03 & SRC-04: SharedBitmap & PageCacheManager concurrency
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void SharedBitmap_SupportsInitialRefCountAndPreventsUnderflow()
    {
        Assert.Throws<ArgumentNullException>(() => new SharedBitmap(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SharedBitmap(CreateBitmap(4, 4, SKColors.Red), initialRefCount: 0));

        var raw = CreateBitmap(10, 12, SKColors.Blue);
        var shared = new SharedBitmap(raw, initialRefCount: 2);
        Assert.NotNull(shared.Bitmap);

        shared.Release();
        Assert.NotNull(shared.Bitmap);
        Assert.True(shared.TryAddRef());
        shared.Release();
        shared.Release();
        Assert.Null(shared.Bitmap);
        Assert.False(shared.TryAddRef());

        // Extra Release calls must be safe no-ops without underflow.
        shared.Release();
        shared.Release();
        Assert.False(shared.TryAddRef());
        Assert.Null(shared.Bitmap);
    }

    [Fact]
    public async Task PageCacheManager_ConcurrentAccessInvalidateAndDispose_AreRaceFree()
    {
        using var source = new DelayedFakeComicSource(pageCount: 6, width: 32, height: 32);
        using var cache = new PageCacheManager(source, new ImageProcessingService());

        var tasks = new List<Task>();
        for (int i = 0; i < 12; i++)
        {
            int idx = i % 6;
            bool process = i % 2 == 0;
            tasks.Add(Task.Run(async () =>
            {
                for (int round = 0; round < 6; round++)
                {
                    var bmp = await cache.GetPageBitmapAsync(idx, autoLevels: process, autoCrop: process);
                    if (bmp is not null)
                    {
                        Assert.NotNull(bmp.Bitmap);
                        Assert.Equal(32, bmp.Width);
                        bmp.Release();
                    }

                    if (round == 2)
                        cache.InvalidateProcessedCache();
                }
            }));
        }

        cache.StartPrecache(0, 5, autoLevels: true, autoCrop: false);
        await Task.Delay(25);
        cache.Dispose();
        // Second Dispose is idempotent.
        cache.Dispose();

        await Task.WhenAll(tasks);

        Assert.Null(await cache.GetPageBitmapAsync(0, autoLevels: false, autoCrop: false));
    }

    // ═══════════════════════════════════════════════════════════════
    // SRC-05: Per-page rotation overrides in export
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public async Task ExportServices_ApplyPerPageRotationOverridesInsteadOfGlobalOnly()
    {
        var imgProc = new ImageProcessingService();
        byte[] landscape = EncodePng(CreateBitmap(20, 10, SKColors.Green));

        var filters = new ComicImageSettings
        {
            Rotation = 0,
            PageRotations = new Dictionary<int, int> { [1] = 90 }
        };

        // Direct ProcessForExport override semantics (page 1 overrides 0 -> 90; page 0 stays 0).
        var directOpts = new ExportOptions
        {
            Format = "png",
            Quality = 90,
            ScaleMode = "original",
            Filters = filters,
            OutputPath = Path.Combine(_tempDir, "unused.cbz")
        };

        using (var p0 = SKBitmap.Decode(imgProc.ProcessForExport(landscape, directOpts, pageIndex: 0)))
        using (var p1 = SKBitmap.Decode(imgProc.ProcessForExport(landscape, directOpts, pageIndex: 1)))
        {
            Assert.NotNull(p0);
            Assert.NotNull(p1);
            Assert.Equal((20, 10), (p0!.Width, p0.Height));
            Assert.Equal((10, 20), (p1!.Width, p1.Height));
        }

        // Override should replace global Rotation (not add 90 + 90 = 180).
        var overrideGlobalOpts = new ExportOptions
        {
            Format = "png",
            Quality = 90,
            ScaleMode = "original",
            Filters = new ComicImageSettings
            {
                Rotation = 90,
                PageRotations = new Dictionary<int, int> { [0] = 0 }
            },
            OutputPath = Path.Combine(_tempDir, "unused2.cbz")
        };
        using (var p0Override = SKBitmap.Decode(imgProc.ProcessForExport(landscape, overrideGlobalOpts, pageIndex: 0)))
        {
            Assert.NotNull(p0Override);
            Assert.Equal((20, 10), (p0Override!.Width, p0Override.Height));
        }

        using var src = new InMemoryComicSource([landscape, landscape]);

        // CBZ export
        string cbzPath = Path.Combine(_tempDir, "rotated.cbz");
        await new CbzExportService(imgProc).ExportAsync(
            src,
            new ExportOptions { Format = "png", Quality = 90, ScaleMode = "original", Filters = filters, OutputPath = cbzPath },
            progress: null,
            ct: CancellationToken.None);
        using (var cbz = new ZipComicSource(cbzPath))
        {
            var i0 = await cbz.GetPageInfoAsync(0);
            var i1 = await cbz.GetPageInfoAsync(1);
            Assert.Equal((20, 10), (i0!.Width, i0.Height));
            Assert.Equal((10, 20), (i1!.Width, i1.Height));
        }

        // EPUB export
        string epubPath = Path.Combine(_tempDir, "rotated.epub");
        await new EpubExportService(imgProc).ExportAsync(
            src,
            new ExportOptions { Format = "png", Quality = 90, ScaleMode = "original", Filters = filters, OutputPath = epubPath },
            progress: null,
            ct: CancellationToken.None);
        using (var book = EpubBook.OpenDocument(epubPath))
        using (var epubSrc = new EpubComicSource(book))
        {
            var i0 = await epubSrc.GetPageInfoAsync(0);
            var i1 = await epubSrc.GetPageInfoAsync(1);
            Assert.Equal((20, 10), (i0!.Width, i0.Height));
            Assert.Equal((10, 20), (i1!.Width, i1.Height));
        }

        // PDF export (verify page media boxes via PDF text)
        string pdfPath = Path.Combine(_tempDir, "rotated.pdf");
        await new PdfExportService(imgProc).ExportAsync(
            src,
            new ExportOptions { Format = "png", Quality = 90, ScaleMode = "original", Filters = filters, OutputPath = pdfPath },
            progress: null,
            ct: CancellationToken.None);
        string pdfText = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(pdfPath));
        Assert.Contains("/MediaBox [0 0 20 10]", pdfText);
        Assert.Contains("/MediaBox [0 0 10 20]", pdfText);
    }

    // ═══════════════════════════════════════════════════════════════
    // SRC-06: EpubComicSource RelativePath & Folder ordering
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void EpubComicSource_SetsRelativePathAndFolderProperlyForChapters()
    {
        string epubPath = Path.Combine(_tempDir, "manga.epub");
        byte[] imgBytes = EncodePng(CreateBitmap(12, 16, SKColors.White));

        using (var fs = File.Create(epubPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipText(zip, "mimetype", "application/epub+zip");
            WriteZipText(zip, "META-INF/container.xml", """
                <?xml version="1.0"?>
                <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                  <rootfiles>
                    <rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/>
                  </rootfiles>
                </container>
                """);
            WriteZipText(zip, "OEBPS/content.opf", """
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="uid">
                  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                    <dc:identifier id="uid">urn:uuid:test-manga</dc:identifier>
                    <dc:title>Test Manga</dc:title>
                    <dc:language>en</dc:language>
                  </metadata>
                  <manifest>
                    <item id="i1" href="images/ch1/001.png" media-type="image/png"/>
                    <item id="i2" href="images/ch1/002.png" media-type="image/png"/>
                    <item id="i3" href="images/ch2/001.png" media-type="image/png"/>
                    <item id="p1" href="pages/p1.xhtml" media-type="application/xhtml+xml"/>
                    <item id="p2" href="pages/p2.xhtml" media-type="application/xhtml+xml"/>
                    <item id="p3" href="pages/p3.xhtml" media-type="application/xhtml+xml"/>
                  </manifest>
                  <spine>
                    <itemref idref="p1"/>
                    <itemref idref="p2"/>
                    <itemref idref="p3"/>
                  </spine>
                </package>
                """);
            WriteZipText(zip, "OEBPS/pages/p1.xhtml", "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><img src=\"../images/ch1/001.png\"/></body></html>");
            WriteZipText(zip, "OEBPS/pages/p2.xhtml", "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><img src=\"../images/ch1/002.png\"/></body></html>");
            WriteZipText(zip, "OEBPS/pages/p3.xhtml", "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><img src=\"../images/ch2/001.png\"/></body></html>");
            WriteZipBytes(zip, "OEBPS/images/ch1/001.png", imgBytes);
            WriteZipBytes(zip, "OEBPS/images/ch1/002.png", imgBytes);
            WriteZipBytes(zip, "OEBPS/images/ch2/001.png", imgBytes);
        }

        using var book = EpubBook.OpenDocument(epubPath);
        using var src = new EpubComicSource(book);

        Assert.Equal(3, src.Pages.Count);
        Assert.Equal(2, src.Chapters.Count);
        Assert.Equal("OEBPS/images/ch1/001.png", src.Pages[0].RelativePath);
        Assert.Equal("OEBPS/images/ch1", src.Pages[0].Folder);
        Assert.Equal("OEBPS/images/ch2/001.png", src.Pages[2].RelativePath);
        Assert.Equal("OEBPS/images/ch2", src.Pages[2].Folder);
    }

    // ═══════════════════════════════════════════════════════════════
    // SRC-07: SharpCompressComicSource archive disposal guarantees
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void SharpCompressComicSource_DisposesArchiveOnConstructorThrowAndForSolidArchives()
    {
        // 1. Constructor throws while enumerating Entries -> archive MUST be disposed.
        int throwArchiveDisposed = 0;
        var throwingArchive = CreateArchiveProxy(
            isSolid: false,
            getEntries: () => throw new InvalidOperationException("Corrupt archive entries"),
            onDispose: () => throwArchiveDisposed++);

        Assert.Throws<InvalidOperationException>(() => new ProxySharpCompressSource("corrupt.cb7", throwingArchive));
        Assert.Equal(1, throwArchiveDisposed);

        // 2. Solid archive -> initial archive MUST be disposed immediately after indexing.
        int solidArchiveDisposed = 0;
        var solidArchive = CreateArchiveProxy(
            isSolid: true,
            getEntries: () => Array.Empty<IArchiveEntry>(),
            onDispose: () => solidArchiveDisposed++);

        using var solidSource = new ProxySharpCompressSource("solid.cb7", solidArchive);
        Assert.True(solidSource.IsSolidStream);
        Assert.Equal(1, solidArchiveDisposed);
    }

    // ═══════════════════════════════════════════════════════════════
    // SRC-08: ComicPanelDetectorService fallback mask
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void ComicPanelDetectorService_BorderlessPanelsFallback_RecoversMultiplePanels()
    {
        // Draw 4 borderless textured panels separated by crisp white gutters inside a white page.
        // Without a closed outer frame, FloodFillGutters leaves a single/empty region or relies on
        // projection valleys fallback; passing activeMask = isContent preserves all 4 panels.
        using var bmp = new SKBitmap(800, 1000, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.White);
            using var fill = new SKPaint { Style = SKPaintStyle.Fill };
            SKRect[] rects =
            [
                new(30, 30, 380, 470),
                new(420, 30, 770, 470),
                new(30, 520, 380, 960),
                new(420, 520, 770, 960)
            ];
            foreach (var r in rects)
            {
                fill.Color = new SKColor(50, 60, 80);
                canvas.DrawRect(r, fill);
                // Add inner contrast so adaptive thresholding clearly flags panel interiors.
                fill.Color = new SKColor(220, 220, 220);
                canvas.DrawRect(new SKRect(r.Left + 30, r.Top + 30, r.Right - 30, r.Bottom - 30), fill);
                fill.Color = new SKColor(30, 30, 30);
                canvas.DrawRect(new SKRect(r.Left + 70, r.Top + 70, r.Right - 70, r.Bottom - 70), fill);
            }
        }

        var detector = new ComicPanelDetectorService();
        var panels = detector.DetectPanels(bmp, mangaMode: false);
        Assert.Equal(4, panels.Count);
    }

    // ═══════════════════════════════════════════════════════════════
    // AI-02: Transitive reading-order box sort
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void OnnxOcrService_SortBoxesReadingOrder_HandlesAdversarialStaggeredBoxes()
    {
        var boxes = new List<SKRectI>();
        for (int i = 0; i < 40; i++)
        {
            int left = (i % 5) * 100;
            int top = i * 9; // Deliberately creates overlapping vertical chains that break non-transitive comparators.
            boxes.Add(new SKRectI(left, top, left + 80, top + 20));
        }

        var sorted = OnnxOcrService.SortBoxesReadingOrder(boxes);
        Assert.Equal(boxes.Count, sorted.Count);
    }

    // ═══════════════════════════════════════════════════════════════
    // AI-03: OnnxTranslationService dispose & gate safety
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public async Task OnnxTranslationService_DisposeAndUnload_AreThreadSafeAndIdempotent()
    {
        var service = new OnnxTranslationService();
        service.UnloadCurrentModel();
        service.Dispose();
        // Second Dispose and post-dispose UnloadCurrentModel must not throw.
        service.Dispose();
        service.UnloadCurrentModel();

        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            service.TranslateAsync(new TranslationRequest("hello")));

        // Stress concurrent UnloadCurrentModel and Dispose on fresh instance.
        var service2 = new OnnxTranslationService();
        var workers = Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() =>
            {
                for (int i = 0; i < 20; i++)
                    service2.UnloadCurrentModel();
            }))
            .Append(Task.Run(() =>
            {
                Thread.Sleep(2);
                service2.Dispose();
            }))
            .ToArray();

        await Task.WhenAll(workers);
    }

    // ═══════════════════════════════════════════════════════════════
    // AI-04: WindowsOcrService runs off the caller STA thread
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public async Task WindowsOcrService_RecognizeAsync_HandlesEmptyCancelledAndRunsOffStaThread()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var ocr = new WindowsOcrService();
        using var empty = new SKBitmap(0, 0);
        Assert.False((await ocr.RecognizeAsync(empty, "en")).Success);

        using var valid = CreateBitmap(420, 120, SKColors.White);
        using (var canvas = new SKCanvas(valid))
        using (var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true })
        using (var font = new SKFont(SKTypeface.FromFamilyName("Arial", SKFontStyle.Bold) ?? SKTypeface.Default, 36))
        {
            canvas.DrawText("HELLO WORLD", 210, 72, SKTextAlign.Center, font, paint);
        }

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            OperatingSystem.IsWindows() ? ocr.RecognizeAsync(valid, "en", cts.Token) : Task.FromCanceled<OcrRecognitionResult>(cts.Token));

        // Invoke from an explicit STA thread and ensure continuation doesn't require staying on that STA thread.
        OcrRecognitionResult? result = null;
        int staThreadId = 0;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            if (!OperatingSystem.IsWindows()) return;
            staThreadId = Environment.CurrentManagedThreadId;
            try
            {
                result = ocr.RecognizeAsync(valid, "en").GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Contains("HELLO", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(0, staThreadId);
    }

    // ═══════════════════════════════════════════════════════════════
    // AI-05: TranslationModelDiscovery validates .onnx_data & non-empty files
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void TranslationModelDiscovery_RequiresExternalOnnxDataAndNonEmptyFiles()
    {
        string root = Path.Combine(_tempDir, "translations");
        Directory.CreateDirectory(root);

        // 1. NLLB-200 1.3B without .onnx_data -> rejected.
        string nllbDir = Path.Combine(root, "nllb-200-distilled-1.3B");
        Directory.CreateDirectory(nllbDir);
        File.WriteAllBytes(Path.Combine(nllbDir, "encoder_model.onnx"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(nllbDir, "decoder_model_merged.onnx"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(nllbDir, "sentencepiece.bpe.model"), [1]);
        File.WriteAllText(Path.Combine(nllbDir, "tokenizer.json"), "{}");
        File.WriteAllText(Path.Combine(nllbDir, "config.json"), "{}");
        Assert.Empty(TranslationModelDiscovery.DiscoverModels(root).Models);

        // 2. Empty (0-byte) .onnx_data -> still rejected.
        File.WriteAllBytes(Path.Combine(nllbDir, "encoder_model.onnx_data"), []);
        File.WriteAllBytes(Path.Combine(nllbDir, "decoder_model_merged.onnx_data"), [1]);
        Assert.Empty(TranslationModelDiscovery.DiscoverModels(root).Models);

        // 3. Non-empty .onnx_data -> accepted.
        File.WriteAllBytes(Path.Combine(nllbDir, "encoder_model.onnx_data"), [1, 2]);
        Assert.Single(TranslationModelDiscovery.DiscoverModels(root).Models);

        // 4. Opus-MT with 0-byte vocab.json or config.json -> rejected.
        string opusDir = Path.Combine(root, "opus-mt-es-en");
        Directory.CreateDirectory(opusDir);
        File.WriteAllBytes(Path.Combine(opusDir, "encoder_model_quantized.onnx"), [1]);
        File.WriteAllBytes(Path.Combine(opusDir, "decoder_model_merged_quantized.onnx"), [1]);
        File.WriteAllBytes(Path.Combine(opusDir, "source.spm"), [1]);
        File.WriteAllBytes(Path.Combine(opusDir, "vocab.json"), []); // empty
        File.WriteAllText(Path.Combine(opusDir, "config.json"), "{}");
        Assert.DoesNotContain(TranslationModelDiscovery.DiscoverModels(root).Models, m => m.Descriptor.Id == "es-en");

        File.WriteAllText(Path.Combine(opusDir, "vocab.json"), "{}");
        File.WriteAllBytes(Path.Combine(opusDir, "config.json"), []); // empty
        Assert.DoesNotContain(TranslationModelDiscovery.DiscoverModels(root).Models, m => m.Descriptor.Id == "es-en");
    }

    // ═══════════════════════════════════════════════════════════════
    // Helpers
    // ═══════════════════════════════════════════════════════════════

    private static SKBitmap CreateBitmap(int w, int h, SKColor color)
    {
        var bmp = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        bmp.Erase(color);
        return bmp;
    }

    private static byte[] EncodePng(SKBitmap bmp)
    {
        using (bmp)
        using (var img = SKImage.FromBitmap(bmp))
        using (var data = img.Encode(SKEncodedImageFormat.Png, 100))
            return data.ToArray();
    }

    private static void WriteZipText(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
        using var sw = new StreamWriter(entry.Open(), new System.Text.UTF8Encoding(false));
        sw.Write(text);
    }

    private static void WriteZipBytes(ZipArchive zip, string name, byte[] bytes)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
        using var s = entry.Open();
        s.Write(bytes);
    }

    private sealed class DelayedFakeComicSource(int pageCount, int width, int height) : IComicSource
    {
        public string FilePath => "fake.cbz";
        public IReadOnlyList<ComicPage> Pages { get; } = Enumerable.Range(0, pageCount)
            .Select(i => new ComicPage(i, $"{i:000}.png", $"{i:000}.png", "", $"{i:000}.png"))
            .ToList();
        public IReadOnlyList<ChapterInfo> Chapters { get; } = [];
        public ComicMetadata? Metadata => null;
        public bool IsSolidStream => false;

        public Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default)
            => Task.FromResult<byte[]?>(null);

        public async Task<SKBitmap?> DecodePageAsync(int index, CancellationToken ct = default)
        {
            await Task.Delay(5, ct).ConfigureAwait(false);
            return CreateBitmap(width, height, SKColors.SteelBlue);
        }

        public Task<ImageMetadataInfo?> GetPageInfoAsync(int index, CancellationToken ct = default)
            => Task.FromResult<ImageMetadataInfo?>(new ImageMetadataInfo(width, height, 32, "PNG"));

        public void Dispose() { }
    }

    private sealed class InMemoryComicSource(IReadOnlyList<byte[]> pages) : IComicSource
    {
        public string FilePath => "mem.cbz";
        public IReadOnlyList<ComicPage> Pages { get; } = Enumerable.Range(0, pages.Count)
            .Select(i => new ComicPage(i, $"{i + 1:000}.png", $"{i + 1:000}.png", "", $"{i + 1:000}.png"))
            .ToList();
        public IReadOnlyList<ChapterInfo> Chapters { get; } = [];
        public ComicMetadata? Metadata => null;
        public bool IsSolidStream => false;

        public Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default)
            => Task.FromResult<byte[]?>(pages[index]);

        public Task<SKBitmap?> DecodePageAsync(int index, CancellationToken ct = default)
            => Task.FromResult<SKBitmap?>(SKBitmap.Decode(pages[index]));

        public Task<ImageMetadataInfo?> GetPageInfoAsync(int index, CancellationToken ct = default)
            => Task.FromResult(ComicSourceHelpers.IdentifyImage(pages[index]));

        public void Dispose() { }
    }

    private sealed class ProxySharpCompressSource(string filePath, IArchive archive)
        : SharpCompressComicSource(filePath, archive)
    {
        protected override IReader OpenSequentialReader(Stream stream)
            => throw new NotSupportedException();
    }

    private static IArchive CreateArchiveProxy(bool isSolid, Func<object> getEntries, Action onDispose)
    {
        var proxy = DispatchProxy.Create<IArchive, ArchiveDispatchProxy>();
        var handler = (ArchiveDispatchProxy)(object)proxy;
        handler.IsSolid = isSolid;
        handler.GetEntries = getEntries;
        handler.OnDispose = onDispose;
        return proxy;
    }

    private class ArchiveDispatchProxy : DispatchProxy
    {
        public bool IsSolid { get; set; }
        public Func<object>? GetEntries { get; set; }
        public Action? OnDispose { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            return targetMethod?.Name switch
            {
                "get_IsSolid" => IsSolid,
                "get_Entries" => GetEntries?.Invoke(),
                "Dispose" => InvokeDispose(),
                _ => throw new NotSupportedException($"Unexpected IArchive call: {targetMethod?.Name}")
            };
        }

        private object? InvokeDispose()
        {
            OnDispose?.Invoke();
            return null;
        }
    }
}
