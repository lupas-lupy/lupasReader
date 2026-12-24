using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Sources;
using LupasReader.ViewModels;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class ShellAndExplorerCriticalFixesTests : IDisposable
{
    private readonly string _tempDir;

    public ShellAndExplorerCriticalFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LupasReader_ShellExpFixes_" + Guid.NewGuid().ToString("N"));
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
            // Best-effort cleanup on Windows SQLite handles.
        }
    }

    // ------------------------------------------------------------------
    // SHELL-01: ExportDialogViewModel cancellation while IsExporting
    // ------------------------------------------------------------------

    [Fact]
    public async Task ExportDialogViewModel_CancelOrClose_WhileExporting_CancelsAndResetsState()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "export_cancel.db"));
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var imgProc = new ImageProcessingService();
        var vm = new ExportDialogViewModel(
            new CbzExportService(imgProc),
            new EpubExportService(imgProc),
            new PdfExportService(imgProc),
            settingsRepo,
            loc,
            settings);

        string outPath = Path.Combine(_tempDir, "cancelled.cbz");
        vm.RequestSaveFilePathAsync = (_, _) => Task.FromResult<string?>(outPath);

        using var entered = new ManualResetEventSlim(false);
        var source = new BlockingComicSource(entered, pageCount: 2);
        vm.OpenForComic(source, "Test", new ComicImageSettings());

        Task exportTask = vm.StartExportCommand.ExecuteAsync(null);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(vm.IsExporting);

        vm.CancelOrCloseCommand.Execute(null);
        await exportTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(vm.IsExporting);
        Assert.Equal(0, vm.ProgressPercent);
        Assert.Equal(loc["err.exportCancelled"], vm.StatusMessage);
    }

    // ------------------------------------------------------------------
    // SHELL-02: MainWindowViewModel.CloseTab clears pending continue ref
    // ------------------------------------------------------------------

    [Fact]
    public void MainWindowViewModel_CloseTab_ClearsPendingContinueReaderAndDialog()
    {
        var (mwvm, libRepo, loc, imgProc, settingsRepo, settings, annotationRepo, db) = CreateMainWindowHarness("mw_continue.db");
        string cbzPath = CreateSampleCbz(Path.Combine(_tempDir, "cont.cbz"), 5);
        using var src = ComicSourceFactory.Open(cbzPath);
        var tab = mwvm.ActiveTab!;
        var reader = new ReaderViewModel(
            src,
            imgProc,
            libRepo,
            new ThumbnailCacheRepository(db),
            settings,
            loc,
            new ComicImageSettings(),
            initialPage: 0,
            onSessionChanged: () => { },
            annotationRepo: annotationRepo,
            settingsRepo: settingsRepo);
        tab.SetReader(reader);

        // Simulate open continue dialog referencing this tab's reader.
        typeof(MainWindowViewModel)
            .GetField("_pendingContinueReader", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(mwvm, reader);
        mwvm.IsContinueDialogOpen = true;

        mwvm.CloseTab(tab);

        Assert.False(mwvm.IsContinueDialogOpen);
        var pending = typeof(MainWindowViewModel)
            .GetField("_pendingContinueReader", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(mwvm);
        Assert.Null(pending);

        // Invoking ContinueFromSavedCommand afterwards must be a safe no-op.
        mwvm.ContinueFromSavedCommand.Execute(null);
    }

    // ------------------------------------------------------------------
    // SHELL-03: BatchExportViewModel samePath skip + atomic replace
    // ------------------------------------------------------------------

    [Fact]
    public async Task BatchExportViewModel_SamePath_RespectsSkipExisting_AndOverwritesSafely()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "batch.db"));
        var presetRepo = new EffectPresetRepository(db);
        var settings = new AppSettings { ExportFormat = "png", ExportQuality = 90, ExportScaleMode = "original", ExportThreads = 1 };
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var vm = new BatchExportViewModel(new CbzExportService(new ImageProcessingService()), settings, loc, presetRepo);

        string comicDir = Path.Combine(_tempDir, "batch_comics");
        Directory.CreateDirectory(comicDir);
        string comicPath = CreateSampleCbz(Path.Combine(comicDir, "issue.cbz"), 2);
        byte[] originalBytes = File.ReadAllBytes(comicPath);

        // 1) Skip existing (ExistingFileModeIndex == 0) with samePath (empty suffix, same folder)
        vm.Open();
        vm.OutputFolder = comicDir;
        vm.FileSuffix = "";
        vm.KeepFolderStructure = false;
        vm.ExistingFileModeIndex = 0; // skip
        vm.AddFiles([comicPath]);

        await vm.RunConversionForTestAsync();

        Assert.Equal(originalBytes, File.ReadAllBytes(comicPath));
        Assert.Contains(loc["batch.skipped"], vm.ProgressLogText);

        // 2) Overwrite (ExistingFileModeIndex == 1) with samePath
        vm.Items.Clear();
        vm.ExistingFileModeIndex = 1; // overwrite
        vm.AddFiles([comicPath]);

        await vm.RunConversionForTestAsync();

        Assert.True(File.Exists(comicPath));
        Assert.Contains(loc["batch.done"], vm.ProgressLogText);
        using (var reopened = ComicSourceFactory.Open(comicPath))
        {
            Assert.Equal(2, reopened.Pages.Count);
        }
    }

    [Fact]
    public void BatchExportViewModel_CommitConvertedFile_SamePathLocked_PreservesOriginal()
    {
        string origPath = Path.Combine(_tempDir, "locked.cbz");
        string tempPath = Path.Combine(_tempDir, "locked.tmp.cbz");
        File.WriteAllText(origPath, "ORIGINAL_DATA");
        File.WriteAllText(tempPath, "NEW_DATA");

        using (var lockStream = new FileStream(origPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var ex = Record.Exception(() =>
                BatchExportViewModel.CommitConvertedFile(tempPath, origPath, origPath, samePath: true, deleteOriginal: false));
            Assert.NotNull(ex);
            Assert.True(ex is IOException or UnauthorizedAccessException, $"Unexpected exception: {ex.GetType().Name}");
        }

        // Original file MUST still exist untouched.
        Assert.True(File.Exists(origPath));
        Assert.Equal("ORIGINAL_DATA", File.ReadAllText(origPath));
    }

    private (MainWindowViewModel Mwvm, LibraryRepository LibRepo, LocalizationService Loc, ImageProcessingService ImgProc, SettingsRepository SettingsRepo, AppSettings Settings, EbookAnnotationRepository AnnRepo, AppDatabase Db)
        CreateMainWindowHarness(string dbName)
    {
        var db = new AppDatabase(Path.Combine(_tempDir, dbName));
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var sessionRepo = new SessionRepository(db);
        var annRepo = new EbookAnnotationRepository(db);
        var presetRepo = new EffectPresetRepository(db);
        var explorerRepo = new ExplorerRepository(db);
        var shortcutRepo = new ShortcutRepository(db);
        var imgProc = new ImageProcessingService();
        var log = new LogService(settings, settingsRepo);
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var shortcuts = new ShortcutService(shortcutRepo);
        var coverSvc = new ExplorerCoverService(imgProc);
        var tts = new NullTtsService();
        var dict = new DictionaryService();
        var cbzExp = new CbzExportService(imgProc);
        var epubExp = new EpubExportService(imgProc);
        var pdfExp = new PdfExportService(imgProc);

        var libVm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, log);
        var expVm = new ExplorerViewModel(explorerRepo, libRepo, settingsRepo, coverSvc, imgProc, settings, loc, log);
        var settingsVm = new SettingsViewModel(settingsRepo, db, thumbRepo, explorerRepo, log, loc, settings, dict);
        var helpVm = new HelpDialogViewModel(loc, db, shortcuts);
        var exportVm = new ExportDialogViewModel(cbzExp, epubExp, pdfExp, settingsRepo, loc, settings);
        var batchVm = new BatchExportViewModel(cbzExp, settings, loc, presetRepo);

        var mwvm = new MainWindowViewModel(
            settingsRepo, libRepo, db, thumbRepo, sessionRepo, annRepo, presetRepo,
            imgProc, log, tts, dict, loc, settings, libVm, expVm, settingsVm, helpVm, exportVm, batchVm, shortcuts);

        return (mwvm, libRepo, loc, imgProc, settingsRepo, settings, annRepo, db);
    }

    private static string CreateSampleCbz(string path, int pageCount)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var bmp = new SKBitmap(16, 24);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.SteelBlue);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        byte[] png = data.ToArray();

        for (int i = 0; i < pageCount; i++)
        {
            var entry = zip.CreateEntry($"p{i + 1:000}.png");
            using var s = entry.Open();
            s.Write(png);
        }

        return path;
    }

    private sealed class BlockingComicSource : IComicSource
    {
        private readonly ManualResetEventSlim _entered;

        public BlockingComicSource(ManualResetEventSlim entered, int pageCount)
        {
            _entered = entered;
            var list = new List<ComicPage>(pageCount);
            for (int i = 0; i < pageCount; i++)
                list.Add(new ComicPage(i, $"p{i + 1:000}.png", $"p{i + 1:000}.png", "", $"p{i + 1:000}.png"));
            Pages = list;
            Chapters = [];
        }

        public string FilePath => "blocking.cbz";
        public IReadOnlyList<ComicPage> Pages { get; }
        public IReadOnlyList<ChapterInfo> Chapters { get; }
        public ComicMetadata? Metadata => null;
        public bool IsSolidStream => false;

        public async Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default)
        {
            _entered.Set();
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        }

        public Task<SKBitmap?> DecodePageAsync(int index, CancellationToken ct = default) => Task.FromResult<SKBitmap?>(null);
        public Task<ImageMetadataInfo?> GetPageInfoAsync(int index, CancellationToken ct = default) => Task.FromResult<ImageMetadataInfo?>(null);
        public void Dispose() { }
    }
}
