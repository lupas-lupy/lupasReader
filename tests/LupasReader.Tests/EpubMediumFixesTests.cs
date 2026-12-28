using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using LupasReader.Services.Epub;
using Xunit;

namespace LupasReader.Tests;

public sealed class EpubMediumFixesTests : IDisposable
{
    private readonly string _tempDir;

    public EpubMediumFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_EpubMed_{Guid.NewGuid():N}");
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

    // EPUB-14: Split paragraph preserves AnchorIds on head and clears on tail
    [Fact]
    public void PaginateBlocks_SplitParagraph_PreservesAnchorIdsOnHeadOnly()
    {
        var longText = string.Join(" ", Enumerable.Repeat("palabra", 120));
        var para = new EpubContentBlock(
            EpubBlockKind.Paragraph,
            [new EpubInlineSpan(longText)],
            AnchorIds: ["anchor-start"]);

        var pages = EpubHtmlParser.PaginateBlocks(
            [para],
            usableHeight: 160,
            contentWidth: 320,
            fontSize: 16,
            lineHeight: 1.5,
            measurePageHeight: blocks => blocks.Sum(b =>
                Math.Max(24, b.Inlines.Sum(s => s.Text.Length) / 4.0)),
            avoidWidowsOrphans: false);

        Assert.True(pages.Count >= 2);
        Assert.NotNull(pages[0][0].AnchorIds);
        Assert.Contains("anchor-start", pages[0][0].AnchorIds!);
        Assert.True(pages[0][0].ContinuesOnNextPage);
        Assert.Null(pages[1][0].AnchorIds);
        Assert.True(pages[1][0].ContinuesFromPreviousPage);
    }

    // EPUB-15: SafeUnescapeDataString & ResolveRelativePath avoid double unescape and malformed % crash
    [Fact]
    public void ResolveRelativePath_And_HtmlLink_HandleEscapedPercentAndMalformedPercent()
    {
        Assert.Equal("text/file%20name.xhtml", EpubBook.ResolveRelativePath("text/ch1.xhtml", "file%2520name.xhtml"));
        Assert.Equal("text/part#1.xhtml", EpubBook.ResolveRelativePath("text/ch1.xhtml", "part%231.xhtml#frag"));
        Assert.Equal("100%done", EpubBook.SafeUnescapeDataString("100%done"));

        var blocks = EpubHtmlParser.Parse(
            """<html><body><p><a href="part%231.xhtml#note%ZZ">Ver</a></p></body></html>""",
            "text/ch1.xhtml");
        Assert.Single(blocks);
        Assert.Equal("text/part#1.xhtml#note%ZZ", blocks[0].Inlines[0].LinkHref);
    }

    // EPUB-16 & EPUB-17: CSS rgba transparent, border rgb spaces, margin auto, @ inside strings, @media screen
    [Fact]
    public void EpubCssParser_HandlesRgbaAlpha_BorderRgb_MarginAuto_QuotesAndMedia()
    {
        Assert.False(EpubStylesheet.TryNormalizeColor("rgba(0, 0, 0, 0)", out _));
        Assert.False(EpubStylesheet.TryNormalizeColor("rgba(10, 20, 30, 0.0)", out _));
        Assert.True(EpubStylesheet.TryNormalizeColor("rgba(255, 0, 128, 0.8)", out var semiHex));
        Assert.Equal("#FF0080", semiHex);

        var sheet = new EpubStylesheet();
        sheet.MergeFrom("""
            @media print { .screen-only { color: #ff0000; } }
            @media screen { .note { border: 2px solid rgb(200, 100, 50); margin: 1em auto; } }
            .mail::after { content: "a@b.com"; }
            .after { color: #00ff00; }
            """);

        var noteEl = System.Xml.Linq.XElement.Parse("""<div class="note">x</div>""");
        var noteStyle = EpubStylesheet.BuildBlockStyle(sheet.ResolveElementDeclarations(noteEl, []));
        Assert.NotNull(noteStyle);
        Assert.Equal("#C86432", noteStyle!.BorderColorHex);
        Assert.Equal(2, noteStyle.BorderTopPx);
        Assert.Equal(18, noteStyle.MarginTopPx);
        Assert.Equal(0, noteStyle.MarginLeftPx);

        var afterEl = System.Xml.Linq.XElement.Parse("""<p class="after">y</p>""");
        var afterStyle = EpubStylesheet.BuildBlockStyle(sheet.ResolveElementDeclarations(afterEl, []));
        Assert.NotNull(afterStyle);
        Assert.Equal("#00FF00", afterStyle!.ColorHex);

        var printOnlyEl = System.Xml.Linq.XElement.Parse("""<p class="screen-only">z</p>""");
        Assert.Null(EpubStylesheet.BuildBlockStyle(sheet.ResolveElementDeclarations(printOnlyEl, []))?.ColorHex);
    }

