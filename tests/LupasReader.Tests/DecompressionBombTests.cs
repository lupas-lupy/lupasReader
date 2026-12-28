using System.IO.Compression;
using System.IO;
using System.Text;
using LupasReader.Services.Sources;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// SEC-01 / COMP-01: las fuentes de cómic deben acotar el copy real
/// (bytes descomprimidos) para resistir bombas de descompresión.
/// </summary>
public sealed class DecompressionBombTests : IDisposable
{
    private readonly string _tempDir;

    public DecompressionBombTests()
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

    [Fact]
    public void ReadBounded_ThrowsWhenExceedingLimit()
    {
        using var ms = new MemoryStream(new byte[2 * 1024 * 1024]);
        var ex = Assert.Throws<InvalidDataException>(() => ComicSourceHelpers.ReadBounded(ms, 1024 * 1024));
        Assert.Contains("exceeds maximum allowed size", ex.Message);
    }

    [Fact]
    public async Task ReadBoundedAsync_ThrowsWhenExceedingLimit()
    {
        using var ms = new MemoryStream(new byte[2 * 1024 * 1024]);
        await Assert.ThrowsAsync<InvalidDataException>(
            () => ComicSourceHelpers.ReadBoundedAsync(ms, 1024 * 1024, CancellationToken.None));
    }

    [Fact]
    public void ReadBounded_PassesWhenWithinLimit()
    {
        using var ms = new MemoryStream(new byte[1024]);
        var bytes = ComicSourceHelpers.ReadBounded(ms, 1024 * 1024);
        Assert.Equal(1024, bytes.Length);
    }

    [Fact]
    public async Task ZipComicSource_BombPage_ThrowsInsteadOfAllocating()
    {
        var cbzPath = Path.Combine(_tempDir, "bomb.cbz");
        using (var fs = new FileStream(cbzPath, FileMode.Create))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("page1.png", CompressionLevel.Fastest);
            using var es = entry.Open();
            // 256 MB + 1 byte de ceros: trivialmente comprimible (~1 MB en disco)
            // pero descomprime más allá de ComicSourceHelpers.MaxPageBytes.
            var chunk = new byte[1024 * 1024];
            for (int i = 0; i <= ComicSourceHelpers.MaxPageBytes / chunk.Length; i++)
                es.Write(chunk);
        }

        using var source = new ZipComicSource(cbzPath);
        await Assert.ThrowsAsync<InvalidDataException>(() => source.GetPageBytesAsync(0));
    }

    // ── SEC-02: image-bomb — dimensiones validadas antes de materializar ──

    [Fact]
    public void IsWithinPixelLimits_RejectsBombsAndAcceptsNormalPages()
    {
        Assert.True(ComicSourceHelpers.IsWithinPixelLimits(4000, 6000));          // página escaneada grande
        Assert.False(ComicSourceHelpers.IsWithinPixelLimits(20001, 100));         // dimensión máxima superada
        Assert.False(ComicSourceHelpers.IsWithinPixelLimits(15000, 15000));       // 225 MP > techo total
        Assert.False(ComicSourceHelpers.IsWithinPixelLimits(0, 100));
        Assert.False(ComicSourceHelpers.IsWithinPixelLimits(-5, 100));
    }

    [Fact]
    public void DecodeBitmap_RejectsHugeDeclaredDimensionsWithoutAllocating()
    {
        // PNG con IHDR declarando 20001×1 y datos truncados: la validación
        // rechaza antes de asignar memoria (sin OOM ni crash).
        var png = BuildHeaderOnlyPng(20001, 1);
        Assert.Null(ComicSourceHelpers.DecodeBitmap(png));
    }

    [Fact]
    public void DecodeBitmap_StillDecodesNormalImages()
    {
        using var bmp = new SkiaSharp.SKBitmap(40, 60);
        bmp.Erase(SkiaSharp.SKColors.CornflowerBlue);
        using var img = SkiaSharp.SKImage.FromBitmap(bmp);
        using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);

        using var decoded = ComicSourceHelpers.DecodeBitmap(data.ToArray());
        Assert.NotNull(decoded);
        Assert.Equal(40, decoded!.Width);
        Assert.Equal(60, decoded.Height);
    }

    private static byte[] BuildHeaderOnlyPng(int width, int height)
    {
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

        var ihdr = new byte[13];
        WriteBE32(ihdr, 0, width);
        WriteBE32(ihdr, 4, height);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 2;  // color type RGB
        WriteChunk(ms, "IHDR", ihdr);
        return ms.ToArray(); // truncado a propósito: sin IDAT/IEND
    }

    private static void WriteBE32(byte[] buf, int offset, int value)
    {
        buf[offset] = (byte)(value >> 24);
        buf[offset + 1] = (byte)(value >> 16);
        buf[offset + 2] = (byte)(value >> 8);
        buf[offset + 3] = (byte)value;
    }

    private static void WriteChunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4];
        WriteBE32(len, 0, data.Length);
        s.Write(len);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);
        uint crc = Crc32(typeBytes, data);
        var crcBytes = new byte[4];
        WriteBE32(crcBytes, 0, (int)crc);
        s.Write(crcBytes);
    }

    private static uint Crc32(byte[] a, byte[] b)
    {
        uint[] table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        uint crc = 0xFFFFFFFFu;
        foreach (var x in a.Concat(b))
            crc = table[(crc ^ x) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    [Fact]
    public async Task ZipComicSource_HugeComicInfo_IsRejectedWithoutCrash()
    {
        var cbzPath = Path.Combine(_tempDir, "hugeinfo.cbz");
        using (var fs = new FileStream(cbzPath, FileMode.Create))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var xmlEntry = zip.CreateEntry("ComicInfo.xml", CompressionLevel.Fastest);
            using (var es = xmlEntry.Open())
            {
                var chunk = new byte[1024 * 1024];
                Encoding.ASCII.GetBytes("<ComicInfo><Title>").CopyTo(chunk, 0);
                for (int i = 0; i < 4; i++) // 4 MB >> MaxXmlBytes (1 MB)
                    es.Write(chunk);
            }

            var pngEntry = zip.CreateEntry("page1.png");
            using (var es = pngEntry.Open())
                es.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47 }); // solo para que exista la entrada
        }

        using var source = new ZipComicSource(cbzPath);
        Assert.Null(source.Metadata); // XML rechazado por el techo, sin leerlo entero a RAM
        Assert.Single(source.Pages);
    }
}