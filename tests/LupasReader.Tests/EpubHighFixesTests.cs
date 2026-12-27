using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using LupasReader.Services.Epub;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class EpubHighFixesTests : IDisposable
{
    private readonly string _tempDir;

    public EpubHighFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_EpubHigh_{Guid.NewGuid():N}");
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
    // EPUB-04: ResolveLocalImage blocks traversal, rooted, UNC & non-images
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void MarkdownBookParser_ResolveLocalImage_BlocksTraversalAndAllowsSafeImages()
    {
        string baseDir = Path.Combine(_tempDir, "book");
        string siblingDir = Path.Combine(_tempDir, "book2");
        Directory.CreateDirectory(Path.Combine(baseDir, "images"));
        Directory.CreateDirectory(siblingDir);

        byte[] pngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        string validPath = Path.Combine(baseDir, "images", "pic.png");
        string outsidePath = Path.Combine(_tempDir, "secret.png");
        string prefixSiblingPath = Path.Combine(siblingDir, "pic.png");
        string txtPath = Path.Combine(baseDir, "images", "notes.txt");
        File.WriteAllBytes(validPath, pngBytes);
        File.WriteAllBytes(outsidePath, pngBytes);
        File.WriteAllBytes(prefixSiblingPath, pngBytes);
        File.WriteAllText(txtPath, "not an image");

        Assert.Equal(pngBytes, MarkdownBookParser.ResolveLocalImage(baseDir, "images/pic.png"));
        Assert.Null(MarkdownBookParser.ResolveLocalImage(baseDir, "../secret.png"));
        Assert.Null(MarkdownBookParser.ResolveLocalImage(baseDir, "../book2/pic.png"));
        Assert.Null(MarkdownBookParser.ResolveLocalImage(baseDir, validPath));
        Assert.Null(MarkdownBookParser.ResolveLocalImage(baseDir, @"\\evil\share\a.png"));
        Assert.Null(MarkdownBookParser.ResolveLocalImage(baseDir, "https://example.com/a.png"));
        Assert.Null(MarkdownBookParser.ResolveLocalImage(baseDir, "C:pic.png"));
        Assert.Null(MarkdownBookParser.ResolveLocalImage(baseDir, "images/notes.txt"));
    }

    // ═══════════════════════════════════════════════════════════════
    // EPUB-05: SanitizeHtmlToXml preserves XML entities, decodes Latin & closes void tags
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void EpubHtmlParser_SanitizeHtmlToXml_PreservesEntitiesAndClosesVoidTags()
    {
        string dirty = "<div>Espa&ntilde;a &amp; Caf&eacute; &lt;ok&gt;<br><col span=\"1\"><wbr></div>";
        string sanitized = EpubHtmlParser.SanitizeHtmlToXml(dirty);

        Assert.Contains("&amp;", sanitized);
        Assert.Contains("&lt;", sanitized);
        Assert.Contains("&gt;", sanitized);
        Assert.DoesNotContain("&ntilde;", sanitized);
        Assert.DoesNotContain("&eacute;", sanitized);
        Assert.Contains("&#xF1;", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&#xE9;", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<br />", sanitized);
        Assert.Contains("<col span=\"1\" />", sanitized);
        Assert.Contains("<wbr />", sanitized);
    }

    // ═══════════════════════════════════════════════════════════════
    // EPUB-13: ConsumeHtmlBlock resolves relative image paths cleanly
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void MarkdownBookParser_HtmlBlockImage_UsesCleanRelativePath()
    {
        string mdPath = Path.Combine(_tempDir, "doc.md");
        File.WriteAllText(mdPath, "<div><img src=\"images/fig1.png\" alt=\"fig\"/></div>\n");

        using var book = MarkdownBookParser.Open(mdPath);
        var blocks = book.ReadChapterBlocks(0);
        var img = Assert.Single(blocks, b => b.Kind == EpubBlockKind.Image);
        Assert.Equal("images/fig1.png", img.ImagePath);
    }

    // ═══════════════════════════════════════════════════════════════
    // EPUB-07: EpubBook DTD safe load & StarDict bounds
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void EpubBook_Open_IgnoresDoctypeEntitiesSafely()
    {
        string epubPath = Path.Combine(_tempDir, "doctype.epub");
        using (var fs = File.Create(epubPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipText(zip, "mimetype", "application/epub+zip");
            WriteZipText(zip, "META-INF/container.xml", """
                <?xml version="1.0"?>
                <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                  <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
                </container>
                """);
            WriteZipText(zip, "OEBPS/content.opf", """
                <?xml version="1.0" encoding="utf-8"?>
                <!DOCTYPE package [<!ENTITY bomb "BOOM">]>
                <package xmlns="http://www.idpf.org/2007/opf" version="2.0" unique-identifier="id">
                  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                    <dc:identifier id="id">urn:uuid:dtd-test</dc:identifier>
                    <dc:title>Safe Title</dc:title>
                  </metadata>
                  <manifest>
                    <item id="ch1" href="ch1.xhtml" media-type="application/xhtml+xml"/>
                  </manifest>
                  <spine><itemref idref="ch1"/></spine>
                </package>
                """);
            WriteZipText(zip, "OEBPS/ch1.xhtml", "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><p>Hello</p></body></html>");
        }

        using var book = EpubBook.OpenDocument(epubPath);
        Assert.Equal("Safe Title", book.Title);
        Assert.Single(book.Chapters);
    }

    // ═══════════════════════════════════════════════════════════════
    // EPUB-08: EpubCoverRenderer handles invalid dimensions & disposes cleanly
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void EpubCoverRenderer_ReturnsNullOnZeroDimensionsAndRendersValidJpeg()
    {
        string mdPath = Path.Combine(_tempDir, "cover_book.md");
        Directory.CreateDirectory(Path.Combine(_tempDir, "img"));
        using (var bmp = new SKBitmap(32, 32))
        {
            bmp.Erase(SKColors.Coral);
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(_tempDir, "img", "c.png"), data.ToArray());
        }
        File.WriteAllText(mdPath, "# Title\n\n![cover](img/c.png)\n\nParagraph text.");

        using var book = MarkdownBookParser.Open(mdPath);
        Assert.Null(EpubCoverRenderer.RenderFirstPageCover(book, width: 0, height: 100));
        byte[]? jpeg = EpubCoverRenderer.RenderFirstPageCover(book, width: 120, height: 160);
        Assert.NotNull(jpeg);
        Assert.True(jpeg.Length > 2 && jpeg[0] == 0xFF && jpeg[1] == 0xD8);
    }

    // ═══════════════════════════════════════════════════════════════
    // EPUB-09: Empty tokens.txt triggers regeneration
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void PiperVoiceDiscovery_NeedsTokensRegeneration_ReturnsTrueForEmptyFile()
    {
        string emptyTokens = Path.Combine(_tempDir, "tokens.txt");
        File.WriteAllText(emptyTokens, "");
        Assert.True(PiperVoiceDiscovery.NeedsTokensRegeneration(emptyTokens));

        File.WriteAllText(emptyTokens, "a 1\nb 2\n");
        Assert.False(PiperVoiceDiscovery.NeedsTokensRegeneration(emptyTokens));
    }

    // ═══════════════════════════════════════════════════════════════
    // EPUB-11: OpenAL device list parsing & SAPI-to-OpenAL mapping
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void OpenAlAudioPlayer_ParsesDoubleNullDeviceListAndMapsSapiNames()
    {
        byte[] raw = Encoding.UTF8.GetBytes("OpenAL Soft on Speakers (Realtek)\0OpenAL Soft on Headphones\0\0");
        var parsed = OpenAlAudioPlayer.ParseNullTerminatedDeviceList(raw);
        Assert.Equal(["OpenAL Soft on Speakers (Realtek)", "OpenAL Soft on Headphones"], parsed);

        var sapiOutputs = new[]
        {
            new TtsAudioOutputChoice(@"HKEY\MMAudioOut\1", "Speakers (Realtek)"),
            new TtsAudioOutputChoice(@"HKEY\MMAudioOut\2", "Headphones")
        };
        var openAlOutputs = parsed.Select(n => new TtsAudioOutputChoice(n, n)).ToList();

        Assert.Equal(
            "OpenAL Soft on Speakers (Realtek)",
            OpenAlAudioPlayer.ResolveOpenAlDeviceName(@"HKEY\MMAudioOut\1", sapiOutputs, openAlOutputs));
        Assert.Equal(
            "OpenAL Soft on Headphones",
            OpenAlAudioPlayer.ResolveOpenAlDeviceName(@"HKEY\MMAudioOut\2", sapiOutputs, openAlOutputs));
    }

    // ═══════════════════════════════════════════════════════════════
    // EPUB-12: SHA-256 verification & atomic PE extraction
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void FfmpegHelper_VerifySha256AndExtractAtomic_ValidateIntegrityAndPeHeader()
    {
        string sampleZip = Path.Combine(_tempDir, "ffmpeg_test.zip");
        using (var fs = File.Create(sampleZip))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("ffmpeg-9.1/bin/ffmpeg.exe");
            using var s = entry.Open();
            s.Write([(byte)'M', (byte)'Z', 0x90, 0x00, 0x03, 0x00]);
        }

        string realHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(sampleZip)));
        Assert.True(FfmpegHelper.VerifySha256(sampleZip, realHash));
        Assert.False(FfmpegHelper.VerifySha256(sampleZip, new string('0', 64)));

        string targetExe = Path.Combine(_tempDir, "tools", "ffmpeg.exe");
        Assert.True(FfmpegHelper.ExtractFfmpegFromZipAtomic(sampleZip, targetExe, CancellationToken.None));
        Assert.True(File.Exists(targetExe));
        byte[] extracted = File.ReadAllBytes(targetExe);
        Assert.Equal((byte)'M', extracted[0]);
        Assert.Equal((byte)'Z', extracted[1]);

        // Bad PE header must reject and preserve existing targetExe.
        string badZip = Path.Combine(_tempDir, "ffmpeg_bad.zip");
        using (var fs = File.Create(badZip))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("ffmpeg.exe");
            using var s = entry.Open();
            s.Write("NOT_AN_EXE"u8);
        }
        Assert.Throws<InvalidDataException>(() => FfmpegHelper.ExtractFfmpegFromZipAtomic(badZip, targetExe, CancellationToken.None));
        Assert.Equal(extracted, File.ReadAllBytes(targetExe));
    }

    // ═══════════════════════════════════════════════════════════════
    // BUG-03: ReadResourceBytes degrades oversized EPUB entry to null
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void EpubBook_ReadResourceBytes_WhenEntryExceedsMaxBytes_ReturnsNullInsteadOfThrowing()
    {
        string epubPath = Path.Combine(_tempDir, "oversized_resource.epub");
        using (var fs = File.Create(epubPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipText(zip, "mimetype", "application/epub+zip");
            WriteZipText(zip, "META-INF/container.xml",
                """<?xml version="1.0"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>""");
            WriteZipText(zip, "OEBPS/content.opf",
                """<?xml version="1.0"?><package xmlns="http://www.idpf.org/2007/opf" version="2.0" unique-identifier="uid"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>BigRes</dc:title><dc:identifier id="uid">uid-big</dc:identifier></metadata><manifest><item id="c1" href="ch1.xhtml" media-type="application/xhtml+xml"/></manifest><spine><itemref idref="c1"/></spine></package>""");
            WriteZipText(zip, "OEBPS/ch1.xhtml",
                """<html xmlns="http://www.w3.org/1999/xhtml"><body><p>Contenido suficientemente largo para superar el límite.</p></body></html>""");
        }

        using var book = EpubBook.Open(epubPath);
        Assert.NotNull(book.ReadResourceBytes("OEBPS/ch1.xhtml"));
        Assert.Null(book.ReadResourceBytes("OEBPS/ch1.xhtml", maxBytes: 16));
    }

    private static void WriteZipText(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
        using var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        sw.Write(content);
    }
}
