using System.IO.Compression;
using System.Text;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Sources;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 5 (Secciones 1 y 3 — Seguridad/Plataforma e Imagen/Fuentes):
/// - SEC-09: Límite acumulado multi-entrada en ZIP y aplanado seguro de carpetas de diccionarios.
/// - SEC-10: ReadBoundedLineAsync acota el tamaño de línea IPC.
/// - SEC-11: SanitizeZipEntryPath elimina unidades, ADS NTFS, controles e inválidos.
/// - SEC-12: ParseFileNames detecta UTF-16LE CJK y DibToSKBitmap respeta biClrUsed en 32 bpp.
/// - SRC-09: NaturalSortComparer ordena dígitos Unicode de ancho completo.
/// - SRC-10: ApplyAutoCrop tolera formatos distintos de Bgra8888.
/// - SRC-11: Convolución Sharp preserva invariante premultiplicado y JPEG compone transparencia sobre blanco.
/// - SRC-12: FolderComicSource preserva directorios raíz y busca ComicInfo.xml sin sensibilidad a mayúsculas.
/// - SRC-13: ComicSourceHelpers detecta ComicInfo.xml con separador '\'.
/// </summary>
public sealed class Block5SecurityAndSourcesTests : IDisposable
{
    private readonly string _tempDir;

