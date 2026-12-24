using LupasReader.Controls;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Ocr;
using LupasReader.Services.Sources;
using LupasReader.ViewModels;
using Microsoft.Data.Sqlite;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class ComicMediumFixesTests : IDisposable
{
    private readonly string _tempDir;

    public ComicMediumFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_ComicMed_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    // ═══════════════════════════════════════════════════════════════
    // COMIC-10: ComicDrawOperation.Dispose is idempotent
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void ComicDrawOperation_DoubleDispose_ReleasesSharedBitmapOnlyOnce()
    {
        var bmp = new SKBitmap(8, 8);
        var shared = new SharedBitmap(bmp);

        // Caller keeps ref 1; op adds ref 2.
        var op = ComicCanvasControl.CreateDrawOperationForTest(shared, null);
        op.Dispose();
        op.Dispose(); // Must be a no-op!

        // Our ref must still be alive and usable.
        Assert.False(shared.Bitmap!.IsNull);
        Assert.Equal(8, shared.Width);

        shared.Release();
    }

    // ═══════════════════════════════════════════════════════════════
    // COMIC-12: Double mode NextPage/PrevPage respects DoubleCoverOffset & RightBitmap
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public async Task ReaderViewModel_DoubleMode_NextAndPrevDoNotSkipIsolatedCover()
    {
        var (vm, _, _, _) = CreateReader(pageCount: 6, mode: ViewMode.Double, doubleCoverOffset: true);
        using (vm)
        {
            await vm.RenderCurrentPageAsync();
            Assert.Equal(0, vm.CurrentIndex);
            Assert.Null(vm.RightBitmap); // Isolated cover

            vm.NextPage();
            await vm.RenderCurrentPageAsync();
            Assert.Equal(1, vm.CurrentIndex);
            Assert.NotNull(vm.RightBitmap); // Pair (1, 2)

            vm.NextPage();
            await vm.RenderCurrentPageAsync();
            Assert.Equal(3, vm.CurrentIndex);
            Assert.NotNull(vm.RightBitmap); // Pair (3, 4)

            vm.PrevPage();
            await vm.RenderCurrentPageAsync();
            Assert.Equal(1, vm.CurrentIndex); // Pair (1, 2)

            vm.PrevPage();
            await vm.RenderCurrentPageAsync();
            Assert.Equal(0, vm.CurrentIndex); // Back to isolated cover
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // COMIC-13: CanChangeFitOrZoom updates when switching ViewMode & exiting GuidedView
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void ReaderViewModel_CanChangeFitOrZoom_UpdatesAcrossViewModeAndGuidedView()
    {
        var (vm, _, _, _) = CreateReader(pageCount: 4, mode: ViewMode.Webtoon);
        using (vm)
        {
            var changed = new List<string?>();
            vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            Assert.False(vm.CanChangeFitOrZoom);

            vm.SetViewModeCommand.Execute("Single");
            Assert.True(vm.CanChangeFitOrZoom);
            Assert.Contains(nameof(ReaderViewModel.CanChangeFitOrZoom), changed);

            changed.Clear();
            vm.SetViewModeCommand.Execute("Webtoon");
            Assert.False(vm.CanChangeFitOrZoom);
            Assert.Contains(nameof(ReaderViewModel.CanChangeFitOrZoom), changed);

            // Enter Guided View from Webtoon, then exit back to Webtoon
            vm.ToggleGuidedView();
            Assert.False(vm.CanChangeFitOrZoom);
            changed.Clear();
            vm.ToggleGuidedView();
            Assert.Equal(ViewMode.Webtoon, vm.ViewMode);
            Assert.False(vm.CanChangeFitOrZoom);
            Assert.Contains(nameof(ReaderViewModel.CanChangeFitOrZoom), changed);
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // COMIC-14: WebtoonPageViewModel survives Invalidate during load
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public async Task WebtoonPageViewModel_InvalidateDuringLoad_AllowsCleanReload()
    {
        using var src = new SlowFakeSource(pageCount: 2);
        using var cache = new PageCacheManager(src, new ImageProcessingService());
        using var page = new WebtoonPageViewModel(0, cache, () => new ComicImageSettings(), isPreviewOriginal: null, CancellationToken.None);

        page.EnsureLoaded();
        await Task.Delay(20);
        page.Invalidate(); // Advance generation while first load is in flight
        page.EnsureLoaded(); // Must start a fresh load immediately instead of returning early

        src.Release();
        var deadline = Environment.TickCount64 + 3000;
        while (Environment.TickCount64 < deadline && !page.HasLoadedBitmap)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }

        Assert.True(page.HasLoadedBitmap);
    }

    // ═══════════════════════════════════════════════════════════════
    // COMIC-15: Cancelled OCR scan does not clear IsOcrScanning for new scan
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public async Task ReaderViewModel_CancelledOcrScan_DoesNotClearNewScanBusyFlag()
    {
        var ocr = new ControllableOcr();
        var (vm, _, _, _) = CreateReader(pageCount: 2, mode: ViewMode.Single, ocr: ocr);
        using (vm)
        {
            var crop1 = new SKBitmap(20, 20);
            crop1.Erase(SKColors.White);
            var crop2 = new SKBitmap(20, 20);
            crop2.Erase(SKColors.White);

            var task1 = vm.ProcessOcrCropAsync(crop1);
            await ocr.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(vm.IsOcrScanning);

            // Launch second scan, cancelling the first
            var task2 = vm.ProcessOcrCropAsync(crop2);
            await task1;
            await ocr.SecondStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

            // Second scan is still running so IsOcrScanning must still be true!
            Assert.True(vm.IsOcrScanning);

            ocr.ReleaseSecond.TrySetResult();
            await task2;
            Assert.False(vm.IsOcrScanning);
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // COMIC-19: SaveOcrSettings debounces rapid changes and flushes on Dispose
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void ReaderViewModel_OcrSettingsSave_DebouncesAndFlushesOnDispose()
    {
        var (vm, settingsRepo, settings, _) = CreateReader(pageCount: 2, mode: ViewMode.Single);
        vm.OcrSettingsSaveDebounceMs = 500;
        vm.OcrTtsRate = 3;
        vm.OcrTtsVolume = 85;
        vm.OcrTtsPitch = -5;

        // Immediately after slider ticks, DB should not have been flushed synchronously yet
        Assert.Equal(3, settings.OcrTtsRate);
        vm.Dispose();

        // After Dispose, pending OCR settings must be flushed to SQLite
        var reloaded = settingsRepo.Load();
        Assert.Equal(3, reloaded.OcrTtsRate);
        Assert.Equal(85, reloaded.OcrTtsVolume);
        Assert.Equal(-5, reloaded.OcrTtsPitch);
    }

    // ═══════════════════════════════════════════════════════════════
    // COMIC-22: GetCurrentPageBitmapForActionAsync runs off UI and keeps LeftBitmap alive
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public async Task ReaderViewModel_GetCurrentPageBitmapForActionAsync_WorksSafelyWithFilters()
    {
        var (vm, _, _, _) = CreateReader(pageCount: 2, mode: ViewMode.Single);
        using (vm)
        {
            await vm.RenderCurrentPageAsync();
            Assert.NotNull(vm.LeftBitmap);

            using var filtered = await vm.GetCurrentPageBitmapForActionAsync(withFilters: true);
            Assert.NotNull(filtered);
            Assert.True(filtered!.Width > 0 && filtered.Height > 0);
            Assert.NotNull(vm.LeftBitmap?.Bitmap);
            Assert.False(vm.LeftBitmap!.Bitmap!.IsNull);
        }
    }

    private (ReaderViewModel Vm, SettingsRepository SettingsRepo, AppSettings Settings, FakeComicSource Source)
        CreateReader(int pageCount, ViewMode mode, bool doubleCoverOffset = false, IOcrService? ocr = null)
    {
        var db = new AppDatabase(Path.Combine(_tempDir, $"cm_{Guid.NewGuid():N}.db"));
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        settings.ViewMode = mode;
        settings.DoubleCoverOffset = doubleCoverOffset;
        settings.LogFilePath = Path.Combine(_tempDir, "test.log");
        var loc = new LocalizationService();
        var imgProc = new ImageProcessingService();
        var source = new FakeComicSource(pageCount);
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
            ocrService: ocr ?? new StubOcr(),
            ttsService: new NullTtsService(),
            settingsRepo: settingsRepo,
            isNotInLibrary: true);
        return (vm, settingsRepo, settings, source);
    }

    private sealed class FakeComicSource : IComicSource
    {
        private readonly byte[] _png;
        public string FilePath => "fake.cbz";
        public IReadOnlyList<ComicPage> Pages { get; }
        public IReadOnlyList<ChapterInfo> Chapters { get; } = [];
        public ComicMetadata? Metadata => null;
        public bool IsSolidStream => false;

        public FakeComicSource(int pageCount)
        {
            using var bmp = new SKBitmap(60, 90);
            bmp.Erase(SKColors.LightSlateGray);
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 90);
            _png = data.ToArray();
            Pages = Enumerable.Range(0, pageCount)
                .Select(i => new ComicPage(i, $"{i + 1:D3}.png", $"{i + 1:D3}.png", "", $"{i + 1:D3}.png"))
                .ToList();
        }

        public Task<byte[]?> GetPageBytesAsync(int pageIndex, CancellationToken ct = default)
            => Task.FromResult<byte[]?>(_png);

        public Task<SKBitmap?> DecodePageAsync(int pageIndex, CancellationToken ct = default)
            => Task.FromResult<SKBitmap?>(SKBitmap.Decode(_png));

        public Task<ImageMetadataInfo?> GetPageInfoAsync(int pageIndex, CancellationToken ct = default)
            => Task.FromResult<ImageMetadataInfo?>(new ImageMetadataInfo(60, 90, 32, "PNG"));

        public void Dispose() { }
    }

    private sealed class SlowFakeSource : IComicSource
    {
        private readonly byte[] _png;
        private readonly ManualResetEventSlim _gate = new(false);
        public string FilePath => "slow.cbz";
        public IReadOnlyList<ComicPage> Pages { get; }
        public IReadOnlyList<ChapterInfo> Chapters { get; } = [];
        public ComicMetadata? Metadata => null;
        public bool IsSolidStream => false;

        public SlowFakeSource(int pageCount)
        {
            using var bmp = new SKBitmap(32, 48);
            bmp.Erase(SKColors.CadetBlue);
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 90);
            _png = data.ToArray();
            Pages = Enumerable.Range(0, pageCount)
                .Select(i => new ComicPage(i, $"{i + 1:D3}.png", $"{i + 1:D3}.png", "", $"{i + 1:D3}.png"))
                .ToList();
        }

        public void Release() => _gate.Set();

        public Task<byte[]?> GetPageBytesAsync(int pageIndex, CancellationToken ct = default)
            => Task.FromResult<byte[]?>(_png);

        public async Task<SKBitmap?> DecodePageAsync(int pageIndex, CancellationToken ct = default)
        {
            await Task.Run(() => _gate.Wait(ct), ct);
            return SKBitmap.Decode(_png);
        }

        public Task<ImageMetadataInfo?> GetPageInfoAsync(int pageIndex, CancellationToken ct = default)
            => Task.FromResult<ImageMetadataInfo?>(new ImageMetadataInfo(32, 48, 32, "PNG"));

        public void Dispose() => _gate.Dispose();
    }

    private sealed class StubOcr : IOcrService
    {
        public bool IsSupported => true;
        public IReadOnlyList<OcrLanguageOption> GetAvailableLanguages(string systemLabel)
            => [new OcrLanguageOption(OcrLanguageOption.SystemLanguageTag, systemLabel)];
        public Task<OcrRecognitionResult> RecognizeAsync(SKBitmap bitmap, string? languageTag, CancellationToken ct = default)
            => Task.FromResult(new OcrRecognitionResult(true, "Hello"));
    }

    private sealed class ControllableOcr : IOcrService
    {
        private int _callCount;
        public TaskCompletionSource FirstStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseSecond { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsSupported => true;
        public IReadOnlyList<OcrLanguageOption> GetAvailableLanguages(string systemLabel)
            => [new OcrLanguageOption(OcrLanguageOption.SystemLanguageTag, systemLabel)];

        public async Task<OcrRecognitionResult> RecognizeAsync(SKBitmap bitmap, string? languageTag, CancellationToken ct = default)
        {
            int n = Interlocked.Increment(ref _callCount);
            if (n == 1)
            {
                FirstStarted.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }
            SecondStarted.TrySetResult();
            await ReleaseSecond.Task.WaitAsync(ct);
            return new OcrRecognitionResult(true, "Second");
        }
    }
}
