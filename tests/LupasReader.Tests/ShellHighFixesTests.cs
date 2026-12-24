using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Translation;
using LupasReader.ViewModels;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LupasReader.Tests;

public sealed class ShellHighFixesTests : IDisposable
{
    private readonly string _tempDir;

    public ShellHighFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_ShellHigh_{Guid.NewGuid():N}");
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
        catch
        {
            // Ignore transient locks on Windows.
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // SHELL-04 & SHELL-08: TabViewModel unsubscribes _loc & detaches Explorer
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void TabViewModel_Dispose_UnsubscribesLocalizationAndDetachesExplorer()
    {
        var loc = new LocalizationService();
        var tab = new TabViewModel(loc) { IsExplorerMode = true };
        var db = new AppDatabase(Path.Combine(_tempDir, "tab_dispose.db"));
        var libRepo = new LibraryRepository(db);
        var expRepo = new ExplorerRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var imgProc = new ImageProcessingService();
        var explorer = new ExplorerViewModel(expRepo, libRepo, settingsRepo, new ExplorerCoverService(imgProc), imgProc, settings, loc);

        tab.SetExplorer(explorer);
        Assert.Same(explorer, tab.Explorer);
        Assert.True(tab.IsExplorerMode);

        tab.Dispose();
        tab.Dispose(); // idempotent

        Assert.Null(tab.Explorer);
        Assert.False(tab.IsExplorerMode);

        // Changing language after Dispose must not mutate disposed tab title.
        string titleAfterDispose = tab.Title;
        loc.SetLanguage(loc.CurrentLanguage == "es" ? "en" : "es");
        Assert.Equal(titleAfterDispose, tab.Title);
    }

    // ═══════════════════════════════════════════════════════════════
    // SHELL-10 & SHELL-11: BatchExportViewModel suffix validation & IDisposable
    // ═══════════════════════════════════════════════════════════════

    [Theory]
    [InlineData("", true)]
    [InlineData("_export", true)]
    [InlineData(" (converted)", true)]
    [InlineData("../escape", false)]
    [InlineData("a/b", false)]
    [InlineData(@"a\b", false)]
    [InlineData("bad:name", false)]
    [InlineData("bad*name", false)]
    [InlineData("bad?name", false)]
    public void BatchExportViewModel_IsValidFileSuffix_RejectsTraversalAndInvalidChars(string suffix, bool expected)
    {
        Assert.Equal(expected, BatchExportViewModel.IsValidFileSuffix(suffix));
    }

    [Fact]
    public async Task BatchExportViewModel_AddFoldersAsyncAndDispose_WorkSafely()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "batch_high.db"));
        var presetRepo = new EffectPresetRepository(db);
        var loc = new LocalizationService();
        using var vm = new BatchExportViewModel(new CbzExportService(new ImageProcessingService()), new AppSettings(), loc, presetRepo);

        string folder = Path.Combine(_tempDir, "comics");
        Directory.CreateDirectory(folder);
        string cbz = Path.Combine(folder, "issue1.cbz");
        File.WriteAllBytes(cbz, [1, 2, 3]);

        await vm.AddFoldersAsync([folder], recursive: true);
        Assert.Single(vm.Items);
        Assert.Equal(cbz, vm.Items[0].SourcePath);

        // Reject invalid suffix cleanly without crashing.
        vm.OutputFolder = Path.Combine(_tempDir, "out");
        vm.FileSuffix = "../bad";
        await vm.RunConversionForTestAsync();
        Assert.NotEmpty(vm.OutputFolderError);

        vm.Dispose();
        vm.Dispose(); // idempotent
    }

    // ═══════════════════════════════════════════════════════════════
    // SHELL-13: TranslationWindowViewModel CTS race isolation & Dispose
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public async Task TranslationWindowViewModel_CancellingPreviousRun_DoesNotClobberNewRun()
    {
        var svc = new ControlledTranslationService();
        var loc = new LocalizationService();
        using var vm = new TranslationWindowViewModel(svc, loc);

        var dummyDesc = TranslationModelCatalog.Models[0];
        var dummyModel = new DiscoveredTranslationModel(dummyDesc, _tempDir, "enc.onnx", "dec.onnx", true);
        var inv = new TranslationModelInventory(_tempDir, [dummyModel], []);

        vm.StartTranslation("first", inv, dummyDesc.Id);
        await svc.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Start a second run, cancelling the first.
        vm.StartTranslation("second", inv, dummyDesc.Id);
        await svc.SecondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Resolve the second run cleanly; IsTranslating should end false with "SECOND".
        svc.CompleteSecond("SECOND");
        await WaitUntilAsync(() => !vm.IsTranslating && vm.TranslatedText == "SECOND");

        Assert.Equal("SECOND", vm.TranslatedText);
        Assert.False(vm.IsTranslating);
        Assert.Equal(loc["translation.done"], vm.StatusText);

        vm.Dispose();
        vm.Dispose(); // idempotent
    }

    // ═══════════════════════════════════════════════════════════════
    // SHELL-14: SaveAllOnShutdown is idempotent (runs once)
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void MainWindowViewModel_SaveAllOnShutdown_RunsOnce()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "shutdown_once.db"));
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var sessionRepo = new SessionRepository(db);
        var annRepo = new EbookAnnotationRepository(db);
        var presetRepo = new EffectPresetRepository(db);
        var expRepo = new ExplorerRepository(db);
        var scRepo = new ShortcutRepository(db);
        var log = new LogService(settings, settingsRepo);
        var loc = new LocalizationService();
        var imgProc = new ImageProcessingService();
        var shortcuts = new ShortcutService(scRepo);
        var coverSvc = new ExplorerCoverService(imgProc);
        var tts = new LupasReader.Services.Epub.NullTtsService();
        var dict = new LupasReader.Services.Epub.DictionaryService();
        var libVm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, log);
        var expVm = new ExplorerViewModel(expRepo, libRepo, settingsRepo, coverSvc, imgProc, settings, loc, log);
        var settingsVm = new SettingsViewModel(settingsRepo, db, thumbRepo, expRepo, log, loc, settings, dict);
        var helpVm = new HelpDialogViewModel(loc, db, shortcuts);
        var cbzExp = new CbzExportService(imgProc);
        var epubExp = new EpubExportService(imgProc, log);
        var pdfExp = new PdfExportService(imgProc);
        var exportVm = new ExportDialogViewModel(cbzExp, epubExp, pdfExp, settingsRepo, loc, settings);
        var batchVm = new BatchExportViewModel(cbzExp, settings, loc, presetRepo, log);

        using var mwvm = new MainWindowViewModel(
            settingsRepo, libRepo, db, thumbRepo, sessionRepo, annRepo, presetRepo,
            imgProc, log, tts, dict, loc, settings, libVm, expVm, settingsVm, helpVm, exportVm, batchVm, shortcuts);

        settings.ReaderBg = "sepia";
        mwvm.SaveAllOnShutdown();
        Assert.Equal("sepia", settingsRepo.Load().ReaderBg);

        // Mutate after first SaveAllOnShutdown; second call must be a no-op.
        settings.ReaderBg = "white";
        mwvm.SaveAllOnShutdown();
        Assert.Equal("sepia", settingsRepo.Load().ReaderBg);
    }

    // ═══════════════════════════════════════════════════════════════
    // SHELL-15: ShowDownloadFfmpegButton matches platform
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void AudioExportDialogViewModel_ShowDownloadFfmpegButton_MatchesWindows()
    {
        string mdPath = Path.Combine(_tempDir, "book.md");
        File.WriteAllText(mdPath, "# Ch 1\n\nHello world.");
        using var book = LupasReader.Services.Epub.MarkdownBookParser.Open(mdPath);
        var vm = new AudioExportDialogViewModel(
            book,
            new LupasReader.Services.Epub.NullTtsService(),
            new LocalizationService(),
            isWholeBook: false,
            currentChapterIndex: 0,
            voiceId: null,
            voiceDisplayName: "Default",
            rate: 0,
            volume: 100,
            pitch: 0,
            paragraphPauseMs: 400);

        Assert.Equal(OperatingSystem.IsWindows(), vm.ShowDownloadFfmpegButton);
    }

    [Fact]
    public async Task ShutdownAndDispose_PreservesSavedSessionTabs_AndRestoresOnNextLaunch()
    {
        string cbzPath = Path.Combine(_tempDir, "session_comic.cbz");
        using (var bmp = new SkiaSharp.SKBitmap(16, 16))
        {
            bmp.Erase(SkiaSharp.SKColors.CornflowerBlue);
            using var img = SkiaSharp.SKImage.FromBitmap(bmp);
            using var png = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
            using var fs = File.Create(cbzPath);
            using var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create);
            var entry = zip.CreateEntry("001.png");
            using var es = entry.Open();
            png.SaveTo(es);
        }

        string mdPath = Path.Combine(_tempDir, "session_book.md");
        File.WriteAllText(mdPath, "# Capítulo 1\n\nHola sesión.");

        var dbPath = Path.Combine(_tempDir, "session_restore.db");
        var db = new AppDatabase(dbPath);
        var sessionRepo = new SessionRepository(db);

        MainWindowViewModel BuildVm()
        {
            var settingsRepo = new SettingsRepository(db);
            var libRepo = new LibraryRepository(db);
            var thumbRepo = new ThumbnailCacheRepository(db);
            var annRepo = new EbookAnnotationRepository(db);
            var presetRepo = new EffectPresetRepository(db);
            var expRepo = new ExplorerRepository(db);
            var settings = settingsRepo.Load();
            var loc = new LocalizationService();
            loc.SetLanguage("es");
            var imgProc = new ImageProcessingService();
            var log = new LogService(settings, settingsRepo);
            var tts = new LupasReader.Services.Epub.NullTtsService();
            var dict = new LupasReader.Services.Epub.DictionaryService();
            var coverSvc = new ExplorerCoverService(imgProc);
            var shortcuts = new ShortcutService(new ShortcutRepository(db));
            var libVm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, log);
            var expVm = new ExplorerViewModel(expRepo, libRepo, settingsRepo, coverSvc, imgProc, settings, loc, log);
            var settingsVm = new SettingsViewModel(settingsRepo, db, thumbRepo, expRepo, log, loc, settings, dict);
            var helpVm = new HelpDialogViewModel(loc, db, shortcuts);
            var cbzExp = new CbzExportService(imgProc);
            var epubExp = new EpubExportService(imgProc, log);
            var pdfExp = new PdfExportService(imgProc);
            var exportVm = new ExportDialogViewModel(cbzExp, epubExp, pdfExp, settingsRepo, loc, settings);
            var batchVm = new BatchExportViewModel(cbzExp, settings, loc, presetRepo, log);

            return new MainWindowViewModel(
                settingsRepo, libRepo, db, thumbRepo, sessionRepo, annRepo, presetRepo,
                imgProc, log, tts, dict, loc, settings, libVm, expVm, settingsVm, helpVm, exportVm, batchVm, shortcuts);
        }

        var vm1 = BuildVm();
        await vm1.OpenComicAsync(cbzPath, openInNewTabIfReading: true);
        await vm1.OpenComicAsync(mdPath, openInNewTabIfReading: true);
        vm1.OpenExplorerTab();
        Assert.Equal(4, vm1.Tabs.Count);

        App.DisposeShutdownResources(services: null, vm1);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var saved = sessionRepo.GetTabs();
        Assert.Equal(4, saved.Count);
        Assert.Contains(saved, t => t.FilePath == "library://");
        Assert.Contains(saved, t => string.Equals(t.FilePath, cbzPath, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(saved, t => string.Equals(t.FilePath, mdPath, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(saved, t => t.FilePath.StartsWith("explorer://", StringComparison.OrdinalIgnoreCase));
        Assert.True(saved.Single(t => t.FilePath.StartsWith("explorer://", StringComparison.OrdinalIgnoreCase)).IsActive);

        using var vm2 = BuildVm();
        await vm2.InitializeSessionAsync(initialCliFile: null);
        Assert.Equal(4, vm2.Tabs.Count);
        Assert.True(vm2.ActiveTab?.IsExplorerMode);
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 4000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!predicate())
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
                throw new TimeoutException("Condition was not met in time.");
            await Task.Delay(15);
        }
    }

    private sealed class ControlledTranslationService : ITranslationService
    {
        public TaskCompletionSource FirstStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<string> _secondResult = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<string> TranslateAsync(
            TranslationRequest request,
            IProgress<TranslationProgress>? progress = null,
            CancellationToken ct = default)
        {
            if (request.Text == "first")
            {
                FirstStarted.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return "FIRST";
            }

            SecondStarted.TrySetResult();
            return await _secondResult.Task.WaitAsync(ct);
        }

        public void CompleteSecond(string result) => _secondResult.TrySetResult(result);
        public void UnloadCurrentModel() { }
        public void Dispose() { }
    }
}
