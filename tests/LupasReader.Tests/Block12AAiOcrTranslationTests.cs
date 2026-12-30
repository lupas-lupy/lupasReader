using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using LupasReader.Services.Ocr;
using LupasReader.Services.Translation;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 12A — IA local (OCR + Traducción):
/// AI-16, AI-22, AI-23, AI-24, AI-25, AI-30.
/// </summary>
public sealed class Block12AAiOcrTranslationTests
{
    // ── AI-16: SentencePieceUnigramTokenizer NFKC normalization & finite score filter ──

    [Fact]
    public void SentencePieceUnigramTokenizer_AppliesNfkc_AndRejectsNonFiniteScores()
    {
        byte[] proto = BuildSentencePieceModel(
            ("▁fi", -1.0f, 1),
            ("▁ABC", -1.0f, 1),
            ("▁bad", float.NaN, 1),
            ("▁inf", float.PositiveInfinity, 1),
            ("▁ninf", float.NegativeInfinity, 1));

        using var ms = new MemoryStream(proto);
        var tok = SentencePieceUnigramTokenizer.Load(ms);

        // Ligature U+FB01 ('ﬁ') must normalize via NFKC to "fi"
        Assert.Equal(["▁fi"], tok.EncodeToPieces("ﬁ"));
        // Full-width ASCII must normalize via NFKC to "ABC"
        Assert.Equal(["▁ABC"], tok.EncodeToPieces("ＡＢＣ"));
        // Non-finite score entries must not break encoding or join as single poisoned piece
        var badPieces = tok.EncodeToPieces("bad");
        Assert.NotEqual(["▁bad"], badPieces);
        var infPieces = tok.EncodeToPieces("inf");
        Assert.NotEqual(["▁inf"], infPieces);
    }

    private static byte[] BuildSentencePieceModel(params (string Piece, float Score, int Type)[] entries)
    {
        using var outer = new MemoryStream();
        foreach (var (piece, score, type) in entries)
        {
            using var msg = new MemoryStream();
            byte[] pieceBytes = Encoding.UTF8.GetBytes(piece);
            // field 1 (string), wire type 2 => tag 0x0A
            msg.WriteByte(0x0A);
            WriteVarint(msg, (ulong)pieceBytes.Length);
            msg.Write(pieceBytes);
            // field 2 (float fixed32), wire type 5 => tag 0x15
            msg.WriteByte(0x15);
            Span<byte> fbuf = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(fbuf, (uint)BitConverter.SingleToInt32Bits(score));
            msg.Write(fbuf);
            // field 3 (int32 varint), wire type 0 => tag 0x18
            msg.WriteByte(0x18);
            WriteVarint(msg, (ulong)type);

            byte[] msgBytes = msg.ToArray();
            outer.WriteByte(0x0A);
            WriteVarint(outer, (ulong)msgBytes.Length);
            outer.Write(msgBytes);
        }
        return outer.ToArray();
    }

    private static void WriteVarint(Stream s, ulong value)
    {
        while (value >= 0x80)
        {
            s.WriteByte((byte)((value & 0x7F) | 0x80));
            value >>= 7;
        }
        s.WriteByte((byte)value);
    }

    // ── AI-22: Per-box failure in OnnxOcrService does not abort the page ──