    // EPUB-19: Multi-field sametypesequence + empty sametypesequence + folded diacritic lookup
    [Fact]
    public void StarDictDictionary_ParsesMultiFieldSameTypeSequence_AndFindsAccentedWord()
    {
        string stem = "multi";
        string ifoPath = Path.Combine(_tempDir, stem + ".ifo");
        string idxPath = Path.Combine(_tempDir, stem + ".idx");
        string dictPath = Path.Combine(_tempDir, stem + ".dict");

        byte[] payload = Encoding.UTF8.GetBytes("pronunciación\0<b>hola</b> mundo");
        File.WriteAllBytes(dictPath, payload);

        using (var idxMs = new MemoryStream())
        {
            idxMs.Write(Encoding.UTF8.GetBytes("árbol"));
            idxMs.WriteByte(0);
            Span<byte> buf = stackalloc byte[8];
            BinaryPrimitives.WriteUInt32BigEndian(buf[..4], 0);
            BinaryPrimitives.WriteUInt32BigEndian(buf[4..], (uint)payload.Length);
            idxMs.Write(buf);
            File.WriteAllBytes(idxPath, idxMs.ToArray());
        }

        File.WriteAllText(ifoPath, $"""
            StarDict's dict ifo file
            version=2.4.2
            wordcount=1
            idxfilesize={new FileInfo(idxPath).Length}
            bookname=TestMulti
            sametypesequence=th
            """);

        var dict = StarDictDictionary.TryOpen(ifoPath);
        Assert.NotNull(dict);

        var hits = dict!.Lookup("arbol");
        Assert.Single(hits);
        Assert.Equal("árbol", hits[0].MatchedWord);
        Assert.DoesNotContain("\0", hits[0].Definition, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>", hits[0].Definition, StringComparison.Ordinal);
        Assert.Contains("pronunciación", hits[0].Definition);
        Assert.Contains("hola mundo", hits[0].Definition);
    }

    // EPUB-21: HTML table preserves inline styles/links and does not flatten nested table rows
    [Fact]
    public void EpubHtmlParser_Table_PreservesLinksAndIgnoresNestedTableRows()
    {
        const string html = """
            <html><body>
              <table>
                <tr>
                  <td><a href="other.xhtml#x">Enlace</a></td>
                  <td><table><tr><td>Nested</td></tr></table></td>
                </tr>
              </table>
            </body></html>
            """;

        var blocks = EpubHtmlParser.Parse(html, "text/ch1.xhtml");
        Assert.Single(blocks);
        Assert.Equal(EpubBlockKind.Table, blocks[0].Kind);
        Assert.Single(blocks[0].TableRows!);
        Assert.Equal("text/other.xhtml#x", blocks[0].TableRows![0].Cells[0].Inlines[0].LinkHref);
    }

    // EPUB-22: GetWavDurationMs handles valid 0-byte chunks without aborting
    [Fact]
    public void GetWavDurationMs_HandlesZeroByteJunkChunk()
    {
        string wavPath = Path.Combine(_tempDir, "zero_junk.wav");
        const int sampleRate = 8000;
        const int dataBytes = 16000; // 1000 ms @ 16-bit mono 8kHz

        using (var fs = File.Create(wavPath))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write(Encoding.ASCII.GetBytes("RIFF"));
            bw.Write(36 + 8 + dataBytes);
            bw.Write(Encoding.ASCII.GetBytes("WAVE"));
            bw.Write(Encoding.ASCII.GetBytes("JUNK"));
            bw.Write(0); // 0-byte chunk
            bw.Write(Encoding.ASCII.GetBytes("fmt "));
            bw.Write(16);
            bw.Write((short)1);
            bw.Write((short)1);
            bw.Write(sampleRate);
            bw.Write(sampleRate * 2);
            bw.Write((short)2);
            bw.Write((short)16);
            bw.Write(Encoding.ASCII.GetBytes("data"));
            bw.Write(dataBytes);
            bw.Write(new byte[dataBytes]);
        }

        Assert.Equal(1000, AudioExportService.GetWavDurationMs(wavPath));
    }

