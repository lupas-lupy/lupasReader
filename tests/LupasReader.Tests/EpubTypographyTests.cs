using Avalonia.Media;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services.Epub;
using Xunit;

namespace LupasReader.Tests;

public sealed class EpubTypographyTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public EpubTypographyTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LupasReader_TypoTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "test.db");
    }

    public void Dispose()
    {
        AppDatabase.DeleteDatabaseFiles(_dbPath);
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void Hyphenator_Spanish_ReturnsValidSyllableBreaks()
    {
        var hyph = EpubHyphenator.GetForLanguage("es-ES");
        Assert.Equal("es", hyph.Language);

        var points = hyph.GetHyphenationPoints("extraordinario");
        Assert.NotEmpty(points);
        Assert.All(points, p => Assert.InRange(p, EpubHyphenator.MinLeft, "extraordinario".Length - EpubHyphenator.MinRight));

        // Short words and words with digits are never split
        Assert.Empty(hyph.GetHyphenationPoints("casa"));
        Assert.Empty(hyph.GetHyphenationPoints("v2beta1"));
        Assert.Empty(hyph.GetHyphenationPoints("multi-word"));
    }

    [Fact]
    public void Hyphenator_English_SplitsPrefixesSuffixesAndDoubles()
    {
        var hyph = EpubHyphenator.GetForLanguage("en");
        Assert.Equal("en", hyph.Language);

        var points = hyph.GetHyphenationPoints("internationalization");
        Assert.NotEmpty(points);
        Assert.Contains(5, points); // inter-
        Assert.Contains("internationalization".Length - 4, points); // -tion
    }

    [Fact]
    public void CssParser_ResolvesSpecificityShorthandsAndStripsAtRules()
    {
        string css = """
            /* comment */
            @media print { p { color: red; } }
            p { text-align: left; color: #111; }
            .centered { text-align: center; }
            div.callout p { background-color: rgb(240, 240, 245); border-left: 3px solid #336699; padding: 8px 12px; }
            """;

        var sheet = EpubStylesheet.Parse(css);
        string html = """
            <html><body>
              <div class="callout">
                <p class="centered" style="text-indent: 1.5em;">Hello <span style="color: crimson; font-variant: small-caps; text-decoration: line-through;">World</span></p>
              </div>
            </body></html>
            """;

        var blocks = EpubHtmlParser.Parse(html, "ch1.xhtml", sheet);
        Assert.Single(blocks);

        var block = blocks[0];
        Assert.NotNull(block.Style);
        Assert.Equal(EpubTextAlign.Center, block.Style!.TextAlign);
        Assert.Equal(1.5, block.Style.TextIndentEm);
        Assert.True(block.Style.HasBoxDecoration);
        Assert.Equal("#F0F0F5", block.Style.BackgroundHex);
        Assert.Equal(3, block.Style.BorderLeftPx);
        Assert.Equal("#336699", block.Style.BorderColorHex);
        Assert.Equal(8, block.Style.PaddingTopPx);
        Assert.Equal(12, block.Style.PaddingRightPx);

        Assert.Contains(block.Inlines, s => s.Text.Contains("World") && s.ColorHex == "#DC143C" && s.SmallCaps && s.Strikethrough);
    }

    [Fact]
    public void ContrastHelper_AdaptsUnreadableColorsInDarkTheme()
    {
        var darkBg = Color.Parse("#12121A");
        var blackFg = Color.Parse("#000000");
        var adaptedFg = EpubContrastHelper.EnsureReadableForeground(blackFg, darkBg);
        Assert.True(EpubContrastHelper.ContrastRatio(adaptedFg, darkBg) >= 3.5);

        // Light box background in dark theme should be darkened
        var whiteBox = Color.Parse("#FFFFFF");
        var adaptedBox = EpubContrastHelper.AdaptBoxBackground(whiteBox, darkBg);
        Assert.True(EpubContrastHelper.RelativeLuminance(adaptedBox) < 0.35);

        // Already readable color stays unchanged
        var lightFg = Color.Parse("#EEEEEE");
        Assert.Equal(lightFg, EpubContrastHelper.EnsureReadableForeground(lightFg, darkBg));
    }

    [Fact]
    public void PaginateBlocks_AvoidsOrphanedHeadingAndMarksContinuation()
    {
        var blocks = new List<EpubContentBlock>
        {
            new(EpubBlockKind.Paragraph, [new EpubInlineSpan(new string('A', 220))]),
            new(EpubBlockKind.Heading2, [new EpubInlineSpan("Section Title")]),
            new(EpubBlockKind.Paragraph, [new EpubInlineSpan(new string('B', 220))])
        };

        var pages = EpubHtmlParser.PaginateBlocks(
            blocks,
            usableHeight: 165,
            contentWidth: 400,
            fontSize: 18,
            lineHeight: 1.5,
            avoidWidowsOrphans: true);

        // Heading must NOT be left orphaned as the last block of page 0
        Assert.True(pages.Count >= 2);
        Assert.NotEqual(EpubBlockKind.Heading2, pages[0][^1].Kind);
        Assert.Equal(EpubBlockKind.Heading2, pages[1][0].Kind);
    }

    [Fact]
    public void PaginateBlocks_SplitParagraph_SetsContinuesFromPreviousPage()
    {
        string longText = string.Join(" ", Enumerable.Repeat("palabra", 90));
        var blocks = new List<EpubContentBlock>
        {
            new(EpubBlockKind.Paragraph, [new EpubInlineSpan(longText)])
        };

        var pages = EpubHtmlParser.PaginateBlocks(
            blocks,
            usableHeight: 180,
            contentWidth: 400,
            fontSize: 18,
            lineHeight: 1.5,
            avoidWidowsOrphans: true);

        Assert.True(pages.Count >= 2);
        Assert.True(pages[0][0].ContinuesOnNextPage);
        Assert.False(pages[0][0].ContinuesFromPreviousPage);
        Assert.True(pages[1][0].ContinuesFromPreviousPage);
    }

    [Fact]
    public void SettingsRepository_PersistsAdvancedTypographyOptions()
    {
        var db = new AppDatabase(_dbPath);
        var repo = new SettingsRepository(db);

        var settings = new AppSettings
        {
            EpubParagraphSpacing = 14,
            EpubFirstLineIndent = 1.75,
            EpubHyphenation = false,
            EpubRespectPublisherCss = true,
            EpubAvoidWidowsOrphans = false
        };
        repo.SaveAll(settings);

        var loaded = repo.Load();
        Assert.Equal(14, loaded.EpubParagraphSpacing);
        Assert.Equal(1.75, loaded.EpubFirstLineIndent);
        Assert.False(loaded.EpubHyphenation);
        Assert.True(loaded.EpubRespectPublisherCss);
        Assert.False(loaded.EpubAvoidWidowsOrphans);

        var perBook = EbookReaderSettings.FromDefaults(loaded);
        Assert.Equal(14, perBook.ParagraphSpacing);
        Assert.Equal(1.75, perBook.FirstLineIndent);
        Assert.False(perBook.Hyphenation);
        Assert.True(perBook.RespectPublisherCss);
        Assert.False(perBook.AvoidWidowsOrphans);
    }

    [Theory]
    [InlineData("notes.md", false, false)]
    [InlineData("readme.markdown", false, false)]
    [InlineData("novel.txt", true, false)]
    [InlineData("book.epub", true, true)]
    public void ReaderViewModel_FileTypeControlsTypographyVisibilityAndEffectiveValues(
        string fileName,
        bool expectedShowAdvanced,
        bool expectedShowCss)
    {
        var db = new AppDatabase(_dbPath);
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = new AppSettings
        {
            EpubParagraphSpacing = 14,
            EpubFirstLineIndent = 1.5,
            EpubHyphenation = true,
            EpubRespectPublisherCss = true,
            EpubAvoidWidowsOrphans = true
        };
        var loc = new LupasReader.Services.LocalizationService();
        loc.SetLanguage("es");

        var book = EpubBook.CreatePrebuilt(
            filePath: Path.Combine(_tempDir, fileName),
            title: "Test",
            metadata: new ComicMetadata(),
            coverBytes: null,
            chapters: [new EpubChapterInfo(0, "c1", "c1.xhtml", "Chapter 1")],
            toc: [],
            chapterBlocks: [[new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan("Hello")])]]
        );

        var vm = new LupasReader.ViewModels.EpubReaderViewModel(
            book, libRepo, settingsRepo, settings, loc, 0, () => { });

        Assert.Equal(expectedShowAdvanced, vm.ShowAdvancedTypography);
        Assert.Equal(expectedShowCss, vm.ShowPublisherCssOption);

        if (!expectedShowAdvanced)
        {
            Assert.Equal(6, vm.EffectiveParagraphSpacing);
            Assert.Equal(0, vm.EffectiveFirstLineIndent);
            Assert.False(vm.EffectiveHyphenation);
            Assert.False(vm.EffectiveAvoidWidowsOrphans);
        }
        else
        {
            Assert.Equal(14, vm.EffectiveParagraphSpacing);
            Assert.Equal(1.5, vm.EffectiveFirstLineIndent);
            Assert.True(vm.EffectiveHyphenation);
            Assert.True(vm.EffectiveAvoidWidowsOrphans);
        }

        Assert.Equal(expectedShowCss, vm.EffectiveRespectPublisherCss);

        // ResetAllOptions restores from global AppSettings
        vm.ResetAllOptionsCommand.Execute(null);
        Assert.Equal(settings.EpubFontSize, vm.FontSize);
        Assert.Equal(settings.EpubLineHeight, vm.LineHeight);
        Assert.Equal(settings.EpubParagraphSpacing, vm.ParagraphSpacing);
        Assert.Equal(settings.EpubFirstLineIndent, vm.FirstLineIndent);
        Assert.Equal(settings.EpubHyphenation, vm.Hyphenation);
        Assert.Equal(settings.EpubAvoidWidowsOrphans, vm.AvoidWidowsOrphans);
        Assert.Equal(settings.EpubRespectPublisherCss, vm.RespectPublisherCss);
    }

    [Fact]
    public void ResetAllOptions_RestoresGlobalAppSettingsAndUpdatesReadingModeIndex()
    {
        var db = new AppDatabase(_dbPath);
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var globalSettings = new AppSettings
        {
            EpubTheme = EpubTheme.Light,
            EpubReadingMode = EpubReadingMode.Scroll,
            EpubFontSize = 22,
            EpubParagraphSpacing = 12,
            EpubFirstLineIndent = 1.25,
            EpubHyphenation = false,
            EpubRespectPublisherCss = true
        };
        var loc = new LupasReader.Services.LocalizationService();
        loc.SetLanguage("es");

        var book = EpubBook.CreatePrebuilt(
            filePath: Path.Combine(_tempDir, "book.epub"),
            title: "Book",
            metadata: new ComicMetadata(),
            coverBytes: null,
            chapters: [new EpubChapterInfo(0, "c1", "c1.xhtml", "Ch 1")],
            toc: [],
            chapterBlocks: [[new EpubContentBlock(EpubBlockKind.Paragraph, [new EpubInlineSpan("Texto de prueba")])]]
        );

        var vm = new LupasReader.ViewModels.EpubReaderViewModel(
            book, libRepo, settingsRepo, globalSettings, loc, 0, () => { });

        // Override per-book options including switching to Paginated mode and Dark theme
        vm.ThemeIndex = (int)EpubTheme.Dark;
        vm.ReadingModeIndex = 1; // Paginated
        vm.FontSize = 14;
        vm.ParagraphSpacing = 0;
        vm.FirstLineIndent = 0;

        Assert.True(vm.IsPaginatedMode);
        Assert.Equal((int)EpubTheme.Dark, vm.ThemeIndex);

        vm.ResetAllOptionsCommand.Execute(null);

        Assert.Equal((int)EpubTheme.Light, vm.ThemeIndex);
        Assert.Equal(0, vm.ReadingModeIndex);
        Assert.True(vm.IsScrollMode);
        Assert.False(vm.IsPaginatedMode);
        Assert.Equal(22, vm.FontSize);
        Assert.Equal(12, vm.ParagraphSpacing);
        Assert.Equal(1.25, vm.FirstLineIndent);
        Assert.False(vm.Hyphenation);
        Assert.True(vm.RespectPublisherCss);
        // La carga de capítulos es asíncrona (LoadChapterBlocksAsync → Task.Run):
        // bajo carga paralela, ResetAllOptions puede ejecutarse antes de que
        // ApplyChapterBlocks rellene VisibleBlocks. Esperar acotada a la carga.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (vm.VisibleBlocks.Count == 0 && DateTime.UtcNow < deadline)
            Thread.Sleep(20);
        Assert.NotEmpty(vm.VisibleBlocks);
    }
}
