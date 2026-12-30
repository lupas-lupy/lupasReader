using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using LupasReader.Services.Epub;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 10B — EPUB parsing, CSS, TOC y XML:
/// EPUB-09, EPUB-12, EPUB-13, EPUB-20, EPUB-22, EPUB-28, EPUB-31, EPUB-32.
/// </summary>
public sealed class Block10BEpubParsingTests : IDisposable
{
    private readonly string _tempDir;

    public Block10BEpubParsingTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "lupas_b10b_" + Guid.NewGuid().ToString("N"));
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

    // ── EPUB-09: Preserves #fragment in TOC (NAV/NCX) ──

    [Fact]
    public void EpubBook_ResolveRelativePathWithFragment_PreservesFragment()
    {
        Assert.Equal("OEBPS/p1.xhtml#sec1", EpubBook.ResolveRelativePathWithFragment("OEBPS/nav.xhtml", "p1.xhtml#sec1"));
        Assert.Equal("OEBPS/Text/ch1.xhtml#part-2", EpubBook.ResolveRelativePathWithFragment("OEBPS/toc.ncx", "Text/ch1.xhtml#part-2"));
        Assert.Equal("OEBPS/p1.xhtml", EpubBook.ResolveRelativePathWithFragment("OEBPS/nav.xhtml", "p1.xhtml"));
    }

    [Fact]
    public void EpubBook_Open_PreservesTocFragmentsAndHandlesUrlEncodedOpfPath()
    {
        string path = Path.Combine(_tempDir, "encoded_opf.epub");
        using (var fs = File.Create(path))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var mime = zip.CreateEntry("mimetype", CompressionLevel.NoCompression);
            using (var w = new StreamWriter(mime.Open(), new UTF8Encoding(false)))
                w.Write("application/epub+zip");

            var container = zip.CreateEntry("META-INF/container.xml");
            using (var w = new StreamWriter(container.Open(), Encoding.UTF8))
                w.Write("""
                    <?xml version="1.0" encoding="UTF-8"?>
                    <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                      <rootfiles>
                        <rootfile full-path="OEBPS/My%20Book.opf" media-type="application/oebps-package+xml"/>
                      </rootfiles>
                    </container>
                    """);

            var opf = zip.CreateEntry("OEBPS/My Book.opf");
            using (var w = new StreamWriter(opf.Open(), Encoding.UTF8))
                w.Write("""
                    <?xml version="1.0" encoding="UTF-8"?>
                    <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="id">
                      <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                        <dc:identifier id="id">urn:uuid:22222222-2222-2222-2222-222222222222</dc:identifier>
                        <dc:title>Encoded Book</dc:title>
                      </metadata>
                      <manifest>
                        <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
                        <item id="p1" href="p1.xhtml" media-type="application/xhtml+xml"/>
                      </manifest>
                      <spine>
                        <itemref idref="p1"/>
                      </spine>
                    </package>
                    """);

            var nav = zip.CreateEntry("OEBPS/nav.xhtml");
            using (var w = new StreamWriter(nav.Open(), Encoding.UTF8))
                w.Write("""
                    <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops">
                      <body><nav epub:type="toc"><ol><li><a href="p1.xhtml#sec1">Section 1</a></li></ol></nav></body>
                    </html>
                    """);

            var p1 = zip.CreateEntry("OEBPS/p1.xhtml");
            using (var w = new StreamWriter(p1.Open(), Encoding.UTF8))
                w.Write("""<html xmlns="http://www.w3.org/1999/xhtml"><body><h2 id="sec1">Sec 1</h2><p>Body</p></body></html>""");
        }

        using var book = EpubBook.Open(path);
        Assert.Equal("Encoded Book", book.Title);
        Assert.Single(book.Toc);
        Assert.Equal("OEBPS/p1.xhtml#sec1", book.Toc[0].Href);
    }

    // ── EPUB-22: Duplicate spine hrefs resolve in context order ──

    [Fact]
    public void EpubBook_ResolveTocChapterIndex_HandlesDuplicateSpineHrefs()
    {
        var map = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase)
        {
            ["OEBPS/shared.xhtml"] = [0, 3, 7],
            ["OEBPS/other.xhtml"] = [2]
        };

        int last = 0;
        Assert.Equal(0, EpubBook.ResolveTocChapterIndex(map, "OEBPS/shared.xhtml", ref last));
        Assert.Equal(2, EpubBook.ResolveTocChapterIndex(map, "OEBPS/other.xhtml", ref last));
        Assert.Equal(3, EpubBook.ResolveTocChapterIndex(map, "OEBPS/shared.xhtml", ref last));
        Assert.Equal(7, EpubBook.ResolveTocChapterIndex(map, "OEBPS/shared.xhtml", ref last, advanceIfDuplicate: true));
    }

    // ── EPUB-12 & EPUB-31: CSS shorthand expansion, clamping, rgb(), and !important ──

    [Fact]
    public void EpubStylesheet_ExpandsShorthandsClampsAndRespectsImportant()
    {
        var css = EpubStylesheet.Parse("""
            p { margin: 0; margin-bottom: 6px; padding-top: 2000px; color: #ff0000 !important; }
            p.scene-break { margin: 2em 0; color: #0000ff; }
            """);

        var el = new XElement("p", new XAttribute("class", "scene-break"));
        var decls = css.ResolveElementDeclarations(el, []);
        var style = EpubStylesheet.BuildBlockStyle(decls);

        Assert.NotNull(style);
        // margin: 2em 0 (p.scene-break) sobrescribe margin-bottom: 6px (p) con 2em (36px) y deja left/right en 0.
        Assert.Equal(36, style!.MarginBottomPx);
        Assert.Equal(0, style.MarginLeftPx);
        Assert.Equal(120, style.PaddingTopPx);
        Assert.Equal("#FF0000", style.ColorHex);
    }

    [Fact]
    public void EpubStylesheet_BuildInlineStyle_ParsesRgbBackground()
    {
        var decls = EpubStylesheet.ParseDeclarations("background: rgb(255, 255, 0) no-repeat");
        var inlineStyle = EpubStylesheet.BuildInlineStyle(decls);

        Assert.Equal("#FFFF00", inlineStyle.BackgroundHex);
    }

    // ── EPUB-13: PaginateBlocks splits Quote and ListItem preserving Style ──

    [Fact]
    public void EpubHtmlParser_PaginateBlocks_SplitsQuoteAndListItem()
    {
        string text = string.Join(" ", Enumerable.Repeat("word", 60));
        var style = new EpubBlockStyle(FontScale: 1.2);
        var quote = new EpubContentBlock(EpubBlockKind.Quote, [new EpubInlineSpan(text)], Style: style);
        var listItem = new EpubContentBlock(EpubBlockKind.ListItem, [new EpubInlineSpan(text)], Style: style);

        double Measure(IReadOnlyList<EpubContentBlock> blocks)
            => blocks.Sum(b => b.Inlines.Sum(s => s.Text.Length) * 2.0);

        var qPages = EpubHtmlParser.PaginateBlocks([quote], 200, 400, 16, 1.4, Measure);
        Assert.True(qPages.Count > 1);
        Assert.Equal(EpubBlockKind.Quote, qPages[0][0].Kind);
        Assert.True(qPages[0][0].ContinuesOnNextPage);
        Assert.True(qPages[1][0].ContinuesFromPreviousPage);
        Assert.Equal(1.2, qPages[1][0].Style?.FontScale);

        var liPages = EpubHtmlParser.PaginateBlocks([listItem], 200, 400, 16, 1.4, Measure);
        Assert.True(liPages.Count > 1);
        Assert.Equal(EpubBlockKind.ListItem, liPages[1][0].Kind);
        Assert.True(liPages[1][0].ContinuesFromPreviousPage);
    }

    // ── EPUB-20: Markdown heading '#', .svg rejection, literal '%', <img> inside <li>/<a> ──

    [Fact]
    public void MarkdownBookParser_PreservesTrailingHashInHeadingAndRejectsSvg()
    {
        string mdPath = Path.Combine(_tempDir, "csharp.md");
        File.WriteAllText(mdPath, "# Guía de C#\n\nTexto de prueba.", Encoding.UTF8);

        using var book = MarkdownBookParser.Open(mdPath);
        Assert.Equal("Guía de C#", book.Title);

        string svgPath = Path.Combine(_tempDir, "icon.svg");
        File.WriteAllText(svgPath, "<svg/>", Encoding.UTF8);
        Assert.Null(MarkdownBookParser.ResolveLocalImage(_tempDir, "icon.svg"));

        // Literal '%' must not throw UriFormatException
        string pctPath = Path.Combine(_tempDir, "100%_test.png");
        File.WriteAllBytes(pctPath, [1, 2, 3, 4]);
        Assert.NotNull(MarkdownBookParser.ResolveLocalImage(_tempDir, "100%_test.png"));
    }

    [Fact]
    public void EpubHtmlParser_ExtractsImagesInsideLiAndAnchor()
    {
        string html = """
            <html xmlns="http://www.w3.org/1999/xhtml">
              <body>
                <ul><li>Item text <img src="img1.png" alt="one"/></li></ul>
                <a href="https://example.com"><img src="img2.png" alt="two"/></a>
              </body>
            </html>
            """;

        var blocks = EpubHtmlParser.Parse(html, "OEBPS/ch1.xhtml");
        var imgs = blocks.Where(b => b.Kind == EpubBlockKind.Image).ToList();
        Assert.Equal(2, imgs.Count);
        Assert.Contains(imgs, b => b.ImagePath == "OEBPS/img1.png");
        Assert.Contains(imgs, b => b.ImagePath == "OEBPS/img2.png");
    }

    // ── EPUB-28: XML hardening ignores external DTD/entities ──

    [Fact]
    public void EpubHtmlParser_IgnoresDtdAndExternalEntities()
    {
        string xhtml = """
            <!DOCTYPE html [
              <!ENTITY xxe SYSTEM "file:///nonexistent/secret.txt">
            ]>
            <html xmlns="http://www.w3.org/1999/xhtml">
              <body><p>Safe text &xxe;</p></body>
            </html>
            """;

        var blocks = EpubHtmlParser.Parse(xhtml, "OEBPS/ch1.xhtml");
        Assert.NotEmpty(blocks);
    }

    // ── EPUB-32: FB2 coverId with fragment + lazy binary decoding ──

    [Fact]
    public void Fb2Parser_ExtractBinaryId_StripsPrefixAndFragment()
    {
        Assert.Equal("cover.jpg", Fb2Parser.ExtractBinaryId("book.fb2#cover.jpg"));
        Assert.Equal("cover.jpg", Fb2Parser.ExtractBinaryId("#cover.jpg"));
        Assert.Equal("cover.jpg", Fb2Parser.ExtractBinaryId("cover.jpg"));
    }

    [Fact]
    public void Fb2Parser_Open_DecodesCoverWithFragmentAndLazyBinaries()
    {
        byte[] sampleBytes = [0x89, 0x50, 0x4E, 0x47];
        string b64 = Convert.ToBase64String(sampleBytes);
        string fb2Path = Path.Combine(_tempDir, "sample.fb2");
        File.WriteAllText(fb2Path, $"""
            <?xml version="1.0" encoding="utf-8"?>
            <FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0" xmlns:l="http://www.w3.org/1999/xlink">
              <description>
                <title-info>
                  <book-title>FB2 Lazy Test</book-title>
                  <coverpage><image l:href="doc.fb2#cover.png"/></coverpage>
                </title-info>
              </description>
              <body>
                <section><title><p>Ch 1</p></title><p>Hello <image l:href="#img1.png"/></p></section>
              </body>
              <binary id="cover.png" content-type="image/png">{b64}</binary>
              <binary id="img1.png" content-type="image/png">{b64}</binary>
            </FictionBook>
            """, Encoding.UTF8);

        using var book = Fb2Parser.Open(fb2Path);
        Assert.Equal(sampleBytes, book.CoverBytes);
        Assert.Equal(sampleBytes, book.ReadResourceBytes("img1.png"));
    }
}
