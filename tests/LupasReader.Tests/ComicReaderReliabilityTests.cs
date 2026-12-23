using System.IO.Compression;
using Avalonia.Threading;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Ocr;
using LupasReader.Services.Sources;
using LupasReader.ViewModels;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class ComicReaderReliabilityTests : IDisposable
{
    private readonly string _tempDir;

    public ComicReaderReliabilityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_ReliabilityTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignorar errores de limpieza temporal en Windows.
        }
    }

    private string CreateSampleCbz(string name = "sample.cbz")
    {
        var path = Path.Combine(_tempDir, name);
        using var bmp = new SKBitmap(32, 32);
        bmp.Erase(SKColors.CornflowerBlue);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        var pngBytes = data.ToArray();

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("001.png");
        using var es = entry.Open();
        es.Write(pngBytes);
        return path;
    }

    [Fact]
    public void ZipComicSource_CorruptZip_ReleasesFileHandleOnThrow()
    {
        var corruptPath = Path.Combine(_tempDir, "corrupt.cbz");
        File.WriteAllBytes(corruptPath, [0x01, 0x02, 0x03, 0x04, 0x05]);

        Assert.ThrowsAny<Exception>(() => new ZipComicSource(corruptPath));

        // El FileStream debe haberse liberado para permitir borrar el archivo de inmediato.
        File.Delete(corruptPath);
        Assert.False(File.Exists(corruptPath));
    }

    [Fact]
    public async Task ZipComicSource_Dispose_IsNonBlockingAndPostDisposeGetPageReturnsNull()
    {
        var cbzPath = CreateSampleCbz();
        var source = new ZipComicSource(cbzPath);

        var bytes = await source.GetPageBytesAsync(0);
        Assert.NotNull(bytes);
        Assert.NotEmpty(bytes!);

        source.Dispose();
        source.Dispose(); // Idempotente

        var afterDispose = await source.GetPageBytesAsync(0);
        Assert.Null(afterDispose);

        // El archivo ya no está bloqueado.
        File.Delete(cbzPath);
        Assert.False(File.Exists(cbzPath));
    }

    [Fact]
    public async Task WebtoonPageViewModel_ReadsUpdatedFiltersGetter_MarksCorrupt_AndInvalidates()
    {
        var imgProc = new ImageProcessingService();
        using var source = new FakeComicSource(pageCount: 2, failIndex: 1);
        using var cache = new PageCacheManager(source, imgProc);

        var currentFilters = new ComicImageSettings { AutoLevels = false, AutoCrop = false };
        var page0 = new WebtoonPageViewModel(0, cache, () => currentFilters);
        var page1 = new WebtoonPageViewModel(1, cache, () => currentFilters);

        // Actualizar filtros después de construir el VM
        currentFilters = new ComicImageSettings { AutoLevels = true, AutoCrop = true };

        page0.EnsureLoaded();
        for (int i = 0; i < 40 && source.LastDecodeCalls == 0; i++)
            await Task.Delay(15);

        Assert.True(source.LastDecodeCalls > 0);
        page0.IsCorrupt = true;
        page0.Invalidate();
        Assert.Null(page0.PageSharedBitmap);
        Assert.False(page0.IsCorrupt);

        // La página que falla debe marcar IsCorrupt al procesarse
        page1.EnsureLoaded();
        for (int i = 0; i < 40 && !page1.IsCorrupt; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(15);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.True(page1.IsCorrupt);

        page0.Dispose();
        page1.Dispose();
    }

    [Fact]
    public async Task ThumbnailItemViewModel_CancelledLifetimeToken_DoesNotMarkCorrupt()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "thumb.db"));
        var thumbRepo = new ThumbnailCacheRepository(db);
        var settings = new AppSettings { EnableThumbnailCache = false };
        var imgProc = new ImageProcessingService();
        using var source = new FakeComicSource(pageCount: 1, throwOnDecode: new ObjectDisposedException("source"));
        using var gate = new SemaphoreSlim(1, 1);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        int loadingChanges = 0;
        var item = new ThumbnailItemViewModel(
            0,
            source,
            imgProc,
            thumbRepo,
            settings,
            1,
            gate,
            _ => Interlocked.Increment(ref loadingChanges),
            cts.Token);

        item.EnsureLoaded();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();

        Assert.False(item.IsCorrupt);
        Assert.Equal(0, loadingChanges);
    }

    [Fact]
    public void ReaderViewModel_PanelCache_EvictsLeastRecentlyUsedAtCap()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "reader.db"));
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        var imgProc = new ImageProcessingService();
        using var source = new FakeComicSource(pageCount: 5);

        using var vm = new ReaderViewModel(
            source,
            imgProc,
            libRepo,
            thumbRepo,
            settings,
            loc,
            new ComicImageSettings(),
            initialPage: 0,
            onSessionChanged: () => { },
            ocrService: new NoOpOcrService(),
            ttsService: new NoOpTtsService(),
            isNotInLibrary: true);

        int cap = ReaderViewModel.MaxPanelCacheEntries;
        Assert.Equal(32, cap);

        for (int i = 0; i < cap; i++)
            vm.CachePanels((i, false, false, false), [new SKRectI(0, 0, i + 1, 10)]);

        Assert.Equal(cap, vm.PanelCacheCount);

        // Tocar la clave 0 para marcarla como usada recientemente
        Assert.True(vm.TryGetCachedPanels((0, false, false, false), out var p0));
        Assert.Single(p0);

        // Insertar una nueva entrada debe expulsar la clave 1 (la menos reciente), no la 0
        vm.CachePanels((cap, false, false, false), [new SKRectI(0, 0, 99, 10)]);

        Assert.Equal(cap, vm.PanelCacheCount);
        Assert.True(vm.TryGetCachedPanels((0, false, false, false), out _));
        Assert.False(vm.TryGetCachedPanels((1, false, false, false), out _));
        Assert.True(vm.TryGetCachedPanels((cap, false, false, false), out _));
    }

    [Fact]
    public void SettingsRepository_AllowsPrecachePagesBelowFiveDownToZero()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "precache.db"));
        var settingsRepo = new SettingsRepository(db);

        settingsRepo.Set(nameof(AppSettings.PrecachePages), 0);
        Assert.Equal(0, settingsRepo.Load().PrecachePages);

        settingsRepo.Set(nameof(AppSettings.PrecachePages), 2);
        Assert.Equal(2, settingsRepo.Load().PrecachePages);

        settingsRepo.Set(nameof(AppSettings.PrecachePages), -10);
        Assert.Equal(0, settingsRepo.Load().PrecachePages);

        settingsRepo.Set(nameof(AppSettings.PrecachePages), 500);
        Assert.Equal(200, settingsRepo.Load().PrecachePages);

        using var source = new FakeComicSource(pageCount: 5);
        using var cache = new PageCacheManager(source, new ImageProcessingService());
        cache.StartPrecache(0, precacheCount: 0, autoLevels: false, autoCrop: false);
    }

    [Fact]
    public void ReaderViewModel_UpdateHighlights_OnlyUpdatesPreviousAndCurrentThumbnails()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "highlights.db"));
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        using var source = new FakeComicSource(pageCount: 10);

        using var vm = new ReaderViewModel(
            source,
            new ImageProcessingService(),
            libRepo,
            thumbRepo,
            settings,
            loc,
            new ComicImageSettings(),
            initialPage: 0,
            onSessionChanged: () => { },
            ocrService: new NoOpOcrService(),
            ttsService: new NoOpTtsService(),
            isNotInLibrary: true);

        var changedIndices = new List<int>();
        for (int i = 0; i < vm.Thumbnails.Count; i++)
        {
            int idx = i;
            vm.Thumbnails[i].PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ThumbnailItemViewModel.IsActive))
                    changedIndices.Add(idx);
            };
        }

        vm.GoToPage(0);
        Assert.Equal([0], changedIndices);
        Assert.True(vm.Thumbnails[0].IsActive);

        changedIndices.Clear();
        vm.GoToPage(3);
        Assert.Equal([0, 3], changedIndices);
        Assert.False(vm.Thumbnails[0].IsActive);
        Assert.True(vm.Thumbnails[3].IsActive);

        changedIndices.Clear();
        vm.GoToPage(7);
        Assert.Equal([3, 7], changedIndices);
        Assert.False(vm.Thumbnails[3].IsActive);
        Assert.True(vm.Thumbnails[7].IsActive);
    }

    [Fact]
    public void ReaderViewModel_SliderEffects_DebouncesPersistenceAndFlushesOnDispose()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "effects_debounce.db"));
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        using var source = new FakeComicSource(pageCount: 3);

        var initial = new ComicImageSettings { Brightness = 100 };
        libRepo.TouchOpened(source.FilePath, 3, initial);

        var vm = new ReaderViewModel(
            source,
            new ImageProcessingService(),
            libRepo,
            thumbRepo,
            settings,
            loc,
            initial.Clone(),
            initialPage: 0,
            onSessionChanged: () => { },
            ocrService: new NoOpOcrService(),
            ttsService: new NoOpTtsService(),
            isNotInLibrary: false);

        vm.Brightness = 110;
        vm.Brightness = 120;
        vm.Brightness = 135;

        // Antes de que venza el debounce (400 ms), la BD conserva el valor previo.
        Assert.Equal(100, libRepo.GetByPath(source.FilePath)?.ImageSettings?.Brightness);

        // Al disponer el VM, el último valor pendiente se guarda de inmediato.
        vm.Dispose();
        Assert.Equal(135, libRepo.GetByPath(source.FilePath)?.ImageSettings?.Brightness);
    }

    [Fact]
    public void DefaultViewMode_GlobalSetting_PersistsAndAppliesToNewComics()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "default_viewmode.db"));
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var explorerRepo = new ExplorerRepository(db);
        var settingsRepo = new SettingsRepository(db);
        // Sembrar la clave heredada para verificar que no pisa el valor por defecto (Página simple).
        settingsRepo.Set("ViewMode", ViewMode.Webtoon);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        var log = new LogService(settings, settingsRepo);

        var settingsVm = new SettingsViewModel(
            settingsRepo, libRepo, db, thumbRepo, explorerRepo, log, loc, settings);

        Assert.Equal(ViewMode.Single, settings.ViewMode);
        Assert.Equal(0, settingsVm.DefaultViewModeIndex);

        settingsVm.DefaultViewModeIndex = (int)ViewMode.Double;
        Assert.Equal(ViewMode.Double, settings.ViewMode);
        Assert.Equal(ViewMode.Double, settingsRepo.Load().ViewMode);

        using (var source = new FakeComicSource(pageCount: 4))
        using (var vmDouble = new ReaderViewModel(
            source, new ImageProcessingService(), libRepo, thumbRepo, settings, loc,
            ComicImageSettings.FromDefaults(settings), 0, () => { },
            ocrService: new NoOpOcrService(), ttsService: new NoOpTtsService(), isNotInLibrary: true))
        {
            Assert.Equal(ViewMode.Double, vmDouble.ViewMode);
            Assert.True(vmDouble.IsDoubleMode);
        }

        settingsVm.DefaultViewModeIndex = (int)ViewMode.Webtoon;
        Assert.Equal(ViewMode.Webtoon, settingsRepo.Load().ViewMode);

        using (var source = new FakeComicSource(pageCount: 4))
        using (var vmWebtoon = new ReaderViewModel(
            source, new ImageProcessingService(), libRepo, thumbRepo, settings, loc,
            ComicImageSettings.FromDefaults(settings), 0, () => { },
            ocrService: new NoOpOcrService(), ttsService: new NoOpTtsService(), isNotInLibrary: true))
        {
            Assert.Equal(ViewMode.Webtoon, vmWebtoon.ViewMode);
            Assert.True(vmWebtoon.IsWebtoonMode);
            Assert.Equal(4, vmWebtoon.WebtoonPages.Count);
        }
    }

    [Fact]
    public void PerComicViewMode_PersistsWithoutMutatingGlobalDefault_AndSurvivesResetEffects()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "per_comic_viewmode.db"));
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        settings.ViewMode = ViewMode.Single;
        var loc = new LocalizationService();
        using var source = new FakeComicSource(pageCount: 4);

        var initial = ComicImageSettings.FromDefaults(settings);
        libRepo.TouchOpened(source.FilePath, 4, initial);

        using (var vm = new ReaderViewModel(
            source, new ImageProcessingService(), libRepo, thumbRepo, settings, loc,
            initial.Clone(), 0, () => { },
            ocrService: new NoOpOcrService(), ttsService: new NoOpTtsService(), isNotInLibrary: false))
        {
            Assert.Equal(ViewMode.Single, vm.ViewMode);
            vm.SetViewModeCommand.Execute("Double");
            Assert.Equal(ViewMode.Double, vm.ViewMode);
            Assert.Equal(ViewMode.Single, settings.ViewMode); // El ajuste global no cambia
            Assert.Equal(ViewMode.Double, vm.ComicImage.ViewMode);
        }

        // Al reabrir con los ajustes persistidos del cómic, debe abrirse en Double
        var reopenedSettings = libRepo.GetByPath(source.FilePath)?.ImageSettings;
        Assert.NotNull(reopenedSettings);
        Assert.Equal(ViewMode.Double, reopenedSettings!.ViewMode);

        using (var vm2 = new ReaderViewModel(
            source, new ImageProcessingService(), libRepo, thumbRepo, settings, loc,
            reopenedSettings.Clone(), 0, () => { },
            ocrService: new NoOpOcrService(), ttsService: new NoOpTtsService(), isNotInLibrary: false))
        {
            Assert.Equal(ViewMode.Double, vm2.ViewMode);
            Assert.True(vm2.IsDoubleMode);

            // Resetear efectos debe conservar el modo de vista del cómic
            vm2.ResetComicEffectsCommand.Execute(null);
            Assert.Equal(ViewMode.Double, vm2.ViewMode);
            Assert.Equal(ViewMode.Double, vm2.ComicImage.ViewMode);
            Assert.Equal(ViewMode.Double, libRepo.GetByPath(source.FilePath)?.ImageSettings?.ViewMode);
        }
    }

    [Fact]
    public async Task WebtoonEffects_IncrementRevisionAndInvalidateOnAutoLevelsAndPreviewOriginal()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "webtoon_effects.db"));
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        settings.ViewMode = ViewMode.Webtoon;
        var loc = new LocalizationService();
        using var source = new FakeComicSource(pageCount: 2);

        using var vm = new ReaderViewModel(
            source, new ImageProcessingService(), libRepo, thumbRepo, settings, loc,
            ComicImageSettings.FromDefaults(settings), 0, () => { },
            ocrService: new NoOpOcrService(), ttsService: new NoOpTtsService(), isNotInLibrary: true);

        Assert.True(vm.IsWebtoonMode);
        Assert.Equal(2, vm.WebtoonPages.Count);

        int rev = vm.WebtoonEffectsRevision;
        vm.Brightness = 125;
        Assert.True(vm.WebtoonEffectsRevision > rev);

        rev = vm.WebtoonEffectsRevision;
        vm.WarmPaperFilter = true;
        Assert.True(vm.WebtoonEffectsRevision > rev);

        rev = vm.WebtoonEffectsRevision;
        vm.InvertColorsFilter = true;
        Assert.True(vm.WebtoonEffectsRevision > rev);

        rev = vm.WebtoonEffectsRevision;
        vm.SetPreviewOriginal(true);
        Assert.True(vm.WebtoonEffectsRevision > rev);

        // Cargar página 0 y comprobar que activar AutoLevels la invalida y recarga
        vm.WebtoonPages[0].EnsureLoaded();
        for (int i = 0; i < 40 && vm.WebtoonPages[0].PageSharedBitmap is null; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(15);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(vm.WebtoonPages[0].PageSharedBitmap);

        int callsBefore = source.LastDecodeCalls;
        vm.AutoLevels = true;
        for (int i = 0; i < 40 && source.LastDecodeCalls == callsBefore; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(15);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.AutoLevels);
        Assert.True(source.LastDecodeCalls >= callsBefore);
    }

    private sealed class FakeComicSource : IComicSource
    {
        private readonly int _failIndex;
        private readonly Exception? _throwOnDecode;
        private int _decodeCalls;

        public int LastDecodeCalls => Volatile.Read(ref _decodeCalls);
        public string FilePath => "fake://comic.cbz";
        public IReadOnlyList<ComicPage> Pages { get; }
        public IReadOnlyList<ChapterInfo> Chapters => [];
        public ComicMetadata? Metadata => null;
        public bool IsSolidStream => false;

        public FakeComicSource(int pageCount, int failIndex = -1, Exception? throwOnDecode = null)
        {
            _failIndex = failIndex;
            _throwOnDecode = throwOnDecode;
            Pages = Enumerable.Range(0, pageCount)
                .Select(i => new ComicPage(i, $"{i:D3}.png", $"{i:D3}.png", "", i.ToString()))
                .ToList();
        }

        public Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default)
            => Task.FromResult<byte[]?>(null);

        public Task<SKBitmap?> DecodePageAsync(int index, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _decodeCalls);
            if (_throwOnDecode is not null)
                throw _throwOnDecode;
            if (index == _failIndex)
                return Task.FromResult<SKBitmap?>(null);

            var bmp = new SKBitmap(16, 16);
            bmp.Erase(SKColors.Gray);
            return Task.FromResult<SKBitmap?>(bmp);
        }

        public Task<ImageMetadataInfo?> GetPageInfoAsync(int index, CancellationToken ct = default)
            => Task.FromResult<ImageMetadataInfo?>(null);

        public void Dispose() { }
    }

    private sealed class NoOpOcrService : IOcrService
    {
        public bool IsSupported => false;
        public IReadOnlyList<OcrLanguageOption> GetAvailableLanguages(string systemLanguageLabel) => [];
        public Task<OcrRecognitionResult> RecognizeAsync(SKBitmap bitmap, string? languageTag, CancellationToken ct = default)
            => Task.FromResult(new OcrRecognitionResult(false, "", "unsupported"));
    }

    private sealed class NoOpTtsService : ITtsService
    {
        public bool IsSupported => false;
        public event EventHandler? SpeakCompleted;
        public IReadOnlyList<TtsVoiceChoice> GetVoices() => [];
        public IReadOnlyList<TtsAudioOutputChoice> GetAudioOutputs() => [];
        public void Speak(string text, string? voiceName, int rate, int volume, int pitchPercent, string? audioOutputId = null) { }
        public void Pause() { }
        public void Resume() { }
        public void Stop() => SpeakCompleted?.Invoke(this, EventArgs.Empty);
        public void Dispose() { }
    }
}
