using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Sources;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// EXP-02: las fuentes sólidas rellenan ComicInfo.xml desde el task de fondo;
/// los exports deben esperar la metadata asíncrona antes de leerla.
/// </summary>
public sealed class ExpMetadataRaceTests : IDisposable
{
    private readonly string _tempDir;

    public ExpMetadataRaceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LupasReader_ExpMetadata_" + Guid.NewGuid().ToString("N"));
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

    [Fact]
    public async Task SolidSevenZip_WaitForMetadata_UnblocksExportWithComicInfo()
    {
        string inputDir = Path.Combine(_tempDir, "pages");
        Directory.CreateDirectory(inputDir);
        File.WriteAllBytes(Path.Combine(inputDir, "001.png"), CreateSolidPng(16, 16, new SKColor(200, 30, 30)));
        File.WriteAllBytes(Path.Combine(inputDir, "002.png"), CreateSolidPng(16, 16, new SKColor(30, 200, 30)));
        File.WriteAllText(Path.Combine(inputDir, "ComicInfo.xml"),
            "<ComicInfo><Title>Solid Race Book</Title><Writer>Racer</Writer></ComicInfo>");

        string archivePath = Path.Combine(_tempDir, "solid.cb7");
        CreateTar7z(inputDir, archivePath, "001.png", "002.png", "ComicInfo.xml");

        using var source = new SevenZipComicSource(archivePath);
        Assert.True(source.IsSolidStream);

        await source.WaitForMetadataAsync();
        byte[]? xml = source.GetComicInfoXmlBytes();
        Assert.NotNull(xml);
        var meta = ComicInfoParser.Parse(xml!);
        Assert.Equal("Solid Race Book", meta?.Title);
        Assert.Equal("Racer", meta?.Writer);

        string outZip = Path.Combine(_tempDir, "out.cbz");
        var exporter = new CbzExportService(new ImageProcessingService());
        await exporter.ExportAsync(source, new ExportOptions { OutputPath = outZip, Format = "webp" }, null, CancellationToken.None);

        using var outSource = ComicSourceFactory.Open(outZip);
        Assert.NotNull(outSource.Metadata);
        Assert.Equal("Solid Race Book", outSource.Metadata!.Title);
        Assert.Equal("Racer", outSource.Metadata.Writer);
    }

    [Fact]
    public async Task NonSolidSource_WaitForMetadata_CompletesImmediately()
    {
        string srcZip = Path.Combine(_tempDir, "plain.cbz");
        using (var fs = File.Create(srcZip))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            using (var xs = zip.CreateEntry("ComicInfo.xml").Open())
            {
                byte[] xmlBytes = Encoding.UTF8.GetBytes("<ComicInfo><Title>Plain Book</Title></ComicInfo>");
                xs.Write(xmlBytes, 0, xmlBytes.Length);
            }

            using (var s = zip.CreateEntry("001.png").Open())
            {
                byte[] png = CreateSolidPng(16, 16, SKColors.White);
                s.Write(png, 0, png.Length);
            }
        }

        using var source = ComicSourceFactory.Open(srcZip);
        Assert.False(source.IsSolidStream);
        Assert.NotNull(source.GetComicInfoXmlBytes());

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await source.WaitForMetadataAsync(cts.Token); // instantáneo para no sólidas
    }

    [Fact]
    public async Task SolidSource_Dispose_UnblocksWaitWithoutThrow()
    {
        string inputDir = Path.Combine(_tempDir, "pages2");
        Directory.CreateDirectory(inputDir);
        File.WriteAllBytes(Path.Combine(inputDir, "001.png"), CreateSolidPng(16, 16, SKColors.Black));
        string archivePath = Path.Combine(_tempDir, "solid2.cb7");
        CreateTar7z(inputDir, archivePath, "001.png");

        var source = new SevenZipComicSource(archivePath);
        source.Dispose();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await source.WaitForMetadataAsync(cts.Token); // Dispose desbloquea el wait
    }

    private static void CreateTar7z(string inputDir, string archivePath, params string[] fileNames)
    {
        // bsdtar elige el formato por extensión: crear como .7z y renombrar a .cb7.
        string tempPath = Path.ChangeExtension(archivePath, ".7z");
        var psi = new ProcessStartInfo(OperatingSystem.IsWindows() ? "tar.exe" : "tar")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("-a");
        psi.ArgumentList.Add("-cf");
        psi.ArgumentList.Add(tempPath);
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(inputDir);
        foreach (var name in fileNames)
            psi.ArgumentList.Add(name);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Could not start tar.");
        string stdErr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        Assert.True(proc.ExitCode == 0, $"tar failed with exit code {proc.ExitCode}: {stdErr}");
        Assert.True(File.Exists(tempPath));
        File.Move(tempPath, archivePath, overwrite: true);
    }

    private static byte[] CreateSolidPng(int width, int height, SKColor color)
    {
        using var bmp = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(color);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}

