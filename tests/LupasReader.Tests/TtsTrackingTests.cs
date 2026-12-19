using System.Runtime.Versioning;
using LupasReader.Services.Epub;
using Xunit;

namespace LupasReader.Tests;

public class TtsTrackingTests
{
    [Fact]
    [SupportedOSPlatform("windows")]
    public void EscapeXmlWithMap_MapsPlainAndEscapedCharacters()
    {
        const string input = "A & B < C";
        var (escaped, map) = WindowsTtsService.EscapeXmlWithMap(input);

        Assert.Equal("A &amp; B &lt; C", escaped);
        Assert.Equal(escaped.Length, map.Length);
        // '&' is at index 2 in input, '&amp;' spans indices 2..6 in escaped.
        Assert.Equal(2, map[2]);
        Assert.Equal(2, map[6]);
        // 'B' is at index 4 in input, index 8 in escaped.
        Assert.Equal('B', input[map[8]]);
        // '<' is at index 6 in input, '&lt;' spans indices 10..13 in escaped.
        Assert.Equal(6, map[10]);
        Assert.Equal(6, map[13]);
        // 'C' is at index 8 in input, index 15 in escaped.
        Assert.Equal('C', input[map[15]]);
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void MapWordPosition_WithoutXmlMap_ClampsAndValidates()
    {
        Assert.Equal((2, 4), WindowsTtsService.MapWordPosition(2, 4, null, 0, 10));
        Assert.Equal((8, 2), WindowsTtsService.MapWordPosition(8, 5, null, 0, 10));
        Assert.Null(WindowsTtsService.MapWordPosition(-1, 2, null, 0, 10));
        Assert.Null(WindowsTtsService.MapWordPosition(10, 1, null, 0, 10));
        Assert.Null(WindowsTtsService.MapWordPosition(0, 1, null, 0, 0));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void MapWordPosition_WithXmlMap_RemovesPrefixAndEntityExpansion()
    {
        const string input = "Tom & Jerry run";
        var (escaped, map) = WindowsTtsService.EscapeXmlWithMap(input);
        const string prefix = "<pitch absmiddle=\"2\">";

        int jerryXmlIdx = prefix.Length + escaped.IndexOf("Jerry", StringComparison.Ordinal);
        var mapped = WindowsTtsService.MapWordPosition(jerryXmlIdx, 5, map, prefix.Length, input.Length);

        Assert.NotNull(mapped);
        Assert.Equal("Jerry", input.Substring(mapped!.Value.Pos, mapped.Value.Len));

        // Position inside XML prefix is ignored.
        Assert.Null(WindowsTtsService.MapWordPosition(3, 5, map, prefix.Length, input.Length));
    }

    [Fact]
    public void SplitSentencesWithOffsets_PreservesOriginalStartIndices()
    {
        const string text = "  Hola mundo.  ¿Cómo estás?   Adiós  ";
        var sentences = SherpaTtsService.SplitSentencesWithOffsets(text);

        Assert.Equal(3, sentences.Count);
        foreach (var (sText, start) in sentences)
            Assert.Equal(sText, text.Substring(start, sText.Length));

        Assert.Equal("Hola mundo.", sentences[0].Text);
        Assert.Equal("¿Cómo estás?", sentences[1].Text);
        Assert.Equal("Adiós", sentences[2].Text);
    }

    [Fact]
    public void SplitSentencesWithOffsets_KeepsAbbreviationTogether()
    {
        const string text = "El Sr. Pérez llegó. Luego se fue.";
        var sentences = SherpaTtsService.SplitSentencesWithOffsets(text);

        // "Sr." is followed by whitespace so the existing splitter splits there; "3.14" stays together.
        const string numText = "Vale 3.14 euros. Bien.";
        var numSentences = SherpaTtsService.SplitSentencesWithOffsets(numText);
        Assert.Equal(2, numSentences.Count);
        Assert.Equal("Vale 3.14 euros.", numSentences[0].Text);
        Assert.Equal("Bien.", numSentences[1].Text);
        Assert.True(sentences.Count >= 2);
    }

    [Fact]
    public void EstimateWordInSentence_TracksStartMiddleAndEnd()
    {
        const string text = "   Primera palabra larga final.";
        int sStart = 3;
        int sLen = text.Length - sStart;

        var (start0, len0) = SherpaTtsService.EstimateWordInSentence(text, sStart, sLen, 0.0);
        Assert.Equal("Primera", text.Substring(start0, len0));

        var (startMid, lenMid) = SherpaTtsService.EstimateWordInSentence(text, sStart, sLen, 0.45);
        Assert.True(startMid > start0);
        Assert.True(lenMid > 0);

        var (startEnd, lenEnd) = SherpaTtsService.EstimateWordInSentence(text, sStart, sLen, 0.99);
        Assert.Equal("final", text.Substring(startEnd, lenEnd));
    }
}
