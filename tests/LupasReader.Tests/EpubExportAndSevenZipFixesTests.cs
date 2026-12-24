using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Sources;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class EpubExportAndSevenZipFixesTests : IDisposable
{
    private readonly string _tempDir;

    public EpubExportAndSevenZipFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LupasReader_SrcFixes_" + Guid.NewGuid().ToString("N"));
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

    // ------------------------------------------------------------------
    // SRC-01: Hardened ComicInfo.xml parsing in EpubExportService
    // ------------------------------------------------------------------

    [Fact]
    public void ParseReadingHints_ValidXml_ReturnsLanguageAndRtl()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <ComicInfo>
              <Title>Test Manga</Title>
              <LanguageISO>ja</LanguageISO>
              <Manga>YesAndRightToLeft</Manga>
            </ComicInfo>
            """;

        Exception? captured = null;
        var (lang, rtl) = ComicInfoParser.ParseReadingHints(Encoding.UTF8.GetBytes(xml), ex => captured = ex);

        Assert.Null(captured);
        Assert.Equal("ja", lang);
        Assert.True(rtl);
    }

    [Fact]
    public void ParseReadingHints_XxePayload_IsRejectedWithXmlException()
    {
        string secretFile = Path.Combine(_tempDir, "secret.txt");
        File.WriteAllText(secretFile, "TOP_SECRET_VALUE");
        string fileUri = new Uri(secretFile).AbsoluteUri;

        string xxeXml = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <!DOCTYPE ComicInfo [
              <!ENTITY xxe SYSTEM "{fileUri}">
            ]>
            <ComicInfo>
              <LanguageISO>&xxe;</LanguageISO>
              <Manga>YesAndRightToLeft</Manga>
            </ComicInfo>
            """;

        Exception? captured = null;
        var (lang, rtl) = ComicInfoParser.ParseReadingHints(Encoding.UTF8.GetBytes(xxeXml), ex => captured = ex);

        Assert.IsType<XmlException>(captured);
        Assert.Null(lang);
        Assert.False(rtl);
    }

    [Fact]
    public void ParseReadingHints_OversizedPayload_ReturnsEmptyWithoutParsing()
    {
        byte[] oversized = new byte[ComicInfoParser.MaxXmlBytes + 1];
        Exception? captured = null;
        var (lang, rtl) = ComicInfoParser.ParseReadingHints(oversized, ex => captured = ex);

        Assert.Null(captured);
        Assert.Null(lang);
        Assert.False(rtl);
    }

    [Fact]
    public async Task EpubExportService_XxeComicInfo_CompletesSafelyAndLogsWarning()
    {
        string secretFile = Path.Combine(_tempDir, "secret_epub.txt");
        File.WriteAllText(secretFile, "LEAK_SENTINEL_12345");
        string fileUri = new Uri(secretFile).AbsoluteUri;

        string xxeXml = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <!DOCTYPE ComicInfo [
              <!ENTITY xxe SYSTEM "{fileUri}">
            ]>
            <ComicInfo>
              <Title>Safe Comic</Title>
              <LanguageISO>&xxe;</LanguageISO>
              <Manga>YesAndRightToLeft</Manga>
            </ComicInfo>
            """;

        byte[] pageBytes = CreateSolidPng(24, 32, new SKColor(50, 100, 180));
        string logPath = Path.Combine(_tempDir, "export_warn.log");
        string dbPath = Path.Combine(_tempDir, "test_settings.db");
        var db = new AppDatabase(dbPath);
        var settingsRepo = new SettingsRepository(db);
        var settings = new AppSettings { LogFilePath = logPath };
        var logService = new LogService(settings, settingsRepo);

        var source = new InMemoryComicSource(
            Path.Combine(_tempDir, "comic.cbz"),
            [pageBytes],
            Encoding.UTF8.GetBytes(xxeXml));

        string epubPath = Path.Combine(_tempDir, "out.epub");
        var options = new ExportOptions
        {
            OutputPath = epubPath,
            Format = "png",
            Quality = 90,
            ScaleMode = "original",
            Threads = 1
        };

        var svc = new EpubExportService(new ImageProcessingService(), logService);
        await svc.ExportAsync(source, options, null, CancellationToken.None);

        Assert.True(File.Exists(epubPath));
        using (var zip = ZipFile.OpenRead(epubPath))
        {
            var opfEntry = zip.GetEntry("OEBPS/content.opf");
            Assert.NotNull(opfEntry);
            using var sr = new StreamReader(opfEntry.Open(), Encoding.UTF8);
            string opf = sr.ReadToEnd();
            Assert.DoesNotContain("LEAK_SENTINEL_12345", opf);
            Assert.DoesNotContain("page-progression-direction=\"rtl\"", opf);
        }

        Assert.True(File.Exists(logPath));
        string logText = File.ReadAllText(logPath, Encoding.UTF8);
        Assert.Contains("EpubExport", logText);
        Assert.Contains("WARN", logText);
    }

    // ------------------------------------------------------------------
    // SRC-02: Solid .7z / .cb7 extraction via SevenZipArchive.ExtractAllEntries
    // ------------------------------------------------------------------

    [Fact]
    public async Task SevenZipComicSource_SolidArchive_ReadsAllPagesAndDecodesBitmaps()
    {
        string inputDir = Path.Combine(_tempDir, "7z_pages");
        Directory.CreateDirectory(inputDir);

        (string Name, int W, int H, SKColor Color)[] specs =
        [
            ("001.png", 32, 48, new SKColor(220, 40, 40)),
            ("002.png", 40, 56, new SKColor(40, 180, 70)),
            ("003.png", 48, 64, new SKColor(30, 90, 230))
        ];

        var expectedBytes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, w, h, color) in specs)
        {
            byte[] png = CreateSolidPng(w, h, color);
            expectedBytes[name] = png;
            File.WriteAllBytes(Path.Combine(inputDir, name), png);
        }

        string temp7zPath = Path.Combine(_tempDir, "solid_comic.7z");
        string archivePath = Path.Combine(_tempDir, "solid_comic.cb7");
        Create7zWithTar(inputDir, temp7zPath, specs[0].Name, specs[1].Name, specs[2].Name);
        File.Move(temp7zPath, archivePath, overwrite: true);

        using var source = new SevenZipComicSource(archivePath);
        Assert.Equal(3, source.Pages.Count);
        Assert.True(source.IsSolidStream);

        for (int i = 0; i < specs.Length; i++)
        {
            byte[]? bytes = await source.GetPageBytesAsync(i);
            Assert.NotNull(bytes);
            Assert.Equal(expectedBytes[specs[i].Name], bytes);

            using var bmp = await source.DecodePageAsync(i);
            Assert.NotNull(bmp);
            Assert.Equal(specs[i].W, bmp.Width);
            Assert.Equal(specs[i].H, bmp.Height);
            Assert.Equal(specs[i].Color, bmp.GetPixel(specs[i].W / 2, specs[i].H / 2));
        }

        Assert.Null(source.LastSolidReadError);

        using var viaFactory = ComicSourceFactory.Open(archivePath);
        Assert.IsType<SevenZipComicSource>(viaFactory);
        byte[]? page0 = await viaFactory.GetPageBytesAsync(0);
        Assert.NotNull(page0);
        Assert.Equal(expectedBytes[specs[0].Name], page0);
    }

    private static void Create7zWithTar(string inputDir, string archivePath, params string[] fileNames)
    {
        var psi = new ProcessStartInfo(OperatingSystem.IsWindows() ? "tar.exe" : "tar")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("-a");
        psi.ArgumentList.Add("-cf");
        psi.ArgumentList.Add(archivePath);
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(inputDir);
        foreach (var name in fileNames)
            psi.ArgumentList.Add(name);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Could not start tar.");
        string stdErr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        Assert.True(proc.ExitCode == 0, $"tar failed with exit code {proc.ExitCode}: {stdErr}");
        Assert.True(File.Exists(archivePath));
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

    private sealed class InMemoryComicSource : IComicSource
    {
        private readonly IReadOnlyList<byte[]> _pages;
        private readonly byte[]? _comicInfo;

        public InMemoryComicSource(string filePath, IReadOnlyList<byte[]> pages, byte[]? comicInfo)
        {
            FilePath = filePath;
            _pages = pages;
            _comicInfo = comicInfo;
            var list = new List<ComicPage>(pages.Count);
            for (int i = 0; i < pages.Count; i++)
                list.Add(new ComicPage(i, $"p{i + 1:000}.png", $"p{i + 1:000}.png", "", $"p{i + 1:000}.png"));
            Pages = list;
            Chapters = [];
        }

        public string FilePath { get; }
        public IReadOnlyList<ComicPage> Pages { get; }
        public IReadOnlyList<ChapterInfo> Chapters { get; }
        public ComicMetadata? Metadata => null;
        public bool IsSolidStream => false;
        public byte[]? GetComicInfoXmlBytes() => _comicInfo;

        public Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default)
            => Task.FromResult<byte[]?>(_pages[index]);

        public Task<SKBitmap?> DecodePageAsync(int index, CancellationToken ct = default)
            => Task.FromResult(ComicSourceHelpers.DecodeBitmap(_pages[index]));

        public Task<ImageMetadataInfo?> GetPageInfoAsync(int index, CancellationToken ct = default)
            => Task.FromResult(ComicSourceHelpers.IdentifyImage(_pages[index]));

        public void Dispose() { }
    }
}
