using Avalonia.Media;
using LupasReader.Controls;
using LupasReader.Data;
using LupasReader.Services.Epub;
using LupasReader.Views;
using LupasReader.Views.Helpers;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 10A — EPUB render, tablas y tipografía:
/// EPUB-05, EPUB-06, EPUB-07, EPUB-08, EPUB-15, EPUB-16, EPUB-17.
/// </summary>
public sealed class Block10AEpubRenderTests
{
    // ── EPUB-17: EpubHyphenator trims punctuation and returns null for unsupported languages ──

    [Fact]
    public void EpubHyphenator_TrimsPunctuation_PreservesOffsets()
    {
        var hyph = EpubHyphenator.GetForLanguage("es");
        Assert.NotNull(hyph);

        int[] plain = hyph!.GetHyphenationPoints("extraordinariamente");
        int[] trailingComma = hyph.GetHyphenationPoints("extraordinariamente,");
        int[] wrapped = hyph.GetHyphenationPoints("(extraordinariamente)");

        Assert.NotEmpty(plain);
        Assert.Equal(plain, trailingComma);
        Assert.Equal(plain.Select(i => i + 1).ToArray(), wrapped);
    }

    [Theory]
    [InlineData("de")]
    [InlineData("ja")]
    [InlineData("pl")]
    [InlineData("")]
    [InlineData(null)]
    public void EpubHyphenator_ReturnsNullForUnsupportedOrEmptyLanguage(string? lang)
    {
        Assert.Null(EpubHyphenator.GetForLanguage(lang));
    }

    // ── EPUB-05: Paginated click-to-turn zone calculation ──

    [Theory]
    [InlineData(100, 1000, -1)]
    [InlineData(349, 1000, -1)]
    [InlineData(500, 1000, 0)]
    [InlineData(651, 1000, 1)]
    [InlineData(950, 1000, 1)]
    [InlineData(100, 0, 0)]
    public void EpubReaderView_ComputePaginatedClickTurnDelta_WorksForZones(double x, double width, int expected)
    {
        Assert.Equal(expected, EpubReaderView.ComputePaginatedClickTurnDelta(x, width));
    }

    // ── EPUB-06: Table cell width cache key includes text and font family ──

    [Fact]
    public void EpubBlockRenderer_BuildCellWidthCacheKey_DistinguishesTextAndFont()
    {
        var k1 = EpubBlockRenderer.BuildCellWidthCacheKey("#", "Georgia", 14, 21, FontWeight.Normal);
        var k2 = EpubBlockRenderer.BuildCellWidthCacheKey("Temperatura", "Georgia", 14, 21, FontWeight.Normal);
        var k3 = EpubBlockRenderer.BuildCellWidthCacheKey("Temperatura", "Inter", 14, 21, FontWeight.Normal);

        Assert.NotEqual(k1, k2);
        Assert.NotEqual(k2, k3);
        Assert.Equal("Temperatura", k2.Text);
        Assert.Equal("Georgia", k2.FontFamily);
    }

    // ── EPUB-07: Table cell highlights do not bleed across cells ──

    [Fact]
    public void EpubBlockRenderer_CollectTextHighlightsCore_TableCellDoesNotBleed()
    {
        var highlights = new List<EbookHighlightEntry>
        {
            new(1, "book.epub", 0, 5, 0, 5, "#FFE066", "Alpha", "", DateTime.UtcNow, EndBlockIndex: 5)
        };

        var matchCell = EpubBlockRenderer.CollectTextHighlightsCore(
            "Alpha", highlights, 0, 5, null, false, isTableCell: true);
        var otherCell = EpubBlockRenderer.CollectTextHighlightsCore(
            "Beta1", highlights, 0, 5, null, false, isTableCell: true);

        Assert.Single(matchCell);
        Assert.Equal((0, 5), (matchCell[0].Start, matchCell[0].End));
        Assert.Empty(otherCell);
    }

    // ── EPUB-08: CJK breakable detection and pagination splitting ──

    [Theory]
    [InlineData('漢', true)]
    [InlineData('あ', true)]
    [InlineData('ア', true)]
    [InlineData('한', true)]
    [InlineData('A', false)]
    [InlineData(' ', false)]
    public void JustifiedParagraphControl_IsCjkBreakable_ClassifiesCorrectly(char c, bool expected)
    {
        Assert.Equal(expected, JustifiedParagraphControl.IsCjkBreakable(c));
    }

    [Fact]
    public void EpubHtmlParser_PaginateBlocks_SplitsLongCjkParagraph()
    {
        string cjk = new string('漢', 80);
        var block = new EpubContentBlock(
            EpubBlockKind.Paragraph,
            [new EpubInlineSpan(cjk)]);

        // Simulamos altura proporcional al número de caracteres
        var pages = EpubHtmlParser.PaginateBlocks(
            [block],
            usableHeight: 200,
            contentWidth: 400,
            fontSize: 16,
            lineHeight: 1.4,
            measurePageHeight: blocks => blocks.Sum(b => b.Inlines.Sum(s => s.Text.Length) * 10.0));

        Assert.True(pages.Count > 1, $"Se esperaba dividir el párrafo CJK largo en varias páginas, pero quedó en {pages.Count}.");
    }

    // ── EPUB-15: Tokenizer splits superscript boundaries and CJK characters ──

    [Fact]
    public void JustifiedParagraphControl_TokenizeText_SplitsSuperscriptAndCjk()
    {
        var tokens = JustifiedParagraphControl.TokenizeText("palabra1", [(7, 8)]);
        Assert.Equal(2, tokens.Count);
        Assert.Equal("palabra", "palabra1".Substring(tokens[0].Start, tokens[0].Length));
        Assert.Equal("1", "palabra1".Substring(tokens[1].Start, tokens[1].Length));
        Assert.True(tokens[1].JoinWithPrev);

        var cjkTokens = JustifiedParagraphControl.TokenizeText("日本語");
        Assert.Equal(3, cjkTokens.Count);
    }

    // ── EPUB-16: RTL highlight span normalization ──

    [Fact]
    public void JustifiedParagraphControl_NormalizeHighlightSpan_HandlesRtlAndLtr()
    {
        Assert.Equal((40.0, 120.0), JustifiedParagraphControl.NormalizeHighlightSpan(120, 40));
        Assert.Equal((40.0, 120.0), JustifiedParagraphControl.NormalizeHighlightSpan(40, 120));
    }

    // ── Unify selection brush between non-justified and justified EPUB modes ──

    [Fact]
    public void EpubBlockRenderer_SelectableTextBlocks_UseJustifiedSelectionBrush()
    {
        var expected = Assert.IsAssignableFrom<ISolidColorBrush>(JustifiedParagraphControl.SelectionBrush);
        Assert.Equal(Color.FromArgb(115, 124, 92, 191), expected.Color);

        var plain = new EpubBlockRenderer.ReaderSelectableTextBlock();
        var cell = new EpubBlockRenderer.TableCellTextBlock();

        Assert.Same(JustifiedParagraphControl.SelectionBrush, plain.SelectionBrush);
        Assert.Same(JustifiedParagraphControl.SelectionBrush, cell.SelectionBrush);
    }
}
