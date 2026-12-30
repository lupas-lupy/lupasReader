using System.IO;
using System.IO.Compression;
using System.Text;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Sources;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 11 — Cierre de Sección 1 y Sección 3:
/// SRC-18, SRC-14, SRC-15, SRC-16, SRC-17.
/// </summary>
public sealed class Block11SourcesAndCacheTests : IDisposable
{
    private readonly string _tempDir;

    public Block11SourcesAndCacheTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LupasReader_Block11_" + Guid.NewGuid().ToString("N"));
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
            // Best-effort temp cleanup.
        }
    }

    // ── SRC-18: Legacy TAR detection, extension fallback, FileShare.Delete ──

    [Fact]
    public void ComicSourceFactory_DetectsLegacyV7TarHeader_EvenWithWrongExtension()
    {
        string path = Path.Combine(_tempDir, "legacy.cbr");
        byte[] header = new byte[512];
        Encoding.ASCII.GetBytes("001.png").CopyTo(header, 0);
        Encoding.ASCII.GetBytes("0000644\0").CopyTo(header, 100);
        Encoding.ASCII.GetBytes("0000000\0").CopyTo(header, 108);
        Encoding.ASCII.GetBytes("0000000\0").CopyTo(header, 116);
        Encoding.ASCII.GetBytes("00000000010\0").CopyTo(header, 124);
        Encoding.ASCII.GetBytes("00000000000\0").CopyTo(header, 136);
        header[156] = (byte)'0'; // regular file, no ustar magic at 257

        for (int i = 148; i < 156; i++)
            header[i] = (byte)' ';

        long sum = 0;
        foreach (byte b in header)
            sum += b;

        string checksum = Convert.ToString(sum, 8).PadLeft(6, '0') + "\0 ";
        Encoding.ASCII.GetBytes(checksum).CopyTo(header, 148);

        File.WriteAllBytes(path, header);

        Assert.True(ComicSourceFactory.HasValidLegacyTarHeader(header));
        Assert.Equal("tar", ComicSourceFactory.DetectArchiveFormat(path));
    }

    [Fact]
    public void ComicSourceFactory_FallbackToTarByExtension_AndStillDetectsZipRenamedToCbt()
    {
        string plainTar = Path.Combine(_tempDir, "archive.cbt");
        File.WriteAllBytes(plainTar, [1, 2, 3, 4, 5, 6, 7, 8]);
        Assert.Equal("tar", ComicSourceFactory.DetectArchiveFormat(plainTar));

        string zipAsCbt = Path.Combine(_tempDir, "renamed.cbt");
        using (var fs = File.Create(zipAsCbt))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            using var s = zip.CreateEntry("001.txt").Open();
            s.Write("hi"u8);
        }
        Assert.Equal("zip", ComicSourceFactory.DetectArchiveFormat(zipAsCbt));
    }

    [Fact]
    public void ComicSourceFactory_DetectArchiveFormat_AllowsSharedDelete()
    {
        string path = Path.Combine(_tempDir, "shared.cbz");
        using (var fs = File.Create(path))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            using var s = zip.CreateEntry("001.txt").Open();
            s.Write("hi"u8);
        }

        using var holder = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        Assert.Equal("zip", ComicSourceFactory.DetectArchiveFormat(path));
    }

    // ── SRC-14: ComicInfoParser rejects sentinel years (-1, 0, >9999) ──

    [Theory]
    [InlineData("-1", null)]
    [InlineData("0", null)]
    [InlineData("10000", null)]
    [InlineData("2024", 2024)]
    [InlineData("1", 1)]
    [InlineData("9999", 9999)]
    public void ComicInfoParser_ValidatesYearRange(string rawYear, int? expected)
    {
        byte[] xml = Encoding.UTF8.GetBytes($"<ComicInfo><Title>Test</Title><Year>{rawYear}</Year></ComicInfo>");
        var meta = ComicInfoParser.Parse(xml);

        Assert.NotNull(meta);
        Assert.Equal(expected, meta!.Year);
    }

    [Fact]
    public async Task EpubExportService_DoesNotEmitInvalidNegativeYear()
    {
        using var src = new FakeComicSource(CreateSolidPng(16, 16, SKColors.White),
            new ComicMetadata { Title = "Sentinel Year", Year = -1 });
        string outEpub = Path.Combine(_tempDir, "out.epub");
        var svc = new EpubExportService(new ImageProcessingService());

        await svc.ExportAsync(src, new ExportOptions { OutputPath = outEpub, Format = "png" }, null, CancellationToken.None);

        using var zip = ZipFile.OpenRead(outEpub);
        var opfEntry = zip.Entries.First(e => e.FullName.EndsWith(".opf", StringComparison.OrdinalIgnoreCase));
        using var reader = new StreamReader(opfEntry.Open(), Encoding.UTF8);
        string opf = await reader.ReadToEndAsync();

        Assert.DoesNotContain("<dc:date>-1</dc:date>", opf, StringComparison.Ordinal);
        Assert.DoesNotContain("<dc:date>", opf, StringComparison.Ordinal);
    }

    // ── SRC-15: RenderGrayscale clears canvas to white for transparent dark pages ──

    [Fact]
    public void ComicPanelDetectorService_DetectsDarkPanelsOnTransparentBackground()
    {
        using var bmp = new SKBitmap(400, 600, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.Transparent);
            using var darkPaint = new SKPaint { Color = new SKColor(20, 20, 25, 255) };
            canvas.DrawRect(new SKRect(20, 20, 380, 260), darkPaint);
            canvas.DrawRect(new SKRect(20, 320, 380, 560), darkPaint);
        }

        var detector = new ComicPanelDetectorService();
        var panels = detector.DetectPanels(bmp, mangaMode: false);

        Assert.True(panels.Count >= 2, $"Se esperaban al menos 2 paneles oscuros sobre fondo transparente, se detectaron {panels.Count}.");
    }

    // ── SRC-16: WaitForMetadataAsync propagates caller cancellation ──

    [Fact]
    public async Task SharpCompressComicSource_WaitForMetadataAsync_ThrowsWhenCallerCancelled()
    {
        string tarPath = Path.Combine(_tempDir, "empty.tar");
        byte[] tarData = new byte[1024];
        File.WriteAllBytes(tarPath, tarData);

        using var source = new TarComicSource(tarPath);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.WaitForMetadataAsync(cts.Token));
    }

    // ── SRC-17: PageCacheManager tracks processed flags and honors IsDisposed ──

    [Fact]
    public async Task PageCacheManager_TracksAutoLevelsAndAutoCropFlagsIndependently()
    {
        // Image with wide white border around a dark center square so AutoCrop changes dimensions,
        // while AutoLevels keeps the original dimensions.
        using var bmp = new SKBitmap(100, 100, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { Color = new SKColor(40, 60, 80, 255) };
            canvas.DrawRect(new SKRect(25, 25, 75, 75), paint);
        }

        using var encoded = bmp.Encode(SKEncodedImageFormat.Png, 100);
        using var source = new FakeComicSource(encoded.ToArray(), null);
        using var cache = new PageCacheManager(source, new ImageProcessingService());

        var levelsOnly = await cache.GetPageBitmapAsync(0, autoLevels: true, autoCrop: false);
        Assert.NotNull(levelsOnly);
        try
        {
            Assert.Equal(100, levelsOnly!.Width);
            Assert.Equal(100, levelsOnly.Height);

            var cropOnly = await cache.GetPageBitmapAsync(0, autoLevels: false, autoCrop: true);
            Assert.NotNull(cropOnly);
            try
            {
                Assert.NotSame(levelsOnly, cropOnly);
                Assert.True(cropOnly!.Width < 100 || cropOnly.Height < 100,
                    $"AutoCrop debería recortar los márgenes blancos, pero quedó en {cropOnly.Width}x{cropOnly.Height}.");
            }
            finally
            {
                cropOnly?.Release();
            }
        }
        finally
        {
            levelsOnly.Release();
        }
    }

    [Fact]
    public async Task PageCacheManager_ReturnsNullAfterDispose()
    {
        using var source = new FakeComicSource(CreateSolidPng(32, 32, SKColors.Red), null);
        var cache = new PageCacheManager(source, new ImageProcessingService());
        cache.Dispose();

        var result = await cache.GetPageBitmapAsync(0, autoLevels: true, autoCrop: true);
        Assert.Null(result);
    }

    private static byte[] CreateSolidPng(int width, int height, SKColor color)
    {
        using var bmp = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(color);
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private sealed class FakeComicSource : IComicSource
    {
        private readonly byte[] _pngBytes;

        public FakeComicSource(byte[] pngBytes, ComicMetadata? metadata)
        {
            _pngBytes = pngBytes;
            Metadata = metadata;
            Pages = [new ComicPage(0, "001.png", "001.png", "", "")];
        }

        public string FilePath => "fake.cbz";
        public string DisplayName => "Fake";
        public IReadOnlyList<ComicPage> Pages { get; }
        public IReadOnlyList<ChapterInfo> Chapters { get; } = [];
        public ComicMetadata? Metadata { get; }
        public bool IsSolidStream => false;

        public Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default)
            => Task.FromResult<byte[]?>(_pngBytes);

        public Task<SKBitmap?> DecodePageAsync(int index, CancellationToken ct = default)
            => Task.FromResult<SKBitmap?>(SKBitmap.Decode(_pngBytes));

        public Task<ImageMetadataInfo?> GetPageInfoAsync(int index, CancellationToken ct = default)
            => Task.FromResult<ImageMetadataInfo?>(ComicSourceHelpers.IdentifyImage(_pngBytes));

        public byte[]? GetComicInfoXmlBytes() => null;
        public Task WaitForMetadataAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Dispose() { }
    }
}
