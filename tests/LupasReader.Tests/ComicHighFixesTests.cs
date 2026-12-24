using System.Reflection;
using Avalonia;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Ocr;
using LupasReader.Services.Sources;
using LupasReader.ViewModels;
using LupasReader.Views;
using Microsoft.Data.Sqlite;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class ComicHighFixesTests : IDisposable
{
    private readonly string _tempDir;

    public ComicHighFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_ComicHigh_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore transient locks on Windows.
        }
    }

    private (ReaderViewModel Vm, FakeSource Source, RecordingTts Tts) CreateReader(int pageCount = 25, ViewMode mode = ViewMode.Webtoon)
    {
        var db = new AppDatabase(Path.Combine(_tempDir, $"comic_{Guid.NewGuid():N}.db"));
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var settings = new SettingsRepository(db).Load();
        settings.ViewMode = mode;
        var loc = new LocalizationService();
        var imgProc = new ImageProcessingService();
        var source = new FakeSource(pageCount);
        var tts = new RecordingTts();
        var vm = new ReaderViewModel(
            source,
            imgProc,
            libRepo,
            thumbRepo,
            settings,
            loc,
            new ComicImageSettings { ViewMode = mode },
            initialPage: 0,
            onSessionChanged: () => { },
            ocrService: new NoOpOcr(),
            ttsService: tts,
            isNotInLibrary: true);
        return (vm, source, tts);
    }

    // ═══════════════════════════════════════════════════════════════
    // COMIC-03 & COMIC-04: Webtoon unload sliding window & state sync
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void ReaderViewModel_Webtoon_NotifyCurrentPageUpdatesStateAndUnloadsDistantPages()
    {
        var (vm, source, _) = CreateReader(pageCount: 30, mode: ViewMode.Webtoon);
        using (source)
        using (vm)
        {
            Assert.True(vm.IsWebtoonMode);
            Assert.Equal(30, vm.WebtoonPages.Count);

            // Inject dummy loaded SharedBitmap into page 0 and page 20.
            var p0 = vm.WebtoonPages[0];
            var p20 = vm.WebtoonPages[20];
            var s0 = new SharedBitmap(CreateBmp(40, 80));
            var s20 = new SharedBitmap(CreateBmp(40, 80));
            p0.KnownWidth = 40;
            p0.KnownHeight = 80;
            p0.PageSharedBitmap = s0;
            p20.PageSharedBitmap = s20;

            vm.NotifyWebtoonCurrentPage(20);

            Assert.Equal(20, vm.CurrentIndex);
            Assert.Equal("21", vm.PageInputText);
            Assert.False(p0.HasLoadedBitmap);
            Assert.Equal(40, p0.KnownWidth);
            Assert.Equal(80, p0.KnownHeight);
            Assert.Null(s0.Bitmap); // ref released
            Assert.True(p20.HasLoadedBitmap);

            vm.UnloadAllWebtoonPages();
            Assert.False(p20.HasLoadedBitmap);
            Assert.Null(s20.Bitmap);
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // COMIC-05: ComputeProjectedRect handles scaled zoom coordinates
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void ReaderView_ComputeProjectedRect_UsesBothTransformedCorners()
    {
        var rect = ReaderView.ComputeProjectedRect(new Point(100, 50), new Point(300, 450));
        Assert.Equal(new Rect(100, 50, 200, 400), rect);

        var reversed = ReaderView.ComputeProjectedRect(new Point(300, 450), new Point(100, 50));
        Assert.Equal(new Rect(100, 50, 200, 400), reversed);
    }

    // ═══════════════════════════════════════════════════════════════
    // COMIC-06: ToggleOcrTtsPlay always uses original voice settings
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void ReaderViewModel_ToggleOcrTtsPlay_UsesOriginalVoiceEvenAfterTranslatedGuidedView()
    {
        var (vm, source, tts) = CreateReader(pageCount: 3, mode: ViewMode.Single);
        using (source)
        using (vm)
        {
            var settingsField = typeof(ReaderViewModel).GetField("_settings", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var settings = (AppSettings)settingsField.GetValue(vm)!;
            settings.OcrTtsVoiceName = "orig-voice";
            settings.OcrTranslatedTtsVoiceName = "translated-voice";

            // Switch UI profile to translated so GetOriginalOcrTtsParams reads from _settings.OcrTtsVoiceName
            // while verifying ToggleOcrTtsPlay never uses the translated voice.
            vm.OcrTtsProfileIndex = 1;

            vm.OcrResultText = "Original panel dialogue";
            vm.ToggleOcrTtsPlay();

            Assert.Equal("orig-voice", tts.LastVoiceId);
            Assert.Equal("Original panel dialogue", tts.LastText);
        }
    }

    private static SKBitmap CreateBmp(int w, int h)
    {
        var bmp = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        bmp.Erase(SKColors.Gray);
        return bmp;
    }

    private sealed class FakeSource(int pageCount) : IComicSource
    {
        public string FilePath => "fake_webtoon.cbz";
        public IReadOnlyList<ComicPage> Pages { get; } = Enumerable.Range(0, pageCount)
            .Select(i => new ComicPage(i, $"{i:000}.png", $"{i:000}.png", "", $"{i:000}.png"))
            .ToList();
        public IReadOnlyList<ChapterInfo> Chapters { get; } = [];
        public ComicMetadata? Metadata => null;
        public bool IsSolidStream => false;
        public Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default) => Task.FromResult<byte[]?>(null);
        public Task<SKBitmap?> DecodePageAsync(int index, CancellationToken ct = default) => Task.FromResult<SKBitmap?>(CreateBmp(40, 80));
        public Task<ImageMetadataInfo?> GetPageInfoAsync(int index, CancellationToken ct = default) => Task.FromResult<ImageMetadataInfo?>(new ImageMetadataInfo(40, 80, 32, "PNG"));
        public void Dispose() { }
    }

    private sealed class NoOpOcr : IOcrService
    {
        public bool IsSupported => false;
        public IReadOnlyList<OcrLanguageOption> GetAvailableLanguages(string systemLanguageLabel) => [];
        public Task<OcrRecognitionResult> RecognizeAsync(SKBitmap bitmap, string? languageTag, CancellationToken ct = default)
            => Task.FromResult(new OcrRecognitionResult(false, ""));
    }

    private sealed class RecordingTts : ITtsService
    {
        public bool IsSupported => true;
        public string? LastVoiceId { get; private set; }
        public string? LastText { get; private set; }
        public event EventHandler? SpeakCompleted { add { } remove { } }
        public IReadOnlyList<TtsVoiceChoice> GetVoices() => [new TtsVoiceChoice("orig-voice", "Original", "es"), new TtsVoiceChoice("translated-voice", "Translated", "en")];
        public IReadOnlyList<TtsAudioOutputChoice> GetAudioOutputs() => [];
        public void Speak(string text, string? voiceName, int rate, int volume, int pitchPercent, string? audioOutputId = null)
        {
            LastText = text;
            LastVoiceId = voiceName;
        }
        public void Pause() { }
        public void Resume() { }
        public void Stop() { }
        public void Dispose() { }
    }
}
