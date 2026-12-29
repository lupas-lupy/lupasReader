using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Sources;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// SRC-04..SRC-08: fiabilidad de los exportadores (drenaje de tareas in-flight,
/// OPF EPUB 3 canónico, caracteres de control en metadatos, CBZ vacío y
/// MediaBox dentro del límite de PDF 1.4).
/// </summary>
public sealed class ExportBlockFixesTests : IDisposable
{
    private readonly string _tempDir;

    public ExportBlockFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "lupas_export_tests_" + Guid.NewGuid().ToString("N"));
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

    private static byte[] CreateTinyPngBytes(int w, int h, SKColor color)
    {
        using var bmp = new SKBitmap(w, h);
        bmp.Erase(color);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    // ── SRC-04: cancelación drena las tareas in-flight antes de relanzar ──

    [Fact]
    public async Task PdfExportService_CancelDrainsInFlightTasksBeforeRethrow()
    {
        // GetPageBytesAsync serializado (semáforo) a 100 ms/página e ignorando ct:
        // al cancelar, las tareas ya iniciadas siguen vivas. El fix garantiza que
        // ExportAsync las DRENA todas antes de relanzar — si no, completarían
        // después del throw (use-after-dispose del source por el llamador).
        using var src = new SlowSerializedSource(pageCount: 10, delayMs: 100);
        string pdfOut = Path.Combine(_tempDir, "drain.pdf");
        using var cts = new CancellationTokenSource(250);

        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new PdfExportService(new ImageProcessingService()).ExportAsync(
                src, new ExportOptions { OutputPath = pdfOut, Format = "webp", Threads = 4 }, null, cts.Token));
        var throwAt = sw.Elapsed;

        // Esperar a que TODAS las tareas (con o sin drenaje) hayan completado:
        // sin el fix, las huérfanas completan hasta ~400 ms después del relanzamiento.
        await Task.Delay(900);
        Assert.NotEmpty(src.Completions);
        foreach (var completionMs in src.Completions)
            Assert.True(completionMs <= throwAt.TotalMilliseconds + 100,
                $"Tarea completó a los {completionMs:F0} ms; export relanzó a los {throwAt.TotalMilliseconds:F0} ms (tarea huérfana).");

        // El source se puede.dispose de inmediato: ninguna tarea lo usa después.
        src.Dispose();
    }

    // ── SRC-05: OPF EPUB 3 canónico (sin prefijo opf:, sin opf:role) ──

    [Fact]
    public async Task EpubExportService_Opf_IsEpub3Canonical()
    {
        var meta = new ComicMetadata { Writer = "Ana", Penciller = "Leo", Publisher = "Editora", Year = 2020 };
        using var src = new MetaSource(3, meta);
        string epubOut = Path.Combine(_tempDir, "canonical.epub");

        await new EpubExportService(new ImageProcessingService()).ExportAsync(
            src, new ExportOptions { OutputPath = epubOut, Format = "png" }, null, CancellationToken.None);

        using var archive = ZipFile.OpenRead(epubOut);
        var opfEntry = archive.GetEntry("OEBPS/content.opf")!;
        using var reader = new StreamReader(opfEntry.Open(), Encoding.UTF8);
        string opf = reader.ReadToEnd();

        // Parseable y con namespace por defecto (sin prefijo opf: en elementos).
        var doc = XDocument.Parse(opf);
        Assert.DoesNotContain("opf:", opf);
        Assert.Contains("xmlns=\"http://www.idpf.org/2007/opf\"", opf);
        Assert.Contains("xmlns:dc=\"http://purl.org/dc/elements/1.1/\"", opf);

        // Creadores EPUB 3: id + meta refines con rol MARC (en vez de opf:role).
        Assert.Contains("refines=\"#creator-aut\"", opf);
        Assert.Contains("scheme=\"marc:relators\"", opf);
        Assert.Contains(">aut<", opf);
        Assert.Contains("refines=\"#creator-art\"", opf);
        Assert.Contains(">art<", opf);
        Assert.DoesNotContain("opf:role", opf);
    }

    // ── SRC-07: caracteres de control + height:100% del div ──

    [Fact]
    public async Task EpubExportService_ControlCharsInMetadata_DoNotBreakExport()
    {
        var meta = new ComicMetadata
        {
            Title = "Cap\u001Fítulo 🔥\u000Bfinal",
            Writer = "Autor\u0000a",
            Summary = "Resumen con \u000B salto vertical y \u001F",
            Series = "Serie\u0001",
        };
        using var src = new MetaSource(2, meta);
        string epubOut = Path.Combine(_tempDir, "controls.epub");

        // Sin el saneamiento: ArgumentException tras procesar todo el libro.
        await new EpubExportService(new ImageProcessingService()).ExportAsync(
            src, new ExportOptions { OutputPath = epubOut, Format = "png" }, null, CancellationToken.None);

        using var archive = ZipFile.OpenRead(epubOut);
        string opf = new StreamReader(archive.GetEntry("OEBPS/content.opf")!.Open(), Encoding.UTF8).ReadToEnd();
        string nav = new StreamReader(archive.GetEntry("OEBPS/nav.xhtml")!.Open(), Encoding.UTF8).ReadToEnd();
        string page = new StreamReader(archive.GetEntry("OEBPS/pages/page0001.xhtml")!.Open(), Encoding.UTF8).ReadToEnd();

        var opfDoc = XDocument.Parse(opf);
        var navDoc = XDocument.Parse(nav);

        foreach (char c in opf)
            Assert.True(c >= 0x20 || c is '\t' or '\n' or '\r', $"Carácter de control 0x{(int)c:X2} en el OPF.");

        // Los pares sustitutos UTF-16 válidos (p. ej. emojis) deben conservarse.
        Assert.Contains("Capítulo 🔥final", opfDoc.ToString());
        Assert.Contains("Capítulo 🔥final", navDoc.Root!.Value);

        // CSS: el div debe Heredar height:100% para que el img no colapse.
        Assert.Contains("html,body,div{", page);
        Assert.Contains("height:100%", page);
    }

    // ── SRC-06: CBZ de 0 páginas no sobrescribe el destino ──

    [Fact]
    public async Task CbzExportService_AllPagesFail_ThrowsAndPreservesDestination()
    {
        string cbzOut = Path.Combine(_tempDir, "target.cbz");
        byte[] sentinel = Encoding.UTF8.GetBytes("CBZ_VALIDO_ANTERIOR");
        File.WriteAllBytes(cbzOut, sentinel);

        using var src = new BrokenBytesSource(pageCount: 2);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new CbzExportService(new ImageProcessingService()).ExportAsync(
                src, new ExportOptions { OutputPath = cbzOut, Format = "webp" }, null, CancellationToken.None));

        Assert.Equal(sentinel, File.ReadAllBytes(cbzOut));
    }

    // ── SRC-08: MediaBox ≤ 14400 pt en webtons largos ──

    [Fact]
    public async Task PdfExportService_TallWebtoon_MediaBoxWithinPdf14Limit()
    {
        using var src = new FixedSizeSource(1, 800, 15000);
        string pdfOut = Path.Combine(_tempDir, "webtoon.pdf");

        await new PdfExportService(new ImageProcessingService()).ExportAsync(
            src, new ExportOptions { OutputPath = pdfOut, Format = "png" }, null, CancellationToken.None);

        string pdf = Encoding.ASCII.GetString(File.ReadAllBytes(pdfOut));
        var match = Regex.Match(pdf, "/MediaBox \\[0 0 ([\\d.]+) ([\\d.]+)\\]");
        Assert.True(match.Success, "No se encontró /MediaBox en el PDF.");
        double width = double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        double height = double.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(Math.Max(width, height) <= 14400, $"MediaBox {width}×{height} excede 14400 pt (PDF 1.4).");
        Assert.True(height > 10000, $"La página se escaló demasiado: {width}×{height}.");

        // El XObject conserva la altura real de la imagen.
        Assert.Contains("/Height 15000", pdf);
    }

    // ── Dobles ──

    /// <summary>Source lento serializado: 100 ms por página vía semáforo, ignora ct.</summary>
    private sealed class SlowSerializedSource : IComicSource
    {
        private readonly byte[] _png;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly List<double> _completions = [];
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private volatile bool _disposed;

        public string FilePath => "slow.cbz";
        public IReadOnlyList<ComicPage> Pages { get; }
        public IReadOnlyList<ChapterInfo> Chapters { get; } = [];
        public ComicMetadata? Metadata => null;
        public bool IsSolidStream => false;
        public List<double> Completions { get { lock (_completions) return [.. _completions]; } }

        public SlowSerializedSource(int pageCount, int delayMs)
        {
            _png = CreateTinyPngBytes(40, 60, SKColors.RoyalBlue);
            Pages = Enumerable.Range(0, pageCount)
                .Select(i => new ComicPage(i, $"{i + 1:D3}.png", $"{i + 1:D3}.png", "", $"{i + 1:D3}.png"))
                .ToList();
            _delayMs = delayMs;
        }

        private readonly int _delayMs;

        public async Task<byte[]?> GetPageBytesAsync(int pageIndex, CancellationToken ct = default)
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed) throw new ObjectDisposedException(nameof(SlowSerializedSource));
                await Task.Delay(_delayMs, CancellationToken.None).ConfigureAwait(false);
                lock (_completions) _completions.Add(_clock.Elapsed.TotalMilliseconds);
                return _png;
            }
            finally
            {
                _gate.Release();
            }
        }

        public Task<SKBitmap?> DecodePageAsync(int pageIndex, CancellationToken ct = default)
            => Task.FromResult<SKBitmap?>(SKBitmap.Decode(_png));

        public Task<ImageMetadataInfo?> GetPageInfoAsync(int pageIndex, CancellationToken ct = default)
            => Task.FromResult<ImageMetadataInfo?>(new ImageMetadataInfo(40, 60, 32, "PNG"));

        public void Dispose() => _disposed = true;
    }

    private sealed class MetaSource : IComicSource
    {
        private readonly byte[] _png;
        public string FilePath => "meta.cbz";
        public IReadOnlyList<ComicPage> Pages { get; }
        public IReadOnlyList<ChapterInfo> Chapters { get; } = [];
        public ComicMetadata? Metadata { get; }
        public bool IsSolidStream => false;

        public MetaSource(int pageCount, ComicMetadata metadata)
        {
            Metadata = metadata;
            _png = CreateTinyPngBytes(40, 60, SKColors.SeaGreen);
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

    /// <summary>Source cuyas páginas devuelven bytes no-imagen (ProcessForExport falla).</summary>
    private sealed class BrokenBytesSource : IComicSource
    {
        public string FilePath => "broken.cbz";
        public IReadOnlyList<ComicPage> Pages { get; }
        public IReadOnlyList<ChapterInfo> Chapters { get; } = [];
        public ComicMetadata? Metadata => null;
        public bool IsSolidStream => false;

        public BrokenBytesSource(int pageCount)
        {
            Pages = Enumerable.Range(0, pageCount)
                .Select(i => new ComicPage(i, $"{i + 1:D3}.png", $"{i + 1:D3}.png", "", $"{i + 1:D3}.png"))
                .ToList();
        }

        public Task<byte[]?> GetPageBytesAsync(int pageIndex, CancellationToken ct = default)
            => Task.FromResult<byte[]?>([1, 2, 3, 4, 5]);

        public Task<SKBitmap?> DecodePageAsync(int pageIndex, CancellationToken ct = default)
            => Task.FromResult<SKBitmap?>(null);

        public Task<ImageMetadataInfo?> GetPageInfoAsync(int pageIndex, CancellationToken ct = default)
            => Task.FromResult<ImageMetadataInfo?>(null);

        public void Dispose() { }
    }

    /// <summary>Source de páginas de tamaño fijo (webtons).</summary>
    private sealed class FixedSizeSource : IComicSource
    {
        private readonly byte[] _png;
        public string FilePath => "fixed.cbz";
        public IReadOnlyList<ComicPage> Pages { get; }
        public IReadOnlyList<ChapterInfo> Chapters { get; } = [];
        public ComicMetadata? Metadata => null;
        public bool IsSolidStream => false;

        public FixedSizeSource(int pageCount, int w, int h)
        {
            _png = CreateTinyPngBytes(w, h, SKColors.DarkSlateGray);
            Pages = Enumerable.Range(0, pageCount)
                .Select(i => new ComicPage(i, $"{i + 1:D3}.png", $"{i + 1:D3}.png", "", $"{i + 1:D3}.png"))
                .ToList();
        }

        public Task<byte[]?> GetPageBytesAsync(int pageIndex, CancellationToken ct = default)
            => Task.FromResult<byte[]?>(_png);

        public Task<SKBitmap?> DecodePageAsync(int pageIndex, CancellationToken ct = default)
            => Task.FromResult<SKBitmap?>(SKBitmap.Decode(_png));

        public Task<ImageMetadataInfo?> GetPageInfoAsync(int pageIndex, CancellationToken ct = default)
            => Task.FromResult<ImageMetadataInfo?>(new ImageMetadataInfo(10, 10, 32, "PNG"));

        public void Dispose() { }
    }
}