    // EPUB-23: Markdown links, inline images, snake_case underscores, unclosed HTML tag, pre-H1 title
    [Fact]
    public void MarkdownBookParser_FixesLinksImagesUnderscoresHtmlAndIntroTitle()
    {
        var linkSpans = MarkdownBookParser.ParseInlines("Ver [guía](https://example.com/a) y <a href=\"#n1\">nota</a>.");
        Assert.Contains(linkSpans, s => s.Text == "guía" && s.LinkHref == "https://example.com/a");
        Assert.Contains(linkSpans, s => s.Text == "nota" && s.LinkHref == "#n1");

        var snakeSpans = MarkdownBookParser.ParseInlines("usa snake_case_name y ![pic](a.png)");
        Assert.DoesNotContain(snakeSpans, s => s.Italic && s.Text == "case");
        Assert.Contains(snakeSpans, s => s.Text.Contains("snake_case_name"));
        Assert.DoesNotContain(snakeSpans, s => s.Underline && s.Text == "pic");

        string mdPath = Path.Combine(_tempDir, "intro_html.md");
        File.WriteAllText(mdPath, """
            Texto de introducción.

            <div>bloque sin cerrar

            # Capítulo Uno

            Contenido real.

            # Capítulo Dos

            Más contenido.
            """);
        using var book = MarkdownBookParser.Open(mdPath);
        Assert.Equal(3, book.Chapters.Count);
        Assert.NotEqual(book.Chapters[0].Title, book.Chapters[1].Title);
        Assert.Equal("Capítulo Uno", book.Chapters[1].Title);
        Assert.Equal("Capítulo Dos", book.Chapters[2].Title);
    }

    // EPUB-24: FB2 language, AnchorIds, links/notes, table, poem metadata, prebuilt ResolveInternalLink
    [Fact]
    public void Fb2Parser_ParsesLangAnchorsNoteLinksTablePoemAndPrebuiltResolution()
    {
        string fb2Path = Path.Combine(_tempDir, "rich.fb2");
        File.WriteAllText(fb2Path, """
            <?xml version="1.0" encoding="utf-8"?>
            <FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0" xmlns:l="http://www.w3.org/1999/xlink">
              <description>
                <title-info>
                  <book-title>Libro FB2</book-title>
                  <lang>es</lang>
                </title-info>
              </description>
              <body>
                <section id="s1">
                  <title><p>Uno</p></title>
                  <p>Texto con nota<a l:href="#n1" type="note">1</a>.</p>
                  <poem>
                    <title><p>Oda</p></title>
                    <stanza><v>Verso uno</v></stanza>
                    <text-author>Poeta</text-author>
                  </poem>
                  <table>
                    <tr><th>Col A</th><th align="right">Col B</th></tr>
                    <tr><td>1</td><td align="right">2</td></tr>
                  </table>
                </section>
              </body>
              <body name="notes">
                <section id="n1">
                  <title><p>Nota 1</p></title>
                  <p>Explicación detallada.</p>
                </section>
              </body>
            </FictionBook>
            """);

        using var book = Fb2Parser.Open(fb2Path);
        Assert.Equal("es", book.Language);
        var ch0 = book.ReadChapterBlocks(0);
        Assert.Contains(ch0, b => b.Inlines.Any(s => s.LinkHref == "#n1" && s.IsFootnoteRef));
        Assert.Contains(ch0, b => b.Kind == EpubBlockKind.Table && b.TableRows!.Count == 2);
        Assert.Contains(ch0, b => b.Inlines.Any(s => s.Text.Contains("Oda")));
        Assert.Contains(ch0, b => b.Inlines.Any(s => s.Text.Contains("Poeta")));

        var resolved = book.ResolveInternalLink(0, "#n1");
        Assert.Equal(1, resolved.ChapterIndex);
        Assert.True(resolved.IsFootnoteTarget);
        Assert.Contains("Explicación detallada", resolved.FootnoteText ?? "");
    }