    [Fact]
    public void OnnxOcrService_RecognizeBoxesCore_ContinuesAfterBoxFailure()
    {
        var boxes = new[]
        {
            new SKRectI(0, 0, 100, 20),
            new SKRectI(0, 30, 100, 50),
            new SKRectI(0, 60, 100, 80)
        };

        var result = OnnxOcrService.RecognizeBoxesCore(
            boxes,
            box =>
            {
                if (box.Top == 30)
                    throw new TimeoutException("box timeout");
                return box.Top == 0 ? "Primera línea" : "Tercera línea";
            },
            CancellationToken.None);

        Assert.True(result.Success);
        Assert.NotNull(result.Lines);
        Assert.Equal(2, result.Lines!.Count);
        Assert.Contains("Primera línea", result.Text, StringComparison.Ordinal);
        Assert.Contains("Tercera línea", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void OnnxOcrService_RecognizeBoxesCore_PropagatesCancellation()
    {
        var boxes = new[] { new SKRectI(0, 0, 100, 20) };
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            OnnxOcrService.RecognizeBoxesCore(boxes, _ => "ignored", cts.Token));
    }

    // ── AI-23: NllbModel prefers IsDefault / quantized instead of heaviest model ──

    [Fact]
    public void TranslationModelInventory_NllbModel_PrefersQuantizedOverHeavierFp32And13B()
    {
        var qDesc = TranslationModelCatalog.FindById("nllb-200")!;
        var fp32Desc = TranslationModelCatalog.FindById("nllb-200-fp32")!;
        var bigDesc = TranslationModelCatalog.FindById("nllb-200-1.3b")!;

        var qModel = new DiscoveredTranslationModel(qDesc, "q", "q/encoder_model_quantized.onnx", "q/dec.onnx", true);
        var fp32Model = new DiscoveredTranslationModel(fp32Desc, "f", "f/encoder_model.onnx", "f/dec.onnx", true);
        var bigModel = new DiscoveredTranslationModel(bigDesc, "b", "b/encoder_model.onnx", "b/dec.onnx", true);

        var invCatalogOrder = new TranslationModelInventory("root", [qModel, fp32Model, bigModel], []);
        Assert.Equal("nllb-200", invCatalogOrder.NllbModel?.Descriptor.Id);

        var invReversed = new TranslationModelInventory("root", [bigModel, fp32Model, qModel], []);
        Assert.Equal("nllb-200", invReversed.NllbModel?.Descriptor.Id);

        var invOnlyBig = new TranslationModelInventory("root", [bigModel], []);
        Assert.Equal("nllb-200-1.3b", invOnlyBig.NllbModel?.Descriptor.Id);
    }

    // ── AI-24: True LRU cache in OnnxTranslationService ──

    [Fact]
    public void OnnxTranslationService_Cache_UsesTrueLruEviction()
    {
        using var svc = new OnnxTranslationService(log: null, maxCacheEntries: 2);

        svc.AddToCache("A", "1");
        svc.AddToCache("B", "2");

        // Touch A so B becomes LRU
        Assert.True(svc.TryGetFromCache("A", out var aVal));
        Assert.Equal("1", aVal);

        svc.AddToCache("C", "3");
        Assert.False(svc.TryGetFromCache("B", out _));
        Assert.True(svc.TryGetFromCache("A", out _));
        Assert.True(svc.TryGetFromCache("C", out _));

        // Update A so C becomes LRU
        svc.AddToCache("A", "1b");
        svc.AddToCache("D", "4");

        Assert.False(svc.TryGetFromCache("C", out _));
        Assert.True(svc.TryGetFromCache("A", out var aUpdated));
        Assert.Equal("1b", aUpdated);
        Assert.True(svc.TryGetFromCache("D", out _));
    }

    // ── AI-25: Catalog SHA-256 verification for it-en / en-it distinct vocabs ──

    [Fact]
    public void TranslationModelCatalog_AllRequiredFilesHaveValidSha256_AndItEnPairMatchesVerified()
    {
        var hex64 = new Regex("^[0-9a-f]{64}$", RegexOptions.Compiled);
        foreach (var model in TranslationModelCatalog.Models)
        {
            Assert.NotNull(model.FileSha256s);
            foreach (var file in model.Files)
            {
                string? sha = TranslationModelCatalog.GetFileSha256(model, file);
                Assert.False(string.IsNullOrEmpty(sha), $"Falta SHA-256 para {model.Id}/{file.RemotePath}");
                Assert.Matches(hex64, sha!);
            }
        }

        var itEn = TranslationModelCatalog.FindById("it-en")!;
        var enIt = TranslationModelCatalog.FindById("en-it")!;
        Assert.Equal("08e5b03ab20b2b9b85d41aed1b36dce2650afcb6e96274a06b7869b2e06884d5", itEn.FileSha256s!["vocab.json"]);
        Assert.Equal("40c98ffc0013f2f09ed9127418131738ad9c2de4d8f7f52d52532332bb2bf78c", enIt.FileSha256s!["vocab.json"]);
    }

    // ── AI-30: Async UnloadCurrentModelAsync avoids blocking caller and honors cancellation ──

    [Fact]
    public async Task OnnxTranslationService_UnloadCurrentModelAsync_WorksAndHonorsCancellation()
    {
        using var svc = new OnnxTranslationService();
        await svc.UnloadCurrentModelAsync(CancellationToken.None);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => svc.UnloadCurrentModelAsync(cts.Token));
    }
}
