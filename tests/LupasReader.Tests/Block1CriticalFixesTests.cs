using System.IO.Compression;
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
/// Bloque 1 de críticos:
/// - COM-01: ReaderViewModel.Dispose no disposea ITtsService inyectado.
/// - COM-02: ComicEffectsPanel preserva rotación, ViewMode, WebtoonZoom, columnas y retardos.
/// - COM-03: Doble Página + Manga sin duplicar última página impar y chequeo panorámico en ambos lados.
/// - LIB-01: ExplorerViewModel.AddSelectedToLibraryAsync reanuda en el SynchronizationContext original.
/// - SHL-01: PersistSession + SaveAllOnShutdown sin race ni sobrescritura tras el cierre.
/// - DAT-18: BuildSessionSnapshot garantiza exactamente una pestaña IsActive.
/// </summary>
public sealed class Block1CriticalFixesTests : IDisposable
{
    private readonly string _tempDir;

    public Block1CriticalFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "lupas_block1_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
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

    private string CreateTinyCbz(string name, int pageCount = 1)
    {
        string path = Path.Combine(_tempDir, name);
        byte[] png;
        using (var bmp = new SKBitmap(16, 16))
        {
            bmp.Erase(SKColors.SteelBlue);
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 90);
            png = data.ToArray();
        }

        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        for (int i = 0; i < pageCount; i++)
        {
            var entry = zip.CreateEntry($"{i + 1:D3}.png");
            using var es = entry.Open();
            es.Write(png);
        }
        return path;
    }

    // ── COM-01 ──

    private sealed class CountingTtsService : ITtsService
    {
        public int DisposeCount { get; private set; }
        public int StopCount { get; private set; }
        public bool IsSupported => true;
        public event EventHandler? SpeakCompleted { add { } remove { } }
        public IReadOnlyList<TtsVoiceChoice> GetVoices() => [];
        public IReadOnlyList<TtsAudioOutputChoice> GetAudioOutputs() => [];
        public void Speak(string text, string? voiceName, int rate, int volume, int pitchPercent, string? audioOutputId = null) { }
        public void Pause() { }
        public void Resume() { }
        public void Stop() => StopCount++;
        public void Dispose() => DisposeCount++;
    }

    [Fact]
    public void ReaderViewModel_Dispose_DoesNotDisposeInjectedTtsService()
    {
        string cbzPath = CreateTinyCbz("com01.cbz");
        var db = new AppDatabase(Path.Combine(_tempDir, "com01.db"));
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var settings = new AppSettings();
        var loc = new LocalizationService();
        var imgProc = new ImageProcessingService();
        var sharedTts = new CountingTtsService();
        var source = ComicSourceFactory.Open(cbzPath);

        var vm = new ReaderViewModel(
            source, imgProc, libRepo, thumbRepo, settings, loc,
            ComicImageSettings.FromDefaults(settings), 0, () => { },
            ttsService: sharedTts);

        vm.Dispose();

        Assert.Equal(1, sharedTts.StopCount);
        Assert.Equal(0, sharedTts.DisposeCount);
    }

    // ── COM-02 ──

    [Fact]
    public void MergeEffectsPreservingReaderState_KeepsRotationViewModeZoomAndDelays()
    {
        var current = new ComicImageSettings
        {
            Brightness = 100,
            Rotation = 90,
            PageRotations = new Dictionary<int, int> { [2] = 180 },
            ThumbColumns = 4,
            WebtoonZoom = 1.5,
            GuidedViewTtsBlockDelayMs = 1200,
            GuidedViewAdvanceDelayMs = 2400,
            ViewMode = ViewMode.Double,
            ReaderBg = "black"
        };

        var fromEffectsPanel = new ComicImageSettings
        {
            Brightness = 135,
            Contrast = 120,
            AutoLevels = true,
            Rotation = 0,
            PageRotations = null,
            ThumbColumns = null,
            WebtoonZoom = null,
            GuidedViewTtsBlockDelayMs = 700,
            GuidedViewAdvanceDelayMs = 1500,
            ViewMode = null,
            ReaderBg = "cream"
        };

        var merged = ReaderViewModel.MergeEffectsPreservingReaderState(current, fromEffectsPanel);

        // Efectos nuevos aplicados
        Assert.Equal(135, merged.Brightness);
        Assert.Equal(120, merged.Contrast);
        Assert.True(merged.AutoLevels);
        Assert.Equal("cream", merged.ReaderBg);

        // Estado del lector preservado
        Assert.Equal(90, merged.Rotation);
        Assert.NotNull(merged.PageRotations);
        Assert.Equal(180, merged.PageRotations![2]);
        Assert.Equal(4, merged.ThumbColumns);
        Assert.Equal(1.5, merged.WebtoonZoom);
        Assert.Equal(1200, merged.GuidedViewTtsBlockDelayMs);
        Assert.Equal(2400, merged.GuidedViewAdvanceDelayMs);
        Assert.Equal(ViewMode.Double, merged.ViewMode);

        // El diccionario debe ser una copia independiente
        merged.PageRotations[2] = 270;
        Assert.Equal(180, current.PageRotations[2]);
    }

    // ── COM-03 ──

    [Fact]
    public void ComputeDoublePageIndices_MangaLastOddPage_DoesNotDuplicate()
    {
        // 5 páginas (índices 0..4), sin offset de portada: última página impar es idx=4.
        var (left, right) = ReaderViewModel.ComputeDoublePageIndices(
            idx: 4, totalPages: 5, mangaMode: true, doubleCoverOffset: false, _ => false);

        Assert.Equal(4, left);
        Assert.Equal(-1, right);
    }

    [Fact]
    public void ComputeDoublePageIndices_MangaChecksPanoramicOnBothSides()
    {
        // En Manga con coverOffset=false, idx=0 empareja (left=1, right=0).
        // Si leftIdx=1 es panorámica, debe mostrar únicamente idx=0.
        var (left, right) = ReaderViewModel.ComputeDoublePageIndices(
            idx: 0, totalPages: 4, mangaMode: true, doubleCoverOffset: false, i => i == 1);

        Assert.Equal(0, left);
        Assert.Equal(-1, right);
    }

    // ── LIB-01 ──

    private sealed class RecordingSyncContext : SynchronizationContext
    {
        public int PostCount { get; private set; }

        public override void Post(SendOrPostCallback d, object? state)
        {
            PostCount++;
            base.Post(s =>
            {
                var prev = Current;
                SetSynchronizationContext(this);
                try { d(s); }
                finally { SetSynchronizationContext(prev); }
            }, state);
        }
    }

    [Fact]
    public async Task ExplorerViewModel_AddSelectedToLibrary_ResumesOnOriginalSyncContext()
    {
        string cbzPath = CreateTinyCbz("lib01.cbz");
        var db = new AppDatabase(Path.Combine(_tempDir, "lib01.db"));
        var expRepo = new ExplorerRepository(db);
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        var imgProc = new ImageProcessingService();
        var coverSvc = new ExplorerCoverService(imgProc);
        var log = new LogService(settings, settingsRepo);

        using var expVm = new ExplorerViewModel(expRepo, libRepo, settingsRepo, coverSvc, imgProc, settings, loc, log);
        var fi = new FileInfo(cbzPath);
        var item = new ExplorerFileItemViewModel(
            cbzPath, _tempDir, fi.Name, fi.Length, fi.LastWriteTimeUtc,
            ExplorerFileKind.Comic, isInLibrary: false, readingProgressPercent: 0)
        {
            IsSelected = true
        };
        expVm.Files.Add(item);

        bool libraryChangedOnSyncCtx = false;
        var syncCtx = new RecordingSyncContext();
        expVm.LibraryChanged += () => libraryChangedOnSyncCtx = SynchronizationContext.Current == syncCtx;

        var prevCtx = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(syncCtx);
        try
        {
            await expVm.AddSelectedToLibraryAsync();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(prevCtx);
        }

        Assert.True(item.IsInLibrary);
        Assert.True(syncCtx.PostCount > 0);
        Assert.True(libraryChangedOnSyncCtx);
    }

    // ── SHL-01 + DAT-18 ──

    [Fact]
    public async Task MainWindowViewModel_PersistSessionAndShutdown_PreservesFinalSnapshotAndSingleActiveTab()
    {
        string cbz1 = CreateTinyCbz("shl01_a.cbz");
        string cbz2 = CreateTinyCbz("shl01_b.cbz");

        var db = new AppDatabase(Path.Combine(_tempDir, "shl01.db"));
        var sessionRepo = new SessionRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var annRepo = new EbookAnnotationRepository(db);
        var presetRepo = new EffectPresetRepository(db);
        var expRepo = new ExplorerRepository(db);
        var scRepo = new ShortcutRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        var imgProc = new ImageProcessingService();
        var log = new LogService(settings, settingsRepo);
        var tts = new NullTtsService();
        var dict = new DictionaryService();
        var coverSvc = new ExplorerCoverService(imgProc);
        var shortcuts = new ShortcutService(scRepo);
        var libVm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, log);
        var expVm = new ExplorerViewModel(expRepo, libRepo, settingsRepo, coverSvc, imgProc, settings, loc, log);
        var settingsVm = new SettingsViewModel(settingsRepo, db, thumbRepo, expRepo, log, loc, settings, dict);
        var helpVm = new HelpDialogViewModel(loc, db, shortcuts);
        var exportVm = new ExportDialogViewModel(new CbzExportService(imgProc), new EpubExportService(imgProc, log), new PdfExportService(imgProc), settingsRepo, loc, settings);
        var batchVm = new BatchExportViewModel(new CbzExportService(imgProc), settings, loc, presetRepo, log);

        using var vm = new MainWindowViewModel(
            settingsRepo, libRepo, db, thumbRepo, sessionRepo, annRepo, presetRepo,
            imgProc, log, tts, dict, loc, settings, libVm, expVm, settingsVm, helpVm, exportVm, batchVm, shortcuts);

        await vm.OpenComicAsync(cbz1, openInNewTabIfReading: true);
        await vm.OpenComicAsync(cbz2, openInNewTabIfReading: true);

        // Disparar múltiples guardados en background seguidos inmediatamente de cierre.
        for (int i = 0; i < 10; i++)
            vm.PersistSession();

        vm.SaveAllOnShutdown();

        // Esperar ligeramente por si quedase algún worker rezagado intentando sobrescribir.
        await Task.Delay(150);

        var saved = sessionRepo.GetTabs();
        Assert.Equal(3, saved.Count); // library:// + 2 cómics
        Assert.Single(saved, t => t.IsActive); // DAT-18: exactamente una activa
        Assert.Contains(saved, t => t.IsActive && string.Equals(t.FilePath, cbz2, StringComparison.OrdinalIgnoreCase));
    }
}