    // EPUB-25: TextBookParser decodes Windows-1252 Spanish accents without U+FFFD
    [Fact]
    public void TextBookParser_DecodesWindows1252WithoutReplacementChar()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string txtPath = Path.Combine(_tempDir, "ansi.txt");
        byte[] win1252 = Encoding.GetEncoding(1252).GetBytes("España: canción, niño y corazón.");
        File.WriteAllBytes(txtPath, win1252);

        using var book = TextBookParser.Open(txtPath);
        var blocks = book.ReadChapterBlocks(0);
        string text = string.Concat(blocks.SelectMany(b => b.Inlines).Select(s => s.Text));
        Assert.DoesNotContain("\uFFFD", text);
        Assert.Contains("España", text);
        Assert.Contains("canción", text);
        Assert.Contains("niño", text);
    }

    // SEC-09: TextBookParser acota el tamaño de TXT/MD antes de leerlo
    [Fact]
    public void TextBookParser_Open_RejectsOversizedFile()
    {
        string txtPath = Path.Combine(_tempDir, "big.txt");
        File.WriteAllText(txtPath, new string('a', 200));

        Assert.Throws<InvalidDataException>(() => TextBookParser.Open(txtPath, maxBytes: 100));

        using var book = TextBookParser.Open(txtPath); // techo por defecto: no se dispara
        Assert.NotNull(book);
    }

    // SEC-10: Fb2Parser limita los binarios base64 y omite los excesivos
    [Fact]
    public void Fb2Parser_OversizedBinaryIsSkipped()
    {
        string b64 = Convert.ToBase64String([1, 2, 3, 4]); // 8 chars → estimación 6 bytes
        string fb2 =
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
            "<FictionBook xmlns=\"http://www.gribuser.ru/xml/fictionbook/2.0\" " +
            "xmlns:l=\"http://www.gribuser.ru/xml/fictionbook/2.0\">\n" +
            "  <description><title-info><book-title>T</book-title>" +
            "<coverpage><image l:href=\"#b1\"/></coverpage></title-info></description>\n" +
            "  <body><section><p>Hola</p></section></body>\n" +
            $"  <binary id=\"b1\" content-type=\"image/png\">{b64}</binary>\n" +
            "</FictionBook>\n";
        string fb2Path = Path.Combine(_tempDir, "book.fb2");
        File.WriteAllText(fb2Path, fb2);

        using (var book = Fb2Parser.Open(fb2Path, maxBinaryBytes: 4)) // estimación 6 > 4 → se omite
            Assert.Null(book.CoverBytes);

        using (var book = Fb2Parser.Open(fb2Path)) // techo por defecto: se incluye
            Assert.NotNull(book.CoverBytes);
    }

    // CONC-10: política de descarte en pausa con cola llena (sin deadlock del worker TTS)
    [Fact]
    public void OpenAlAudioPlayer_ShouldDropWhenQueueFull_Policy()
    {
        Assert.False(OpenAlAudioPlayer.ShouldDropWhenQueueFull(false, OpenAlAudioPlayer.PauseGraceMs * 2));
        Assert.False(OpenAlAudioPlayer.ShouldDropWhenQueueFull(true, OpenAlAudioPlayer.PauseGraceMs - 1));
        Assert.True(OpenAlAudioPlayer.ShouldDropWhenQueueFull(true, OpenAlAudioPlayer.PauseGraceMs));
    }

    // EBOOK-06: DecodeTextBytes respeta BOM y la codificación declarada
    [Fact]
    public void EpubBook_DecodeTextBytes_RespectsBomAndDeclaredEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        // UTF-16 LE con BOM.
        byte[] utf16 = new byte[2 + "hola".Length * 2];
        utf16[0] = 0xFF;
        utf16[1] = 0xFE;
        Encoding.Unicode.GetBytes("hola").CopyTo(utf16, 2);
        Assert.Equal("hola", EpubBook.DecodeTextBytes(utf16));

        // windows-1252 (occidental) con declaración XML.
        string xml = "<?xml version=\"1.0\" encoding=\"windows-1252\"?><p>Español: canción, niño</p>";
        byte[] cp1252 = Encoding.GetEncoding("windows-1252").GetBytes(xml);
        Assert.Contains("canción", EpubBook.DecodeTextBytes(cp1252));

        // windows-1251 (cirílico) con declaración XML.
        string xmlCs = "<?xml version=\"1.0\" encoding=\"windows-1251\"?><p>Привет мир</p>";
        byte[] cp1251 = Encoding.GetEncoding("windows-1251").GetBytes(xmlCs);
        Assert.Contains("Привет", EpubBook.DecodeTextBytes(cp1251));

        // UTF-8 puro (sin BOM ni declaración).
        Assert.Contains("cañón", EpubBook.DecodeTextBytes(Encoding.UTF8.GetBytes("cañón")));
    }

    // EBOOK-03: la partición de párrafo largo respeta la altura máxima (base-once)
    [Fact]
    public void PaginateBlocks_LongParagraphSplit_RespectsPageHeight()
    {
        string text = string.Join(" ", Enumerable.Range(0, 80).Select(i => $"palabra{i}"));
        var para = new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan(text)]);
        Func<IReadOnlyList<EpubContentBlock>, double> measure =
            ps => ps.Sum(b => b.Inlines.Sum(s => s.Text.Length));

        var pages = EpubHtmlParser.PaginateBlocks([para], 140, 400, 14, 1.2, measure, avoidWidowsOrphans: false);

        Assert.True(pages.Count >= 2);
        foreach (var page in pages)
            Assert.True(measure(page) <= 140, $"página demasiado alta: {measure(page)}");

        var joined = string.Concat(pages.SelectMany(p => p.SelectMany(b => b.Inlines)).Select(i => i.Text));
        Assert.Contains("palabra0", joined);
        Assert.Contains("palabra79", joined);
    }

    // EPUB-26: PiperVoiceCatalog.IsInstalled finds flat/nested voice and ignores .prepared and 0-byte files
    [Fact]
    public void PiperVoiceCatalog_IsInstalled_FindsManualLayoutAndIgnoresPreparedAndEmpty()
    {
        string root = Path.Combine(_tempDir, "voices");
        string manualDir = Path.Combine(root, "custom_flat");
        Directory.CreateDirectory(manualDir);
        string voiceId = "es_ES-davefx-medium";
        File.WriteAllBytes(Path.Combine(manualDir, $"{voiceId}.onnx"), [1, 2, 3]);

        Assert.True(PiperVoiceCatalog.IsInstalled(voiceId, root));

        string emptyDir = Path.Combine(root, "empty");
        Directory.CreateDirectory(emptyDir);
        string emptyId = "en_US-lessac-medium";
        File.WriteAllBytes(Path.Combine(emptyDir, $"{emptyId}.onnx"), []);
        Assert.False(PiperVoiceCatalog.IsInstalled(emptyId, root));

        string preparedDir = Path.Combine(root, ".prepared", "abc123");
        Directory.CreateDirectory(preparedDir);
        string prepId = "fr_FR-siwis-medium";
        File.WriteAllBytes(Path.Combine(preparedDir, $"{prepId}.onnx"), [1, 2, 3]);
        Assert.False(PiperVoiceCatalog.IsInstalled(prepId, root));
    }

    // SEC-06: EnsureSherpaReady nunca modifica ficheros del usuario in-place; prepara sobre la copia .prepared
    [Fact]
    public void PiperVoiceDiscovery_EnsureSherpaReady_LeavesOriginalFilesUntouched()
    {
        string voiceDir = Path.Combine(_tempDir, "voice");
        Directory.CreateDirectory(voiceDir);
        string modelPath = Path.Combine(voiceDir, "es_ES-test-medium.onnx");
        string configPath = modelPath + ".json";
        byte[] originalModel = [0x08, 0x01]; // protobuf: field 1 varint → sin metadata comment=piper
        File.WriteAllBytes(modelPath, originalModel);
        File.WriteAllText(configPath,
            "{\"language\":{\"name_english\":\"Spanish\"},\"phoneme_id_map\":{\"a\":[1],\"b\":[2]}}");

        var voice = new DiscoveredPiperVoice(
            Id: "sherpa:es_ES-test-medium",
            DisplayName: "test",
            LanguageCode: "es-ES",
            LanguageName: "Spanish",
            ModelPath: modelPath,
            ConfigJsonPath: configPath,
            TokensPath: Path.Combine(voiceDir, "tokens.txt"),
            VoiceFolder: voiceDir);

        DiscoveredPiperVoice? prepared = null;
        try
        {
            prepared = PiperVoiceDiscovery.EnsureSherpaReady(voice);

            // Originales intactos: sin append al .onnx ni tokens.txt nuevo en la carpeta del usuario.
            Assert.Equal(originalModel, File.ReadAllBytes(modelPath));
            Assert.False(File.Exists(Path.Combine(voiceDir, "tokens.txt")));

            // La preparación ocurrió sobre la copia .prepared.
            Assert.NotEqual(modelPath, prepared.ModelPath);
            Assert.Contains(".prepared", prepared.ModelPath);
            Assert.Contains("a 1", File.ReadAllText(prepared.TokensPath));
            Assert.Contains("b 2", File.ReadAllText(prepared.TokensPath));
            Assert.True(new FileInfo(prepared.ModelPath).Length > originalModel.Length);
        }
        finally
        {
            try
            {
                string? preparedDir = prepared?.ModelPath is string mp ? Path.GetDirectoryName(mp) : null;
                if (preparedDir != null && Directory.Exists(preparedDir))
                    Directory.Delete(preparedDir);
            }
            catch { }
        }
    }

    // EPUB-27: WriteWavHeader uint bounds, CompositeTtsService.SupportsPitch, EscapeXmlWithMap control chars
    [Fact]
    public void TtsHelpers_GuardWavHeader_SupportsPitch_AndEscapeXmlControlChars()
    {
        using var ms = new MemoryStream();
        Assert.Throws<ArgumentOutOfRangeException>(() => SherpaTtsService.WriteWavHeader(ms, 22050, 1, 16, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SherpaTtsService.WriteWavHeader(ms, 22050, 1, 16, uint.MaxValue));

        long over2Gb = (long)int.MaxValue + 100;
        SherpaTtsService.WriteWavHeader(ms, 22050, 1, 16, over2Gb);
        ms.Position = 4;
        using var br = new BinaryReader(ms);
        Assert.Equal((uint)(36 + over2Gb), br.ReadUInt32());
        ms.Position = 40;
        Assert.Equal((uint)over2Gb, br.ReadUInt32());

        using var comp = new CompositeTtsService(new NullTtsService(), sherpa: null);
        Assert.False(comp.SupportsPitch(null));

        if (OperatingSystem.IsWindows())
        {
            string input = "A\u0001&B";
            var (escaped, map) = WindowsTtsService.EscapeXmlWithMap(input);
            Assert.Equal("A&amp;B", escaped);
            Assert.Equal([0, 2, 2, 2, 2, 2, 3], map);
        }
    }

    // BUG-06: EpubCssParser.ParseDeclarations respects semicolons inside quotes and url(...)
    [Fact]
    public void EpubCssParser_ParseDeclarations_PreservesSemicolonsInDataUriAndQuotes()
    {
        const string cssBody =
            "background: url(data:image/png;base64,iVBORw0KGgo=) no-repeat; " +
            "font-family: \"A; B\", 'C\\'; D'; " +
            "color: #112233 !important;";

        var decls = EpubStylesheet.ParseDeclarations(cssBody);

        Assert.Equal(3, decls.Count);
        Assert.Equal("url(data:image/png;base64,iVBORw0KGgo=) no-repeat", decls["background"]);
        Assert.Equal("\"A; B\", 'C\\'; D'", decls["font-family"]);
        Assert.Equal("#112233", decls["color"]);
    }
}