/// <summary>
/// EXP-01: eliminada la pre-validación redundante en los tres exports;
/// ProcessForExport valida cabecera + límites SEC-02 y omite páginas inválidas
/// vía su catch existente (conducta preservada).
/// </summary>
public sealed class ExpInvalidPageSkipTests : IDisposable
{
    private readonly string _tempDir;

    public ExpInvalidPageSkipTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LupasReader_ExpSkip_" + Guid.NewGuid().ToString("N"));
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

    [Fact]
    public async Task EpubExport_InvalidMiddlePage_IsSkipped()
    {
        string srcZip = CreateSourceWithCorruptMiddlePage();
        string outPath = Path.Combine(_tempDir, "out.epub");

        using var source = ComicSourceFactory.Open(srcZip);
        var svc = new EpubExportService(new ImageProcessingService());
        await svc.ExportAsync(source, new ExportOptions
        {
            OutputPath = outPath,
            Format = "webp",
            Quality = 80,
            ScaleMode = "original",
            Threads = 2
        }, progress: null, ct: CancellationToken.None);

        using var epub = ZipFile.OpenRead(outPath);
        // Ranuras válidas 0 y 2 (la corrupta es la ranura 1): nombrado por ranura.
        Assert.NotNull(epub.GetEntry("OEBPS/images/img0001.webp"));
        Assert.NotNull(epub.GetEntry("OEBPS/images/img0003.webp"));
        Assert.Null(epub.GetEntry("OEBPS/images/img0002.webp"));
        Assert.NotNull(epub.GetEntry("OEBPS/pages/page0001.xhtml"));
        Assert.NotNull(epub.GetEntry("OEBPS/pages/page0003.xhtml"));
        Assert.Null(epub.GetEntry("OEBPS/pages/page0002.xhtml"));
    }

    [Fact]
    public async Task PdfExport_InvalidMiddlePage_IsSkipped()
    {
        string srcZip = CreateSourceWithCorruptMiddlePage();
        string outPath = Path.Combine(_tempDir, "out.pdf");

        using var source = ComicSourceFactory.Open(srcZip);
        var svc = new PdfExportService(new ImageProcessingService());
        await svc.ExportAsync(source, new ExportOptions
        {
            OutputPath = outPath,
            Format = "webp",
            Quality = 80,
            ScaleMode = "original",
            Threads = 2
        }, progress: null, ct: CancellationToken.None);

        string pdf = File.ReadAllText(outPath, System.Text.Encoding.Latin1);
        int pageObjects = pdf.Split("/Type /Page /Parent").Length - 1;
        Assert.Equal(2, pageObjects);          // las 2 páginas válidas; la corrupta omitida
        Assert.Contains("/Type /Pages /Count 2", pdf);
    }

    private string CreateSourceWithCorruptMiddlePage()
    {
        string srcZip = Path.Combine(_tempDir, "src.cbz");
        using (var fs = File.Create(srcZip))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            using (var s = zip.CreateEntry("01.png").Open())
                s.Write(CreateSolidPng(24, 32, new SKColor(200, 40, 40)));
            using (var s = zip.CreateEntry("02_corrupt.jpg").Open())
                s.Write(Encoding.UTF8.GetBytes("junk that is not an image"));
            using (var s = zip.CreateEntry("03.png").Open())
                s.Write(CreateSolidPng(24, 32, new SKColor(40, 200, 40)));
        }
        return srcZip;
    }

    private static byte[] CreateSolidPng(int width, int height, SKColor color)
    {
        using var bmp = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(color);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}