using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using LupasReader.Data;
using LupasReader.Services.Epub;
using Xunit;

namespace LupasReader.Tests;

public sealed class EbookCoverageTests : IDisposable
{
    private readonly string _tempDir;

    public EbookCoverageTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_EbookCov_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore transient locks on Windows.
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // 1. EbookAnnotationRepository CRUD
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void EbookAnnotationRepository_BookmarksHighlightsAndComicBookmarks_CrudRoundTrip()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "ann_crud.db"));
        var repo = new EbookAnnotationRepository(db);
        string bookPath = Path.Combine(_tempDir, "Novela.epub");
        string comicPath = Path.Combine(_tempDir, "Comic.cbz");

        // Ebook bookmarks
        var bm1 = repo.AddBookmark(bookPath, 1, 2, "Cap 2 - p3");
        var bm2 = repo.AddBookmark(bookPath, 0, 0, "Inicio");
        var bms = repo.GetBookmarks(bookPath);
        Assert.Equal(2, bms.Count);
        Assert.Equal(bm2.Id, bms[0].Id); // Ordered by ChapterIndex ASC
        Assert.Equal(bm1.Id, bms[1].Id);

        repo.DeleteBookmark(bm1.Id);
        Assert.Single(repo.GetBookmarks(bookPath));

        // Ebook highlights (create, update note, delete)
        var hl = repo.AddHighlight(bookPath, 2, 4, 10, 25, "#FFE066", "texto citado", "nota inicial");
        var hls = repo.GetHighlights(bookPath);
        Assert.Single(hls);
        Assert.Equal("nota inicial", hls[0].Note);

        repo.UpdateHighlightNote(hl.Id, "nota editada");
        hls = repo.GetHighlights(bookPath);
        Assert.Equal("nota editada", hls[0].Note);

        repo.DeleteHighlight(hl.Id);
        Assert.Empty(repo.GetHighlights(bookPath));

        // Multi-block highlight round-trip (Option B)
        var multi = repo.AddHighlight(bookPath, 1, 2, 5, 18, "#8CE99A", "inicio\n\nfin", "nota multi", endBlockIndex: 4);
        Assert.True(multi.IsMultiBlock);
        Assert.Equal(4, multi.EffectiveEndBlockIndex);
        var loadedMulti = Assert.Single(repo.GetHighlights(bookPath));
        Assert.Equal(2, loadedMulti.BlockIndex);
        Assert.Equal(4, loadedMulti.EndBlockIndex);
        Assert.True(loadedMulti.IsMultiBlock);
        repo.DeleteHighlight(multi.Id);

        // Comic bookmarks
        var cb1 = repo.AddComicBookmark(comicPath, 15, "Pág 16");
        var cb2 = repo.AddComicBookmark(comicPath, 3, "Pág 4");
        var cbs = repo.GetComicBookmarks(comicPath);
        Assert.Equal(2, cbs.Count);
        Assert.Equal(cb2.Id, cbs[0].Id); // Ordered by PageIndex ASC
        Assert.Equal(cb1.Id, cbs[1].Id);

        repo.DeleteComicBookmark(cb1.Id);
        Assert.Single(repo.GetComicBookmarks(comicPath));
    }

    // ═══════════════════════════════════════════════════════════════
    // 2. Fb2Parser
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void Fb2Parser_Open_ParsesMetadataCoverNestedSectionsPoemAndNotes()
    {
        // Minimal 1x1 PNG in base64
        byte[] pngBytes = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        string fb2Xml = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0" xmlns:l="http://www.w3.org/1999/xlink">
              <description>
                <title-info>
                  <book-title>Crónica de Prueba</book-title>
                  <author><first-name>Ana</first-name><last-name>López</last-name></author>
                  <lang>es</lang>
                  <coverpage><image l:href="#cover.png"/></coverpage>
                </title-info>
                <publish-info>
                  <publisher>Editorial Test</publisher>
                </publish-info>
              </description>
              <body>
                <section>
                  <title><p>Capítulo Uno</p></title>
                  <p>Texto con <emphasis>cursiva</emphasis> y <strong>negrita</strong><a l:href="#n1" type="note">[1]</a>.</p>
                  <poem><stanza><v>Verso primero</v><v>Verso segundo</v></stanza></poem>
                  <section>
                    <title><p>Subsección 1.1</p></title>
                    <cite><p>Una cita destacada.</p></cite>
                  </section>
                </section>
              </body>
              <body name="notes">
                <section id="n1">
                  <title><p>Nota 1</p></title>
                  <p>Explicación de la nota.</p>
                </section>
              </body>
              <binary id="cover.png" content-type="image/png">{Convert.ToBase64String(pngBytes)}</binary>
            </FictionBook>
            """;

        string fb2Path = Path.Combine(_tempDir, "sample.fb2");
        File.WriteAllText(fb2Path, fb2Xml, Encoding.UTF8);

        using var book = Fb2Parser.Open(fb2Path);
        Assert.Equal("Crónica de Prueba", book.Title);
        Assert.Equal("Ana López", book.Metadata.Writer);
        Assert.Equal("Editorial Test", book.Metadata.Publisher);
        Assert.Equal("es", book.Language);
        Assert.NotNull(book.CoverBytes);
        Assert.True(book.Chapters.Count >= 2);
        Assert.Contains(book.Toc, t => t.Title == "Capítulo Uno" && t.Children.Any(c => c.Title == "Subsección 1.1"));

        var ch0Blocks = book.ReadChapterBlocks(0);
        Assert.Contains(ch0Blocks, b => b.Inlines.Any(i => i.Italic && i.Text.Contains("cursiva")));
        Assert.Contains(ch0Blocks, b => b.Inlines.Any(i => i.Bold && i.Text.Contains("negrita")));
        Assert.Contains(ch0Blocks, b => b.Inlines.Any(i => i.Text.Contains("Verso primero")));

        // Verify .fb2.zip archive support
        string fb2ZipPath = Path.Combine(_tempDir, "sample.fb2.zip");
        using (var zip = ZipFile.Open(fb2ZipPath, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("book.fb2");
            using var es = entry.Open();
            var bytes = Encoding.UTF8.GetBytes(fb2Xml);
            es.Write(bytes, 0, bytes.Length);
        }

        using var zipBook = Fb2Parser.Open(fb2ZipPath);
        Assert.Equal("Crónica de Prueba", zipBook.Title);
        Assert.Equal(book.Chapters.Count, zipBook.Chapters.Count);
    }

    // ═══════════════════════════════════════════════════════════════
    // 3. TextBookParser
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void TextBookParser_Open_DetectsExplicitChaptersAndChunksLongPlainText()
    {
        string chapteredPath = Path.Combine(_tempDir, "chapters.txt");
        File.WriteAllText(chapteredPath, """
            Prólogo breve antes del primer capítulo.

            Capítulo 1

            Primer párrafo del capítulo uno.

            Capítulo 2

            Primer párrafo del capítulo dos.
            """, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        using var chBook = TextBookParser.Open(chapteredPath);
        Assert.Equal(3, chBook.Chapters.Count); // Intro + Cap 1 + Cap 2
        Assert.Equal("Capítulo 1", chBook.Chapters[1].Title);
        Assert.Equal("Capítulo 2", chBook.Chapters[2].Title);

        // Plain text > 80 paragraphs without headings chunks cleanly into multiple chapters
        string longPath = Path.Combine(_tempDir, "long.txt");
        var sb = new StringBuilder();
        for (int i = 1; i <= 95; i++)
        {
            sb.AppendLine($"Párrafo número {i} de prueba.");
            sb.AppendLine();
        }
        File.WriteAllText(longPath, sb.ToString(), Encoding.UTF8);

        using var longBook = TextBookParser.Open(longPath);
        Assert.Equal(2, longBook.Chapters.Count);
        Assert.Equal("long (1)", longBook.Chapters[0].Title);
        Assert.Equal("long (2)", longBook.Chapters[1].Title);
    }

    // ═══════════════════════════════════════════════════════════════
    // 4. DictionaryService integration
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void DictionaryService_And_StarDictDictionary_HandleValidCorruptAndEmptyLookups()
    {
        var svc = new DictionaryService();
        var emptyRes = svc.Lookup("palabra");
        Assert.NotNull(emptyRes);

        // Corrupt .ifo / missing .idx returns null safely
        string badIfo = Path.Combine(_tempDir, "broken.ifo");
        File.WriteAllText(badIfo, "bookname=Broken\n");
        Assert.Null(StarDictDictionary.TryOpen(badIfo));

        // Valid StarDict set
        string stem = Path.Combine(_tempDir, "mini");
        byte[] defBytes = Encoding.UTF8.GetBytes("Definición de prueba");
        File.WriteAllBytes(stem + ".dict", defBytes);
        using (var idxMs = new MemoryStream())
        {
            idxMs.Write(Encoding.UTF8.GetBytes("lectura"));
            idxMs.WriteByte(0);
            Span<byte> buf = stackalloc byte[8];
            BinaryPrimitives.WriteUInt32BigEndian(buf[..4], 0u);
            BinaryPrimitives.WriteUInt32BigEndian(buf[4..8], (uint)defBytes.Length);
            idxMs.Write(buf);
            File.WriteAllBytes(stem + ".idx", idxMs.ToArray());
            File.WriteAllText(stem + ".ifo", $"StarDict's dict ifo file\nversion=2.4.2\nwordcount=1\nidxfilesize={idxMs.Length}\nbookname=Mini\nsametypesequence=m\n");
        }

        var dict = StarDictDictionary.TryOpen(stem + ".ifo");
        Assert.NotNull(dict);
        var hits = dict!.Lookup("lectura");
        Assert.Single(hits);
        Assert.Equal("Definición de prueba", hits[0].Definition);
    }
}
