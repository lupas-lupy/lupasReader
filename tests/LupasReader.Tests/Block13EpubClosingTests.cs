using System.Text;
using LupasReader.Data;
using LupasReader.Services.Epub;
using LupasReader.Views.Helpers;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 13 — Cierre de Sección 5 (Motor EPUB):
/// EPUB-21, EPUB-25, EPUB-26, EPUB-27, EPUB-29, EPUB-30, EPUB-33, EPUB-34.
/// </summary>
public sealed class Block13EpubClosingTests
{
    // ── EPUB-29: NormalizePath collapses . and .. segments ──

    [Theory]
    [InlineData("OEBPS/Text/../Images/./fig1.png", "OEBPS/Images/fig1.png")]
    [InlineData("\\OEBPS\\Text\\..\\cover.jpg", "OEBPS/cover.jpg")]
    [InlineData("/../../secret/page.xhtml", "secret/page.xhtml")]
    [InlineData("", "")]
    public void EpubBook_NormalizePath_CollapsesRelativeSegments(string input, string expected)
    {
        Assert.Equal(expected, EpubBook.NormalizePath(input));
    }

    // ── EPUB-27: Deterministic cover fallback independent of manifest order ──

    [Fact]
    public void EpubBook_SelectDeterministicCoverFallback_IsOrderIndependent()
    {
        var itemsA = new[]
        {
            ("images/z-cover.jpg", "image/jpeg"),
            ("images/a-cover.png", "image/png"),
            ("images/page1.jpg", "image/jpeg")
        };
        var itemsB = new[]
        {
            ("images/page1.jpg", "image/jpeg"),
            ("images/z-cover.jpg", "image/jpeg"),
            ("images/a-cover.png", "image/png")
        };

        Assert.Equal("images/a-cover.png", EpubBook.SelectDeterministicCoverFallback(itemsA));
        Assert.Equal("images/a-cover.png", EpubBook.SelectDeterministicCoverFallback(itemsB));
    }

    // ── EPUB-33: Unified text decoding (BOMs + strict UTF-8 + CP1252 fallback + XML declaration) ──

    [Fact]
    public void DecodeTextBytes_EpubAndTextBook_DecodeIdenticallyForBomAndCp1252()
    {
        // UTF-8 BOM
        byte[] utf8Bom = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("Hola")];
        Assert.Equal("Hola", EpubBook.DecodeTextBytes(utf8Bom));
        Assert.Equal("Hola", TextBookParser.DecodeTextBytes(utf8Bom));

        // UTF-32 LE BOM
        byte[] utf32Le = [0xFF, 0xFE, 0x00, 0x00, .. Encoding.UTF32.GetBytes("Hi")];
        Assert.Equal("Hi", EpubBook.DecodeTextBytes(utf32Le));
        Assert.Equal("Hi", TextBookParser.DecodeTextBytes(utf32Le));

        // Invalid UTF-8 bytes that are valid Windows-1252 ('café')
        byte[] cp1252 = [0x63, 0x61, 0x66, 0xE9];
        Assert.Equal("café", EpubBook.DecodeTextBytes(cp1252));
        Assert.Equal("café", TextBookParser.DecodeTextBytes(cp1252));

        // EPUB honors XML encoding declaration
        byte[] xmlIso = Encoding.Latin1.GetBytes("<?xml version=\"1.0\" encoding=\"iso-8859-1\"?><p>café</p>");
        Assert.Contains("café", EpubBook.DecodeTextBytes(xmlIso), StringComparison.Ordinal);
    }

    // ── EPUB-34: Highlight fallback avoids painting ambiguous first occurrence ──

    [Fact]
    public void EpubBlockRenderer_CollectTextHighlightsCore_DisambiguatesFallbackSafely()
    {
        // Unique occurrence: allowed fallback
        var uniqueHl = new List<EbookHighlightEntry>
        {
            new(1, "book.epub", 0, 2, 0, 0, "#FFE066", "única", "", DateTime.UtcNow, EndBlockIndex: 2)
        };
        var uniqueRes = EpubBlockRenderer.CollectTextHighlightsCore(
            "Una palabra única aquí", uniqueHl, 0, 2, null, false);
        Assert.Single(uniqueRes);
        Assert.Equal((12, 17), (uniqueRes[0].Start, uniqueRes[0].End));

        // Repeated occurrence with StartChar == 0 (ambiguous): must NOT highlight first occurrence
        var ambigHl = new List<EbookHighlightEntry>
        {
            new(2, "book.epub", 0, 2, 0, 0, "#FFE066", "sol", "", DateTime.UtcNow, EndBlockIndex: 2)
        };
        var ambigRes = EpubBlockRenderer.CollectTextHighlightsCore(
            "sol y más sol", ambigHl, 0, 2, null, false);
        Assert.Empty(ambigRes);

        // Repeated occurrence with StartChar close to second occurrence: picks second occurrence
        var disambigHl = new List<EbookHighlightEntry>
        {
            new(3, "book.epub", 0, 2, 9, 0, "#FFE066", "sol", "", DateTime.UtcNow, EndBlockIndex: 2)
        };
        var disambigRes = EpubBlockRenderer.CollectTextHighlightsCore(
            "sol y más sol", disambigHl, 0, 2, null, false);
        Assert.Single(disambigRes);
        Assert.Equal((10, 13), (disambigRes[0].Start, disambigRes[0].End));
    }
}
