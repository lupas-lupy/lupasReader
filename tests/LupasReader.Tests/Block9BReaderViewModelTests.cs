using System.Reflection;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Sources;
using LupasReader.ViewModels;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 9B (ReaderViewModel.cs — 8 bugs 🟠):
/// COM-04, COM-05, COM-08, COM-10, COM-11, COM-18, COM-24, COM-25.
/// </summary>
public sealed class Block9BReaderViewModelTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppDatabase _db;
    private readonly LibraryRepository _libRepo;
    private readonly ThumbnailCacheRepository _thumbRepo;
    private readonly LocalizationService _loc;
    private readonly ImageProcessingService _imgProc;

    public Block9BReaderViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "lupas_b9b_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _db = new AppDatabase(Path.Combine(_tempDir, "test.db"));
        _libRepo = new LibraryRepository(_db);
        _thumbRepo = new ThumbnailCacheRepository(_db);
        _loc = new LocalizationService();
        _imgProc = new ImageProcessingService();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private sealed class RecordingTtsService : ITtsService
    {
        public bool IsSupported => true;
        public List<string?> SpokenVoices { get; } = [];
        public List<string> SpokenTexts { get; } = [];
        public int StopCount { get; private set; }
        public event EventHandler? SpeakCompleted { add { } remove { } }

        public IReadOnlyList<TtsVoiceChoice> GetVoices() =>
        [
            new TtsVoiceChoice("voice-en", "English Voice", "en", "English"),
            new TtsVoiceChoice("voice-es", "Spanish Voice", "es", "Spanish")
        ];

        public IReadOnlyList<TtsAudioOutputChoice> GetAudioOutputs() => [];

        public void Speak(string text, string? voiceName, int rate, int volume, int pitchPercent, string? audioOutputId = null)
        {
            SpokenTexts.Add(text);
            SpokenVoices.Add(voiceName);
        }

        public void Pause() { }
        public void Resume() { }
        public void Stop() => StopCount++;
        public void Dispose() { }
    }

    private sealed class TestComicSource : IComicSource
    {
        private readonly Dictionary<int, (int W, int H, SKColor Color)> _specs;
        private readonly Func<int, CancellationToken, Task>? _decodeDelay;

        public string FilePath { get; }
        public IReadOnlyList<ComicPage> Pages { get; }
        public IReadOnlyList<ChapterInfo> Chapters => [];
        public ComicMetadata? Metadata => null;
        public bool IsSolidStream => false;
        public int GetPageInfoCalls { get; private set; }

        public TestComicSource(
            int pageCount,
            Dictionary<int, (int W, int H, SKColor Color)>? specs = null,
            Func<int, CancellationToken, Task>? decodeDelay = null)
        {
            FilePath = $"test_{Guid.NewGuid():N}.cbz";
            _specs = specs ?? new Dictionary<int, (int, int, SKColor)>();
            _decodeDelay = decodeDelay;
            Pages = Enumerable.Range(0, pageCount)
                .Select(i => new ComicPage(i, $"p{i + 1:00}.png", $"p{i + 1:00}.png", "", ""))
                .ToList();
        }

        private (int W, int H, SKColor Color) Spec(int idx)
            => _specs.TryGetValue(idx, out var s) ? s : (100, 140, SKColors.SteelBlue);

        public Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default)
            => Task.FromResult<byte[]?>(null);

        public async Task<SKBitmap?> DecodePageAsync(int index, CancellationToken ct = default)
        {
            if (_decodeDelay is not null)
                await _decodeDelay(index, ct);
            ct.ThrowIfCancellationRequested();
            var (w, h, color) = Spec(index);
            var bmp = new SKBitmap(w, h);
            bmp.Erase(color);
            return bmp;
        }

        public Task<ImageMetadataInfo?> GetPageInfoAsync(int index, CancellationToken ct = default)
        {
            GetPageInfoCalls++;
            var (w, h, _) = Spec(index);
            return Task.FromResult<ImageMetadataInfo?>(new ImageMetadataInfo(w, h, 1024, "PNG"));
        }

        public void Dispose() { }
    }

    private ReaderViewModel CreateVm(
        IComicSource source,
        AppSettings? settings = null,
        ComicImageSettings? imgSettings = null,
        ITtsService? tts = null)
    {
        settings ??= new AppSettings();
        imgSettings ??= ComicImageSettings.FromDefaults(settings);
        return new ReaderViewModel(
            source, _imgProc, _libRepo, _thumbRepo, settings, _loc,
            imgSettings, 0, () => { }, ttsService: tts);
    }

    // ── COM-10: Pure double-page navigation ──

    [Fact]
    public void ComputeDoubleNextPrev_NormalMangaCoverAndPanoramic()
    {
        bool NoPan(int _) => false;

        // Sin offset de portada: pares (0,1), (2,3), (4)
        Assert.Equal(2, ReaderViewModel.ComputeDoubleNextPageIndex(0, 5, false, false, NoPan));
        Assert.Equal(4, ReaderViewModel.ComputeDoubleNextPageIndex(2, 5, false, false, NoPan));
        Assert.Equal(-1, ReaderViewModel.ComputeDoubleNextPageIndex(4, 5, false, false, NoPan));

        // Con offset de portada: (0), (1,2), (3,4)
        Assert.Equal(1, ReaderViewModel.ComputeDoubleNextPageIndex(0, 5, false, true, NoPan));
        Assert.Equal(3, ReaderViewModel.ComputeDoubleNextPageIndex(1, 5, false, true, NoPan));
        Assert.Equal(-1, ReaderViewModel.ComputeDoubleNextPageIndex(3, 5, false, true, NoPan));

        // Prev desde (3,4) -> (1,2) -> (0) -> -1
        Assert.Equal(1, ReaderViewModel.ComputeDoublePrevPageIndex(3, 5, false, true, NoPan));
        Assert.Equal(0, ReaderViewModel.ComputeDoublePrevPageIndex(1, 5, false, true, NoPan));
        Assert.Equal(-1, ReaderViewModel.ComputeDoublePrevPageIndex(0, 5, false, true, NoPan));

        // Manga con offset de portada: (0), (2,1), (4,3)
        Assert.Equal(1, ReaderViewModel.ComputeDoubleNextPageIndex(0, 5, true, true, NoPan));
        Assert.Equal(3, ReaderViewModel.ComputeDoubleNextPageIndex(2, 5, true, true, NoPan));
        Assert.Equal(1, ReaderViewModel.ComputeDoublePrevPageIndex(3, 5, true, true, NoPan));

        // Panorámica en página 1: (0), (1), (2,3)
        bool Pan1(int i) => i == 1;
        Assert.Equal(1, ReaderViewModel.ComputeDoubleNextPageIndex(0, 4, false, false, Pan1));
        Assert.Equal(2, ReaderViewModel.ComputeDoubleNextPageIndex(1, 4, false, false, Pan1));
        Assert.Equal(1, ReaderViewModel.ComputeDoublePrevPageIndex(2, 4, false, false, Pan1));
    }

    // ── COM-08: Guided View blocks view/fit/zoom changes and restores Webtoon cleanly ──

    [Fact]
    public void GuidedView_BlocksViewFitZoomCommands_AndRestoresWebtoonState()
    {
        var source = new TestComicSource(4);
        var settings = new AppSettings { ViewMode = ViewMode.Webtoon, FitMode = FitMode.FitWidth };
        var imgSettings = ComicImageSettings.FromDefaults(settings);
        imgSettings.ViewMode = ViewMode.Webtoon;
        imgSettings.WebtoonZoom = 1.6;
        using var vm = CreateVm(source, settings, imgSettings);

        vm.ZoomFactor = 1.6;
        Assert.Equal(ViewMode.Webtoon, vm.ViewMode);

        // Entrar en Guided View desde Webtoon
        vm.ToggleGuidedView();
        Assert.True(vm.IsGuidedViewActive);
        Assert.Equal(ViewMode.Single, vm.ViewMode);

        double zoomBefore = vm.ZoomFactor;
        var fitBefore = vm.FitMode;

        // Comandos bloqueados en Lectura Guiada
        vm.CycleViewMode();
        vm.CycleFitMode();
        vm.ZoomIn();
        vm.ZoomOut();
        vm.ResetZoom();

        Assert.Equal(ViewMode.Single, vm.ViewMode);
        Assert.Equal(fitBefore, vm.FitMode);
        Assert.Equal(zoomBefore, vm.ZoomFactor);

        // Salir restaura Webtoon y zoom
        vm.ToggleGuidedView();
        Assert.False(vm.IsGuidedViewActive);
        Assert.Equal(ViewMode.Webtoon, vm.ViewMode);
        Assert.Equal(1.6, vm.ZoomFactor, precision: 3);
    }

    // ── COM-11: Webtoon clears bitmaps; GoToPage cancels Guided Auto-TTS ──

    [Fact]
    public void GoToPage_CancelsGuidedAutoTts_AndWebtoonClearsBitmaps()
    {
        var tts = new RecordingTtsService();
        var source = new TestComicSource(4);
        using var vm = CreateVm(source, tts: tts);

        // Simular TTS guiado activo vía reflection
        var activeField = typeof(ReaderViewModel).GetField("_guidedTtsActive", BindingFlags.NonPublic | BindingFlags.Instance)!;
        activeField.SetValue(vm, true);

        vm.GoToPage(1);

        Assert.True(tts.StopCount >= 1);
        Assert.False((bool)activeField.GetValue(vm)!);

        // Asignar bitmaps simulados y cambiar a Webtoon
        using var bmp = new SKBitmap(10, 10);
        vm.LeftBitmap = new SharedBitmap(bmp);
        vm.RightBitmap = new SharedBitmap(bmp.Copy());

        vm.SetViewModeCommand.Execute("Webtoon");

        Assert.Null(vm.LeftBitmap);
        Assert.Null(vm.RightBitmap);
    }

    // ── COM-05: CloseOcrResult clears scanning/translating flags ──

    [Fact]
    public void CloseOcrResult_ResetsStuckOcrAndTranslationFlags()
    {
        var source = new TestComicSource(2);
        using var vm = CreateVm(source);

        vm.IsOcrScanning = true;
        vm.IsOcrTranslating = true;

        vm.CloseOcrResult();

        Assert.False(vm.IsOcrScanning);
        Assert.False(vm.IsOcrTranslating);
    }

    // ── COM-04: StartGuidedSpeechBlock uses translated voice when queue is translated ──

    [Fact]
    public void StartGuidedSpeechBlock_UsesTranslatedVoiceWhenQueueIsTranslated()
    {
        var tts = new RecordingTtsService();
        var settings = new AppSettings
        {
            OcrTtsVoiceName = "voice-en",
            OcrTranslatedTtsVoiceName = "voice-es"
        };
        var source = new TestComicSource(2);
        using var vm = CreateVm(source, settings, tts: tts);

        var queueField = typeof(ReaderViewModel).GetField("_guidedSpeechQueue", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var isTrField = typeof(ReaderViewModel).GetField("_guidedQueueIsTranslated", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var startMethod = typeof(ReaderViewModel).GetMethod("StartGuidedSpeechBlock", BindingFlags.NonPublic | BindingFlags.Instance)!;

        queueField.SetValue(vm, (IReadOnlyList<(string, SKRect)>)[("Hola mundo", SKRect.Empty)]);
        isTrField.SetValue(vm, true);

        startMethod.Invoke(vm, [0]);

        Assert.Single(tts.SpokenVoices);
        Assert.Equal("voice-es", tts.SpokenVoices[0]);

        // Ahora sin traducir -> voz original
        isTrField.SetValue(vm, false);
        startMethod.Invoke(vm, [0]);

        Assert.Equal(2, tts.SpokenVoices.Count);
        Assert.Equal("voice-en", tts.SpokenVoices[1]);
    }

    // ── COM-24: Cold cache panoramic heuristic queries GetPageInfoAsync ──

    [Fact]
    public async Task RenderCurrentPageAsync_DoubleMode_ColdCache_DetectsPanoramicCompanion()
    {
        var specs = new Dictionary<int, (int W, int H, SKColor Color)>
        {
            [0] = (100, 140, SKColors.Red),
            [1] = (2000, 800, SKColors.Green) // panorámica (> 1.3 ratio)
        };
        var source = new TestComicSource(3, specs);
        var settings = new AppSettings { ViewMode = ViewMode.Double, DoubleCoverOffset = false };
        var imgSettings = ComicImageSettings.FromDefaults(settings);
        imgSettings.ViewMode = ViewMode.Double;
        using var vm = CreateVm(source, settings, imgSettings);

        await vm.RenderCurrentPageAsync();

        Assert.True(source.GetPageInfoCalls >= 2);
        Assert.NotNull(vm.LeftBitmap);
        Assert.Null(vm.RightBitmap); // no emparejada con la panorámica #1
    }

    // ── COM-25: Render generation prevents stale render from overwriting newer bitmap ──

    [Fact]
    public async Task RenderCurrentPageAsync_StaleRender_DoesNotOverwriteNewerBitmap()
    {
        var slowGate = new TaskCompletionSource();
        var specs = new Dictionary<int, (int W, int H, SKColor Color)>
        {
            [0] = (100, 100, SKColors.Red),
            [1] = (120, 120, SKColors.Blue)
        };
        var source = new TestComicSource(2, specs, async (idx, ct) =>
        {
            if (idx == 0)
                await slowGate.Task;
        });
        var settings = new AppSettings { ViewMode = ViewMode.Single };
        var imgSettings = ComicImageSettings.FromDefaults(settings);
        imgSettings.ViewMode = ViewMode.Single;
        using var vm = CreateVm(source, settings, imgSettings);

        var firstRender = vm.RenderCurrentPageAsync();
        vm.CurrentIndex = 1;
        var secondRender = vm.RenderCurrentPageAsync();
        await secondRender;

        Assert.NotNull(vm.LeftBitmap);
        Assert.Equal(120, vm.LeftBitmap!.Width);

        slowGate.SetResult();
        await firstRender;

        Assert.NotNull(vm.LeftBitmap);
        Assert.Equal(120, vm.LeftBitmap!.Width);
    }
}
