using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Ocr;
using LupasReader.Services.Sources;
using LupasReader.Services.Translation;
using LupasReader.ViewModels;
using Microsoft.Data.Sqlite;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class AiMediumFixesTests : IDisposable
{
    private readonly string _tempDir;

    public AiMediumFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_AiMed_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private sealed class DisposableFakeOcrService : IOcrService, IDisposable
    {
        public bool IsSupported => true;
        public int DisposeCount { get; private set; }

        public IReadOnlyList<OcrLanguageOption> GetAvailableLanguages(string systemLanguageLabel) => [];

        public Task<OcrRecognitionResult> RecognizeAsync(SKBitmap bitmap, string? languageTag, CancellationToken ct = default)
            => Task.FromResult(new OcrRecognitionResult(true, "ok"));

        public void Dispose() => DisposeCount++;
    }

    private sealed class DummyComicSource : IComicSource
    {
        public string FilePath => "dummy.cbz";
        public IReadOnlyList<ComicPage> Pages { get; } = [new ComicPage(0, "1.png", "1.png", "", "")];
        public IReadOnlyList<ChapterInfo> Chapters { get; } = [];
        public ComicMetadata? Metadata => null;
        public bool IsSolidStream => false;
        public Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default) => Task.FromResult<byte[]?>(null);
        public Task<SKBitmap?> DecodePageAsync(int index, CancellationToken ct = default) => Task.FromResult<SKBitmap?>(null);
        public Task<ImageMetadataInfo?> GetPageInfoAsync(int index, CancellationToken ct = default) => Task.FromResult<ImageMetadataInfo?>(null);
        public void Dispose() { }
    }

    [Fact]
    public void HybridOcrService_Dispose_DisposesWindowsAndOnnx()
    {
        var fakeWin = new DisposableFakeOcrService();
        var hybrid = new HybridOcrService(fakeWin, new OnnxOcrService(() => new OcrModelInventory(null, null, [], 0)));

        hybrid.Dispose();
        hybrid.Dispose();

        Assert.Equal(1, fakeWin.DisposeCount);
    }

    [Fact]
    public void ReaderViewModel_Dispose_DoesNotDisposeInjectedOcrService()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "reader_ocr.db"));
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var annRepo = new EbookAnnotationRepository(db);
        var presetRepo = new EffectPresetRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        var imgProc = new ImageProcessingService();
        var log = new LogService(settings, settingsRepo);
        var fakeOcr = new DisposableFakeOcrService();

        var vm = new ReaderViewModel(
            new DummyComicSource(),
            imgProc,
            libRepo,
            thumbRepo,
            settings,
            loc,
            ComicImageSettings.FromDefaults(settings),
            0,
            () => { },
            log,
            annRepo,
            settingsRepo,
            presetRepo,
            ocrService: fakeOcr,
            ttsService: new NullTtsService(),
            isNotInLibrary: true);

        vm.Dispose();
        Assert.Equal(0, fakeOcr.DisposeCount);
    }

    [Fact]
    public void OcrModelDiscovery_DetServerIsReachableAndPreferredDetectorIsRespected()
    {
        string root = Path.Combine(_tempDir, "ocr_models");
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "PP-OCRv5_mobile_det_infer.onnx"), [1]);
        File.WriteAllBytes(Path.Combine(root, "ch_PP-OCRv4_det_server_infer.onnx"), [1]);
        File.WriteAllBytes(Path.Combine(root, "en_PP-OCRv5_mobile_rec_infer.onnx"), [1]);

        var autoInv = OcrModelDiscovery.DiscoverModels(root);
        Assert.NotNull(autoInv.DetModelPath);
        Assert.EndsWith("ch_PP-OCRv4_det_server_infer.onnx", autoInv.DetModelPath, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(autoInv.DetModels);
        Assert.Equal(2, autoInv.DetModels!.Count);

        var v5Inv = OcrModelDiscovery.DiscoverModelsWithPreference("det-v5", root);
        Assert.NotNull(v5Inv.DetModelPath);
        Assert.EndsWith("PP-OCRv5_mobile_det_infer.onnx", v5Inv.DetModelPath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OnnxOcrService_SelectRecModel_PrefersLatinForEuropeanAndMultiForCjk()
    {
        var models = new List<DiscoveredOcrRecModel>
        {
            new("en", "English", "en.onnx", null),
            new("latin", "Latin", "latin.onnx", null),
            new("multi", "Multilingual", "multi.onnx", null)
        };

        Assert.Equal("latin", OnnxOcrService.SelectRecModel(models, "fr-FR")?.Tag);
        Assert.Equal("latin", OnnxOcrService.SelectRecModel(models, "de")?.Tag);
        Assert.Equal("latin", OnnxOcrService.SelectRecModel(models, "pt-BR")?.Tag);
        Assert.Equal("latin", OnnxOcrService.SelectRecModel(models, "ca")?.Tag);
        Assert.Equal("latin", OnnxOcrService.SelectRecModel(models, "it")?.Tag);
        Assert.Equal("en", OnnxOcrService.SelectRecModel(models, "en-US")?.Tag);
        Assert.Equal("multi", OnnxOcrService.SelectRecModel(models, "ja-JP")?.Tag);
        Assert.Equal("multi", OnnxOcrService.SelectRecModel(models, "zh-CN")?.Tag);
    }

    [Fact]
    public void ExtractMissedInkStrip_HandlesUnallocatedAndNonBgraBitmaps()
    {
        using var unallocated = new SKBitmap();
        Assert.Null(OcrTextPostProcessor.ExtractMissedInkStrip(unallocated, 0, 10));

        using var gray = new SKBitmap(new SKImageInfo(40, 30, SKColorType.Gray8, SKAlphaType.Opaque));
        using (var c = new SKCanvas(gray))
        {
            c.Clear(SKColors.White);
            using var p = new SKPaint { Color = SKColors.Black };
            c.DrawRect(new SKRect(5, 5, 25, 20), p);
        }

        using var strip = OcrTextPostProcessor.ExtractMissedInkStrip(gray, 0, 30);
        Assert.NotNull(strip);

        using var rgba = new SKBitmap(new SKImageInfo(40, 30, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(rgba))
        {
            c.Clear(SKColors.White);
            using var p = new SKPaint { Color = SKColors.Black };
            c.DrawRect(new SKRect(5, 5, 25, 20), p);
        }

        using var stripRgba = OcrTextPostProcessor.ExtractMissedInkStrip(rgba, 0, 30);
        Assert.NotNull(stripRgba);
    }

    [Fact]
    public async Task ExecuteBridgeAsync_RecalculatesTotalWhenHop2SegmentCountDiffers()
    {
        var reports = new List<TranslationProgress>();
        var syncProgress = new CapturingProgress(reports);

        string longHop2 = string.Concat(System.Linq.Enumerable.Repeat("一文目。", 90)); // > 320 chars -> multiple CJK segments
        int expectedHop2Count = OnnxTranslationService.SplitIntoSegments(longHop2).Count;
        Assert.True(expectedHop2Count > 1);

        string output = await OnnxTranslationService.ExecuteBridgeAsync(
            "One short sentence.",
            (_, p, _) =>
            {
                p?.Report(new TranslationProgress(1, 1, "mid"));
                return Task.FromResult(longHop2);
            },
            (_, p, _) =>
            {
                for (int i = 1; i <= expectedHop2Count; i++)
                    p?.Report(new TranslationProgress(i, expectedHop2Count, $"p{i}"));
                return Task.FromResult("final");
            },
            syncProgress,
            CancellationToken.None);

        Assert.Equal("final", output);
        Assert.Equal(1 + expectedHop2Count, reports.Count);
        Assert.Equal(new TranslationProgress(1, 2, "mid"), reports[0]);
        Assert.Equal(new TranslationProgress(2, 1 + expectedHop2Count, "p1"), reports[1]);
        Assert.Equal(new TranslationProgress(1 + expectedHop2Count, 1 + expectedHop2Count, $"p{expectedHop2Count}"), reports[^1]);
        Assert.All(reports, r => Assert.True(r.CompletedSegments <= r.TotalSegments));
    }

    private sealed class CapturingProgress(List<TranslationProgress> list) : IProgress<TranslationProgress>
    {
        public void Report(TranslationProgress value) => list.Add(value);
    }

    [Fact]
    public void SplitIntoSegments_SplitsCjkWithoutSpacesAndHardSplitsLongUnpunctuatedText()
    {
        string cjk = string.Concat(System.Linq.Enumerable.Repeat("これはテストの文章です。", 35));
        var cjkSegments = OnnxTranslationService.SplitIntoSegments(cjk);
        Assert.True(cjkSegments.Count >= 35);
        Assert.All(cjkSegments, s => Assert.EndsWith("。", s.Text));

        string longNoPunct = new string('あ', 700);
        var hardSegments = OnnxTranslationService.SplitIntoSegments(longNoPunct);
        Assert.True(hardSegments.Count >= 3);
        Assert.All(hardSegments, s => Assert.True(s.Text.Length <= 320));
    }

    [Fact]
    public void SentencePieceUnigramTokenizer_RejectsMalformedProtobufWithoutInfiniteLoop()
    {
        // 1) Varint overflow (> 10 continuation bytes)
        byte[] overflow = [0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x01];
        Assert.Throws<InvalidDataException>(() => SentencePieceUnigramTokenizer.Load(new MemoryStream(overflow)));

        // 2) Negative int length in SkipField (field 2 wire type 2, length = 0xFFFFFFFF)
        byte[] negLen = [0x12, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F];
        Assert.Throws<InvalidDataException>(() => SentencePieceUnigramTokenizer.Load(new MemoryStream(negLen)));

        // 3) Truncated fixed64 in SkipField (field 2 wire type 1)
        byte[] truncFixed64 = [0x11, 0x01, 0x02];
        Assert.Throws<InvalidDataException>(() => SentencePieceUnigramTokenizer.Load(new MemoryStream(truncFixed64)));

        // 4) Truncated fixed32 in ParseSentencePiece (field 1 len=3: field 2 wire type 5 + 2 bytes)
        byte[] truncFixed32 = [0x0A, 0x03, 0x15, 0x00, 0x00];
        Assert.Throws<InvalidDataException>(() => SentencePieceUnigramTokenizer.Load(new MemoryStream(truncFixed32)));
    }
}