    public Block5SecurityAndSourcesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "lupas_block5_tests_" + Guid.NewGuid().ToString("N"));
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

    // ── SEC-09 ──

    [Fact]
    public async Task PluginDownloadService_ExtractZip_RejectsMultiEntryTotalSizeBomb()
    {
        string zipPath = Path.Combine(_tempDir, "multi_bomb.zip");
        using (var fs = File.Create(zipPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            for (int i = 0; i < 4; i++)
            {
                var entry = zip.CreateEntry($"f{i}.bin");
                using var es = entry.Open();
                es.Write(new byte[40]);
            }
        }

        string dest = Path.Combine(_tempDir, "extract_out");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            PluginDownloadService.ExtractArchiveAsync(zipPath, dest, CancellationToken.None, maxEntryBytes: 100, maxTotalBytes: 120));
    }

    [Fact]
    public void PluginDownloadService_FlattenSingleNestedDictionaryFolder_HandlesSameNameNestedSubdirWithoutDataLoss()
    {
        string dest = Path.Combine(_tempDir, "dict_root");
        string inner = Path.Combine(dest, "dict");
        string nestedSameName = Path.Combine(inner, "dict");
        Directory.CreateDirectory(nestedSameName);

        File.WriteAllText(Path.Combine(inner, "main.ifo"), "ifo");
        File.WriteAllText(Path.Combine(nestedSameName, "extra.txt"), "extra");

        PluginDownloadService.FlattenSingleNestedDictionaryFolder(dest);

        Assert.True(File.Exists(Path.Combine(dest, "main.ifo")));
        Assert.True(File.Exists(Path.Combine(dest, "dict", "extra.txt")));
    }

    // ── SEC-10 ──

    [Fact]
    public async Task SingleInstanceService_ReadBoundedLineAsync_RejectsOverlongLineAndReadsNormalLine()
    {
        using (var okStream = new MemoryStream(Encoding.UTF8.GetBytes("hello\r\n")))
        using (var okReader = new StreamReader(okStream, Encoding.UTF8))
        {
            string? line = await SingleInstanceService.ReadBoundedLineAsync(okReader, 16, CancellationToken.None);
            Assert.Equal("hello", line);
        }

        using (var badStream = new MemoryStream(Encoding.UTF8.GetBytes(new string('A', 20) + "\n")))
        using (var badReader = new StreamReader(badStream, Encoding.UTF8))
        {
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                SingleInstanceService.ReadBoundedLineAsync(badReader, 16, CancellationToken.None));
        }
    }

    // ── SEC-11 ──

    [Fact]
    public void CbzExportService_SanitizeZipEntryPath_StripsDrivesAdsControlsAndInvalidChars()
    {
        Assert.Equal("dir/file.jpg", CbzExportService.SanitizeZipEntryPath(@"C:\dir\file.jpg:Zone.Identifier", "fallback.png"));
        Assert.Equal("evil.png", CbzExportService.SanitizeZipEntryPath("C:evil.png", "fallback.png"));
        Assert.Equal("abc/pic_.png", CbzExportService.SanitizeZipEntryPath("a\0b\nc/pic?.png", "fallback.png"));
        Assert.Equal("dir/name", CbzExportService.SanitizeZipEntryPath("dir./../name..", "fallback.png"));
        Assert.Equal("fallback.png", CbzExportService.SanitizeZipEntryPath("C:/../..", "fallback.png"));
    }

    // ── SEC-12 ──

    [Fact]
    public void PlatformService_ParseFileNames_DecodesUtf16LeCjkAndUtf8Paths()
    {
        byte[] utf16Cjk = Encoding.Unicode.GetBytes("日本語.png\0\0");
        var res1 = PlatformService.ParseFileNames(utf16Cjk);
        Assert.NotNull(res1);
        Assert.Equal(["日本語.png"], res1);

        byte[] utf8Cjk = Encoding.UTF8.GetBytes("日本語.png\0");
        var res2 = PlatformService.ParseFileNames(utf8Cjk);
        Assert.NotNull(res2);
        Assert.Equal(["日本語.png"], res2);

        byte[] utf8Ascii = Encoding.UTF8.GetBytes("a.png\0b.jpg\0");
        var res3 = PlatformService.ParseFileNames(utf8Ascii);
        Assert.NotNull(res3);
        Assert.Equal(["a.png", "b.jpg"], res3);
    }

    [Fact]
    public void PlatformService_DibToSKBitmap_RespectsBiClrUsedFor32Bpp()
    {
        // 40-byte BITMAPINFOHEADER + 8-byte palette (biClrUsed = 2) + 4-byte 1x1 pixel (BGRA: B=10, G=20, R=30, A=255)
        byte[] dib = new byte[40 + 8 + 4];
        BitConverter.TryWriteBytes(dib.AsSpan(0, 4), 40);    // biSize
        BitConverter.TryWriteBytes(dib.AsSpan(4, 4), 1);     // biWidth
        BitConverter.TryWriteBytes(dib.AsSpan(8, 4), 1);     // biHeight
        BitConverter.TryWriteBytes(dib.AsSpan(12, 2), (short)1);  // biPlanes
        BitConverter.TryWriteBytes(dib.AsSpan(14, 2), (short)32); // biBitCount
        BitConverter.TryWriteBytes(dib.AsSpan(16, 4), 0);    // BI_RGB
        BitConverter.TryWriteBytes(dib.AsSpan(32, 4), 2);    // biClrUsed = 2 (8 bytes palette)
        // Palette bytes (offset 40..47) left zero / dummy
        dib[48] = 10;  // B
        dib[49] = 20;  // G
        dib[50] = 30;  // R
        dib[51] = 255; // A

        using var bmp = PlatformService.DibToSKBitmap(dib);
        Assert.NotNull(bmp);
        var px = bmp.GetPixel(0, 0);
        Assert.Equal(30, px.Red);
        Assert.Equal(20, px.Green);
        Assert.Equal(10, px.Blue);
    }

    // ── SRC-09 ──

    [Fact]
    public void NaturalSortComparer_SortsFullWidthUnicodeDigitsNumerically()
    {
        Assert.True(NaturalSortComparer.Instance.Compare("page ２", "page 10") < 0);
        Assert.True(NaturalSortComparer.Instance.Compare("page １０", "page 2") > 0);
        Assert.Equal(0, NaturalSortComparer.Instance.Compare("page ０", "page 0"));
    }

    // ── SRC-10 & SRC-11 ──

    [Fact]
    public void ImageProcessingService_ApplyAutoCrop_HandlesNonBgraFormatWithoutIndexOutOfRange()
    {
        var svc = new ImageProcessingService();
        using var rgb565 = new SKBitmap(new SKImageInfo(20, 20, SKColorType.Rgb565, SKAlphaType.Opaque));
        rgb565.Erase(SKColors.White);
        using var canvas = new SKCanvas(rgb565);
        canvas.DrawRect(5, 5, 10, 10, new SKPaint { Color = SKColors.Black });

        using var cropped = svc.ApplyAutoCrop(rgb565);
        Assert.NotNull(cropped);
        Assert.InRange(cropped.Width, 10, 20);
        Assert.InRange(cropped.Height, 10, 20);
    }

    [Fact]
    public void ImageProcessingService_SharpConvolution_PreservesPremultipliedAlphaInvariant()
    {
        using var src = new SKBitmap(new SKImageInfo(4, 4, SKColorType.Bgra8888, SKAlphaType.Premul));
        src.Erase(new SKColor(10, 10, 10, 40));
        src.SetPixel(2, 2, new SKColor(120, 120, 120, 120));

        using var dst = ImageProcessingService.ApplyConvolveSharp(src, sharpLevel: 10);
        // Inspeccionar bytes premultiplicados en bruto (GetPixel des-premultiplica automáticamente).
        var span = dst.GetPixelSpan();
        for (int i = 0; i < span.Length; i += 4)
        {
            byte b = span[i];
            byte g = span[i + 1];
            byte r = span[i + 2];
            byte a = span[i + 3];
            Assert.True(r <= a && g <= a && b <= a,
                $"Premul invariant violated at pixel {i / 4}: R={r},G={g},B={b},A={a}");
        }
    }

    [Fact]
    public void ImageProcessingService_ProcessForExport_JpegCompositesTransparentPixelsOnWhite()
    {
        byte[] transparentPng;
        using (var src = new SKBitmap(new SKImageInfo(8, 8, SKColorType.Rgba8888, SKAlphaType.Premul)))
        {
            src.Erase(SKColors.Transparent);
            using var img = SKImage.FromBitmap(src);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            transparentPng = data.ToArray();
        }

        var svc = new ImageProcessingService();
        var options = new ExportOptions
        {
            Format = "jpg",
            Quality = 95,
            Filters = new ComicImageSettings()
        };

        byte[] jpgBytes = svc.ProcessForExport(transparentPng, options);
        using var decoded = SKBitmap.Decode(jpgBytes);
        Assert.NotNull(decoded);
        var px = decoded.GetPixel(4, 4);
        Assert.True(px.Red > 240 && px.Green > 240 && px.Blue > 240,
            $"Expected white background after JPEG flattening, got ({px.Red},{px.Green},{px.Blue})");
    }

    // ── SRC-12 & SRC-13 ──

    [Fact]
    public void FolderComicSource_NormalizeFolderPath_PreservesRootDirectory()
    {
        string root = Path.GetPathRoot(Path.GetTempPath())!;
        Assert.Equal(root, FolderComicSource.NormalizeFolderPath(root));
    }

    [Fact]
    public void SharpCompressComicSource_DetectsComicInfoWithBackslashSeparator()
    {
        string rel = ComicSourceHelpers.NormalizeRelativePath(@"vol1\ComicInfo.xml");
        Assert.Equal("ComicInfo.xml", ComicSourceHelpers.GetFileName(rel));
    }
}
