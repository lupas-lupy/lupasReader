using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Ocr;
using LupasReader.Services.Sources;
using LupasReader.Services.Translation;
using LupasReader.ViewModels;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class TranslationTests
{
    [Fact]
    public void Catalog_HasDefaultOpusPairsAndNllb200()
    {
        var defaults = TranslationModelCatalog.Models
            .Where(m => m.IsDefault)
            .Select(m => m.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("es-en", defaults);
        Assert.Contains("en-es", defaults);

        var nllb = TranslationModelCatalog.FindById("nllb-200");
        Assert.NotNull(nllb);
        Assert.Equal(TranslationModelKind.Nllb200, nllb!.Kind);

        var firstFile = nllb.Files[0];
        string url = TranslationModelCatalog.GetRemoteUrl(nllb, firstFile);
        // BUG-05: la URL debe apuntar al commit pineado, no a "main" mutable.
        Assert.StartsWith($"https://huggingface.co/{nllb.RepoId}/resolve/{nllb.CommitSha}/", url);
        Assert.DoesNotContain("/resolve/main/", url);
    }

    [Fact]
    public void Discovery_FindsValidOpusNllbAndComputesBridgePairs()
    {
        string root = Path.Combine(Path.GetTempPath(), $"trans_disc_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            CreateDummyOpusModel(Path.Combine(root, "opus-mt-es-en"));
            CreateDummyOpusModel(Path.Combine(root, "opus-mt-en-fr"));
            CreateDummyOpusModel(Path.Combine(root, "opus-mt-it-es"), includeVocab: false); // Incomplete
            CreateDummyNllbModel(Path.Combine(root, "nllb-200-distilled-600M"));

            var inv = TranslationModelDiscovery.DiscoverModels(root);

            Assert.True(inv.HasAnyModel);
            Assert.True(inv.HasNllb);
            Assert.Equal(3, inv.Models.Count);
            Assert.Contains(inv.Models, m => m.Descriptor.Id == "es-en");
            Assert.Contains(inv.Models, m => m.Descriptor.Id == "en-fr");
            Assert.DoesNotContain(inv.Models, m => m.Descriptor.Id == "it-es");

            Assert.Single(inv.BridgePairs);
            Assert.Equal("es", inv.BridgePairs[0].SourceLang);
            Assert.Equal("fr", inv.BridgePairs[0].TargetLang);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SplitIntoSegments_PreservesLineBreaksAndSplitsLongParagraphs()
    {
        string longSentence = new string('a', 200) + ". " + new string('b', 200) + ".";
        string input = "First paragraph.\n\n" + longSentence;

        var segments = OnnxTranslationService.SplitIntoSegments(input);

        Assert.True(segments.Count >= 4);
        Assert.Equal("First paragraph.", segments[0].Text);
        Assert.False(segments[0].IsLineBreak);
        Assert.True(segments[1].IsLineBreak);
        Assert.False(segments[2].IsLineBreak);
        Assert.False(segments[3].IsLineBreak);
    }

    [Fact]
    public void DecodePieces_ReplacesSentencePieceSpaceAndFiltersSpecialTokens()
    {
        var specials = new HashSet<string>(StringComparer.Ordinal) { "<pad>", "</s>" };
        string decoded = OnnxTranslationService.DecodePieces(
            ["<pad>", "\u2581Hola", ",", "\u2581mun", "do", "</s>"],
            specials);

        Assert.Equal("Hola, mundo", decoded);
    }

    [Fact]
    public void SentencePieceUnigramTokenizer_LoadsProtoAndSegmentsWithViterbi()
    {
        using var ms = new MemoryStream();
        WritePiece(ms, "\u2581hello", -1.0f);
        WritePiece(ms, "\u2581world", -1.0f);
        WritePiece(ms, "\u2581he", -5.0f);
        WritePiece(ms, "llo", -5.0f);
        ms.Position = 0;

        var tok = SentencePieceUnigramTokenizer.Load(ms);
        var pieces = tok.EncodeToPieces("hello world");

        Assert.Equal(["\u2581hello", "\u2581world"], pieces);
    }

    [Fact]
    public void SettingsRepository_PersistsOcrTranslatedTtsIndependentlyFromOriginal()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"ocr_tr_tts_{Guid.NewGuid():N}.db");
        try
        {
            var db = new AppDatabase(dbPath);
            var repo = new SettingsRepository(db);
            var settings = new AppSettings
            {
                OcrTtsLanguageFilter = "en",
                OcrTtsVoiceName = "voice-en",
                OcrTtsAudioOutputId = "out-1",
                OcrTtsRate = 2,
                OcrTtsVolume = 85,
                OcrTtsPitch = -10,
                OcrTranslatedTtsLanguageFilter = "es",
                OcrTranslatedTtsVoiceName = "voice-es",
                OcrTranslatedTtsAudioOutputId = "out-2",
                OcrTranslatedTtsRate = -3,
                OcrTranslatedTtsVolume = 95,
                OcrTranslatedTtsPitch = 15,
                OcrLocalTranslateEnabled = true,
                OcrLocalTranslateModelId = "en-es",
                OcrLocalTranslateNllbSource = "fr",
                OcrLocalTranslateNllbTarget = "es",
                GuidedViewAutoTts = true,
                GuidedViewAutoTtsTranslate = true
            };

            repo.SaveAll(settings);
            var loaded = repo.Load();

            Assert.Equal("en", loaded.OcrTtsLanguageFilter);
            Assert.Equal("voice-en", loaded.OcrTtsVoiceName);
            Assert.Equal("out-1", loaded.OcrTtsAudioOutputId);
            Assert.Equal(2, loaded.OcrTtsRate);
            Assert.Equal(85, loaded.OcrTtsVolume);
            Assert.Equal(-10, loaded.OcrTtsPitch);

            Assert.Equal("es", loaded.OcrTranslatedTtsLanguageFilter);
            Assert.Equal("voice-es", loaded.OcrTranslatedTtsVoiceName);
            Assert.Equal("out-2", loaded.OcrTranslatedTtsAudioOutputId);
            Assert.Equal(-3, loaded.OcrTranslatedTtsRate);
            Assert.Equal(95, loaded.OcrTranslatedTtsVolume);
            Assert.Equal(15, loaded.OcrTranslatedTtsPitch);
            Assert.True(loaded.OcrLocalTranslateEnabled);
            Assert.Equal("en-es", loaded.OcrLocalTranslateModelId);
            Assert.Equal("fr", loaded.OcrLocalTranslateNllbSource);
            Assert.Equal("es", loaded.OcrLocalTranslateNllbTarget);
            Assert.True(loaded.GuidedViewAutoTts);
            Assert.True(loaded.GuidedViewAutoTtsTranslate);
        }
        finally
        {
            AppDatabase.DeleteDatabaseFiles(dbPath);
        }
    }

    [Fact]
    public void FormatScannedBubbleText_JoinsLinesLowercasesAndPreservesParagraphs()
    {
        string singleBubble = "HEY LEILA!\nWHAT ARE YOU MAKING\nTHIS TIME?";
        Assert.Equal(
            "hey leila! what are you making this time?",
            OcrTextPostProcessor.FormatScannedBubbleText(singleBubble));

        string twoBubbles = "FIRST LINE\nCON-\nTINUED.\n\nSECOND BUBBLE\nHERE!";
        string nl = Environment.NewLine;
        Assert.Equal(
            $"first line continued.{nl}{nl}second bubble here!",
            OcrTextPostProcessor.FormatScannedBubbleText(twoBubbles));
    }

    [Fact]
    public async Task ReaderViewModel_ConsecutiveOcrCropsWithLocalTranslation_DoesNotThrowObjectDisposed()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ocr_consec_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string dbPath = Path.Combine(tempDir, "test.db");
        try
        {
            var db = new AppDatabase(dbPath);
            var settingsRepo = new SettingsRepository(db);
            var libRepo = new LibraryRepository(db);
            var thumbRepo = new ThumbnailCacheRepository(db);
            var settings = settingsRepo.Load();
            var loc = new LocalizationService();
            var imgSvc = new ImageProcessingService();

            using var source = new FakeSinglePageSource();
            var fakeOcr = new SequenceOcrService("FIRST BUBBLE", "SECOND BUBBLE", "THIRD BUBBLE");
            var fakeTrans = new PrefixTranslationService();

            using var vm = new ReaderViewModel(
                source, imgSvc, libRepo, thumbRepo, settings, loc,
                new ComicImageSettings(), 0, () => { },
                settingsRepo: settingsRepo,
                ocrService: fakeOcr,
                translationService: fakeTrans);

            var desc = TranslationModelCatalog.FindById("en-es")!;
            var dummyModel = new DiscoveredTranslationModel(desc, tempDir, "enc.onnx", "dec.onnx", true);
            vm.HasLocalTranslationModels = true;
            vm.OcrTranslationTargets.Add(new TranslationTargetOption("en-es", "Opus-MT EN → ES", directModel: dummyModel));
            vm.SelectedOcrTranslationTarget = vm.OcrTranslationTargets[0];
            vm.OcrLocalTranslateEnabled = true;

            await vm.ProcessOcrCropAsync(new SKBitmap(40, 20));
            await Task.Delay(50);
            Assert.Equal("first bubble", vm.OcrResultText);
            Assert.Equal("TR:first bubble", vm.OcrTranslatedText);

            await vm.ProcessOcrCropAsync(new SKBitmap(40, 20));
            await Task.Delay(50);
            Assert.Equal("second bubble", vm.OcrResultText);
            Assert.Equal("TR:second bubble", vm.OcrTranslatedText);

            await vm.ProcessOcrCropAsync(new SKBitmap(40, 20));
            await Task.Delay(50);
            Assert.Equal("third bubble", vm.OcrResultText);
            Assert.Equal("TR:third bubble", vm.OcrTranslatedText);

            // Must not throw ObjectDisposedException
            vm.CloseOcrResult();
            Assert.False(vm.IsOcrResultOpen);
        }
        finally
        {
            AppDatabase.DeleteDatabaseFiles(dbPath);
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private sealed class FakeSinglePageSource : IComicSource
    {
        public string FilePath => "fake.cbz";
        public IReadOnlyList<ComicPage> Pages { get; } = [new ComicPage(0, "p1.png", "p1.png", "", "p1.png")];
        public IReadOnlyList<ChapterInfo> Chapters => [];
        public ComicMetadata? Metadata => null;
        public bool IsSolidStream => false;
        public Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default) => Task.FromResult<byte[]?>(null);
        public Task<SKBitmap?> DecodePageAsync(int index, CancellationToken ct = default) => Task.FromResult<SKBitmap?>(null);
        public Task<ImageMetadataInfo?> GetPageInfoAsync(int index, CancellationToken ct = default) => Task.FromResult<ImageMetadataInfo?>(null);
        public void Dispose() { }
    }

    private sealed class SequenceOcrService(params string[] texts) : IOcrService
    {
        private int _idx;
        public bool IsSupported => true;
        public IReadOnlyList<OcrLanguageOption> GetAvailableLanguages(string systemLabel) =>
            [new OcrLanguageOption("auto", systemLabel)];
        public Task<OcrRecognitionResult> RecognizeAsync(SKBitmap bitmap, string? languageTag, CancellationToken ct)
        {
            string t = texts[Math.Min(_idx++, texts.Length - 1)];
            return Task.FromResult(new OcrRecognitionResult(true, t, null));
        }
    }

    private sealed class PrefixTranslationService : ITranslationService
    {
        public Task<string> TranslateAsync(TranslationRequest request, IProgress<TranslationProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult($"TR:{request.Text}");
        public void UnloadCurrentModel() { }
        public void Dispose() { }
    }

    [Fact]
    public void OcrModelCatalog_And_Discovery_PrioritizesV5OverV4AndV3()
    {
        Assert.All(OcrModelCatalog.Models, m =>
        {
            Assert.False(string.IsNullOrWhiteSpace(m.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(m.Description));
            Assert.NotEmpty(m.Files);
        });
        Assert.NotNull(OcrModelCatalog.FindById("det-v5"));
        Assert.NotNull(OcrModelCatalog.FindById("latin-v5"));
        Assert.NotNull(OcrModelCatalog.FindById("en-v5"));
        Assert.NotNull(OcrModelCatalog.FindById("det-server"));

        string root = Path.Combine(Path.GetTempPath(), $"ocr_v5_prio_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllBytes(Path.Combine(root, "ch_PP-OCRv4_det_infer.onnx"), [1, 2]);
            File.WriteAllBytes(Path.Combine(root, "PP-OCRv5_mobile_det_infer.onnx"), [1, 2]);
            File.WriteAllBytes(Path.Combine(root, "en_PP-OCRv3_rec_infer.onnx"), [1, 2]);
            File.WriteAllText(Path.Combine(root, "en_PP-OCRv3_rec_infer.txt"), "a\n");
            File.WriteAllBytes(Path.Combine(root, "en_PP-OCRv5_rec_mobile_infer.onnx"), [1, 2]);
            File.WriteAllText(Path.Combine(root, "en_PP-OCRv5_rec_mobile_infer.txt"), "a\n");
            File.WriteAllBytes(Path.Combine(root, "latin_PP-OCRv5_rec_mobile_infer.onnx"), [1, 2]);
            File.WriteAllText(Path.Combine(root, "latin_PP-OCRv5_rec_mobile_infer.txt"), "a\n");

            var inv = OcrModelDiscovery.DiscoverModels(root);
            Assert.True(inv.IsReady);
            Assert.EndsWith("PP-OCRv5_mobile_det_infer.onnx", inv.DetModelPath, StringComparison.OrdinalIgnoreCase);

            var enModel = inv.RecModels.First(m => m.Tag == "en");
            Assert.EndsWith("en_PP-OCRv5_rec_mobile_infer.onnx", enModel.ModelPath, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(inv.RecModels, m => m.Tag == "latin");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void WritePiece(Stream dst, string piece, float score)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(piece);
        using var inner = new MemoryStream();
        // field 1 (string piece), wire type 2
        inner.WriteByte((1 << 3) | 2);
        WriteVarint(inner, (ulong)utf8.Length);
        inner.Write(utf8);
        // field 2 (float score), wire type 5
        inner.WriteByte((2 << 3) | 5);
        Span<byte> fbuf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(fbuf, BitConverter.SingleToInt32Bits(score));
        inner.Write(fbuf);
        // field 3 (int type = 1 NORMAL), wire type 0
        inner.WriteByte((3 << 3) | 0);
        inner.WriteByte(1);

        byte[] msg = inner.ToArray();
        dst.WriteByte((1 << 3) | 2);
        WriteVarint(dst, (ulong)msg.Length);
        dst.Write(msg);
    }

    private static void WriteVarint(Stream dst, ulong val)
    {
        while (val >= 0x80)
        {
            dst.WriteByte((byte)((val & 0x7F) | 0x80));
            val >>= 7;
        }
        dst.WriteByte((byte)val);
    }

    private static void CreateDummyOpusModel(string dir, bool includeVocab = true)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "encoder_model_quantized.onnx"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(dir, "decoder_model_merged_quantized.onnx"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(dir, "source.spm"), [1]);
        File.WriteAllText(Path.Combine(dir, "config.json"), "{}");
        if (includeVocab)
            File.WriteAllText(Path.Combine(dir, "vocab.json"), "{}");
    }

    private static void CreateDummyNllbModel(string dir)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "encoder_model_quantized.onnx"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(dir, "decoder_model_merged_quantized.onnx"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(dir, "sentencepiece.bpe.model"), [1]);
        File.WriteAllText(Path.Combine(dir, "tokenizer.json"), "{}");
        File.WriteAllText(Path.Combine(dir, "config.json"), "{}");
    }

    // CONC-09: UnloadCurrentModel no bloquea cuando no hay traducción activa.
    [Fact]
    public void OnnxTranslationService_UnloadCurrentModel_IdleService_ReturnsPromptly()
    {
        using var svc = new OnnxTranslationService();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        svc.UnloadCurrentModel();
        Assert.True(sw.ElapsedMilliseconds < 1000);
    }
}
