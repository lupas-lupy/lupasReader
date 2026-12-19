using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using Xunit;

namespace LupasReader.Tests;

public sealed class EpubFootnotesAndLinksTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public EpubFootnotesAndLinksTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LupasReader_FnTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "test.db");
    }

    public void Dispose()
    {
        AppDatabase.DeleteDatabaseFiles(_dbPath);
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void Parse_ExtractsEpub3AndEpub2FootnoteRefsAndExternalLinks()
    {
        string html = """
            <html xmlns:epub="http://www.idpf.org/2007/ops">
              <body>
                <p>Texto con nota<a epub:type="noteref" href="notes.xhtml#fn1">1</a> y otra<sup><a href="#note2">2</a></sup> y enlace <a href="https://example.com/page">web</a>.</p>
              </body>
            </html>
            """;

        var blocks = EpubHtmlParser.Parse(html, "Text/ch1.xhtml");
        Assert.Single(blocks);

        var spans = blocks[0].Inlines;
        Assert.Contains(spans, s => s.Text == "1" && s.LinkHref == "Text/notes.xhtml#fn1" && s.IsFootnoteRef);
        Assert.Contains(spans, s => s.Text == "2" && s.LinkHref == "#note2" && s.IsFootnoteRef && s.IsSuperscript);
        Assert.Contains(spans, s => s.Text == "web" && s.LinkHref == "https://example.com/page" && !s.IsFootnoteRef);
    }

    [Fact]
    public void ExtractFootnoteText_HandlesMultiParagraphAsideAndStripsBackArrow()
    {
        string html = """
            <html xmlns:epub="http://www.idpf.org/2007/ops">
              <body>
                <aside id="fn1" epub:type="footnote">
                  <p>Primer párrafo de la nota.</p>
                  <p>Segundo párrafo aclaratorio. ↩</p>
                </aside>
              </body>
            </html>
            """;

        var (text, isExplicit) = EpubHtmlParser.ExtractFootnoteText(html, "fn1");
        Assert.True(isExplicit);
        Assert.NotNull(text);
        Assert.Contains("Primer párrafo de la nota.", text!);
        Assert.Contains("Segundo párrafo aclaratorio.", text!);
        Assert.DoesNotContain("↩", text!);
    }

    [Fact]
    public void ViewModel_JumpHistory_RestoresChainedLocationsAndFootnotePopupState()
    {
        var db = new AppDatabase(_dbPath);
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var loc = new LocalizationService();
        loc.SetLanguage("es");

        var book = EpubBook.CreatePrebuilt(
            filePath: Path.Combine(_tempDir, "book.epub"),
            title: "Book",
            metadata: new ComicMetadata(),
            coverBytes: null,
            chapters:
            [
                new EpubChapterInfo(0, "c1", "c1.xhtml", "Capítulo 1"),
                new EpubChapterInfo(1, "c2", "c2.xhtml", "Capítulo 2"),
                new EpubChapterInfo(2, "c3", "c3.xhtml", "Notas")
            ],
            toc: [],
            chapterBlocks:
            [
                [new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan("Inicio")])],
                [new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan("Medio")])],
                [new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan("Nota final")], AnchorIds: ["fn1"])]
            ]);

        var vm = new EpubReaderViewModel(book, libRepo, settingsRepo, new AppSettings(), loc, 0, () => { });
        Assert.False(vm.CanJumpBack);

        // First jump: ch0 -> ch1
        vm.NavigateToInternalTarget(1, null, currentScrollOffsetY: 120);
        Assert.Equal(1, vm.CurrentChapterIndex);
        Assert.True(vm.CanJumpBack);
        Assert.Contains("Capítulo 1", vm.JumpBackTooltip);

        // Second jump: ch1 -> ch2
        vm.NavigateToInternalTarget(2, "fn1", currentScrollOffsetY: 340);
        Assert.Equal(2, vm.CurrentChapterIndex);
        Assert.Contains("Capítulo 2", vm.JumpBackTooltip);

        // Jump back -> ch1
        vm.JumpBack();
        Assert.Equal(1, vm.CurrentChapterIndex);
        Assert.True(vm.CanJumpBack);

        // Jump back -> ch0
        vm.JumpBack();
        Assert.Equal(0, vm.CurrentChapterIndex);
        Assert.False(vm.CanJumpBack);

        // Footnote popup open/close
        vm.OpenFootnotePopup("Nota al pie", "Texto explicativo", 2, "fn1");
        Assert.True(vm.IsFootnotePopupOpen);
        Assert.True(vm.CanJumpToFootnoteTarget);
        vm.CloseFootnotePopup();
        Assert.False(vm.IsFootnotePopupOpen);
    }
}
