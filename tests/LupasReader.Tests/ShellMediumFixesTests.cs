using System.IO.Compression;
using System.Reflection;
using Avalonia;
using Avalonia.Threading;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Sources;
using LupasReader.ViewModels;
using LupasReader.Views;
using Microsoft.Data.Sqlite;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class ShellMediumFixesTests : IDisposable
{
    private readonly string _tempDir;

    public ShellMediumFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_ShellMed_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        Dispatcher.UIThread.RunJobs();
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private (MainWindowViewModel Main, SettingsViewModel SettingsVm, ExportDialogViewModel ExportVm, SessionRepository SessionRepo, SettingsRepository SettingsRepo, AppSettings Settings, LogService Log, AppDatabase Db) CreateShell(string dbName)
    {
        var db = new AppDatabase(Path.Combine(_tempDir, dbName));
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var sessionRepo = new SessionRepository(db);
        var annRepo = new EbookAnnotationRepository(db);
        var presetRepo = new EffectPresetRepository(db);
        var expRepo = new ExplorerRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var imgProc = new ImageProcessingService();
        var log = new LogService(settings, settingsRepo);
        var tts = new NullTtsService();
        var dict = new DictionaryService();
        var coverSvc = new ExplorerCoverService(imgProc);
        var shortcuts = new ShortcutService(new ShortcutRepository(db));
        var libVm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, log);
        var expVm = new ExplorerViewModel(expRepo, libRepo, settingsRepo, coverSvc, imgProc, settings, loc, log);
        var settingsVm = new SettingsViewModel(settingsRepo, db, thumbRepo, expRepo, log, loc, settings, dict);
        var helpVm = new HelpDialogViewModel(loc, db, shortcuts);
        var cbzExp = new CbzExportService(imgProc);
        var epubExp = new EpubExportService(imgProc, log);
        var pdfExp = new PdfExportService(imgProc);
        var exportVm = new ExportDialogViewModel(cbzExp, epubExp, pdfExp, settingsRepo, loc, settings, log);
        var batchVm = new BatchExportViewModel(cbzExp, settings, loc, presetRepo, log);

        var main = new MainWindowViewModel(
            settingsRepo, libRepo, db, thumbRepo, sessionRepo, annRepo, presetRepo,
            imgProc, log, tts, dict, loc, settings, libVm, expVm, settingsVm, helpVm, exportVm, batchVm, shortcuts);
        return (main, settingsVm, exportVm, sessionRepo, settingsRepo, settings, log, db);
    }

    private string CreateSampleCbz(string name)
    {
        string path = Path.Combine(_tempDir, name);
        using var bmp = new SKBitmap(20, 20);
        bmp.Erase(SKColors.Teal);
        using var img = SKImage.FromBitmap(bmp);
        using var png = img.Encode(SKEncodedImageFormat.Png, 90);
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("001.png");
        using var es = entry.Open();
        png.SaveTo(es);
        return path;
    }

    // SHELL-20: Dispose cancels all plugin download CTS safely
    [Fact]
    public void SettingsViewModel_Dispose_CancelsFfmpegAndDictionariesCts()
    {
        var (main, settingsVm, _, _, _, _, _, _) = CreateShell("shell20.db");
        using var ffmpegCts = new CancellationTokenSource();
        using var dictCts = new CancellationTokenSource();
        typeof(SettingsViewModel).GetField("_ffmpegDownloadCts", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(settingsVm, ffmpegCts);
        typeof(SettingsViewModel).GetField("_dictionariesDownloadCts", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(settingsVm, dictCts);

        main.Dispose();

        Assert.True(ffmpegCts.IsCancellationRequested);
        Assert.True(dictCts.IsCancellationRequested);
    }

    // SHELL-21: Global settings broadcast to ALL open comic tabs, not just ActiveTab
    [Fact]
    public async Task SettingsChanges_BroadcastToAllOpenComicTabs()
    {
        string cbz1 = CreateSampleCbz("c1.cbz");
        string cbz2 = CreateSampleCbz("c2.cbz");
        var (main, settingsVm, _, _, _, _, _, _) = CreateShell("shell21.db");
        using (main)
        {
            await main.OpenComicAsync(cbz1, openInNewTabIfReading: true);
            await main.OpenComicAsync(cbz2, openInNewTabIfReading: true);

            var readers = main.Tabs.Where(t => t.Reader is not null).Select(t => t.Reader!).ToList();
            Assert.Equal(2, readers.Count);

            settingsVm.NightFilter = true;
            Assert.All(readers, r => Assert.True(r.NightFilter));

            settingsVm.MangaMode = true;
            Assert.All(readers, r => Assert.True(r.MangaMode));

            settingsVm.MagnifierSize = 360;
            settingsVm.MagnifierZoom = 4.0;
            Assert.All(readers, r =>
            {
                Assert.Equal(360, r.MagnifierSize);
                Assert.Equal(4.0, r.MagnifierZoom);
            });
        }
    }

    // SHELL-22: ReturnActiveTabToLibrary updates WindowTitle and unsubscribes _observedEpubVm
    [Fact]
    public async Task ReturnActiveTabToLibrary_NotifiesWindowTitle_AndUnsubscribesEpubObserver()
    {
        string mdPath = Path.Combine(_tempDir, "book_return.md");
        File.WriteAllText(mdPath, "# Capítulo 1\n\nHola.");
        var (main, _, _, _, _, _, _, _) = CreateShell("shell22.db");
        using (main)
        {
            await main.OpenComicAsync(mdPath, openInNewTabIfReading: true);
            Assert.True(main.IsEpubActive);
            var obsField = typeof(MainWindowViewModel).GetField("_observedEpubVm", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Assert.NotNull(obsField.GetValue(main));

            var changed = new List<string?>();
            main.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            main.ReturnActiveTabToLibrary();

            Assert.False(main.IsEpubActive);
            Assert.Null(obsField.GetValue(main));
            Assert.Contains(nameof(MainWindowViewModel.WindowTitle), changed);
        }
    }

    // SHELL-23: MoveTab with persist=false skips SaveTabs; persist=true persists order
    [Fact]
    public async Task MoveTab_RespectsPersistFlag()
    {
        var (main, _, _, sessionRepo, _, _, _, _) = CreateShell("shell23.db");
        using (main)
        {
            main.NewTab();
            Assert.Equal(2, main.Tabs.Count);
            var tab0 = main.Tabs[0];
            var tab1 = main.Tabs[1];
            sessionRepo.SaveTabs([]); // reset

            main.MoveTab(tab1, 0, persist: false);
            Assert.Same(tab1, main.Tabs[0]);
            Assert.Empty(sessionRepo.GetTabs());

            main.MoveTab(tab0, 0, persist: true);
            Assert.Same(tab0, main.Tabs[0]);

            // El guardado de sesión ahora ocurre en background (PERF-01/A2): esperar el flush.
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sessionRepo.GetTabs().Count == 0)
            {
                if (sw.ElapsedMilliseconds > 4000)
                    throw new TimeoutException("El guardado de sesión en background no completó a tiempo.");
                await Task.Delay(15);
            }
            Assert.NotEmpty(sessionRepo.GetTabs());
        }
    }

    // SHELL-24: FireAndForget observes faulted task and logs error without crashing
    [Fact]
    public async Task FireAndForget_ObservesFaultedTaskAndLogs()
    {
        var (main, _, _, _, _, _, _, _) = CreateShell("shell24.db");
        using (main)
        {
            main.FireAndForget(Task.FromException(new InvalidOperationException("boom ff")), "TestContext");
            await Task.Delay(50);
            Assert.False(main.IsAlertOpen);
        }
    }

    // SHELL-25: Loading overlay stays active across overlapping BeginLoading/EndLoading calls
    [Fact]
    public void LoadingCounter_KeepsIsLoadingTrueUntilAllComplete()
    {
        var (main, _, _, _, _, _, _, _) = CreateShell("shell25.db");
        using (main)
        {
            var begin = typeof(MainWindowViewModel).GetMethod("BeginLoading", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var end = typeof(MainWindowViewModel).GetMethod("EndLoading", BindingFlags.Instance | BindingFlags.NonPublic)!;

            begin.Invoke(main, ["A"]);
            Assert.True(main.IsLoading);
            begin.Invoke(main, ["B"]);
            Assert.True(main.IsLoading);

            end.Invoke(main, null);
            Assert.True(main.IsLoading);

            end.Invoke(main, null);
            Assert.False(main.IsLoading);

            // Extra EndLoading must not drop counter below zero.
            end.Invoke(main, null);
            Assert.False(main.IsLoading);
        }
    }

    // SHELL-26: Off-screen window coordinates rejected when monitor is disconnected
    [Fact]
    public void IsPositionOnAnyScreen_ValidatesMonitorOverlap()
    {
        var screens = new[] { new PixelRect(0, 0, 1920, 1040) };

        Assert.True(MainWindow.IsPositionOnAnyScreen(new PixelPoint(100, 100), 1000, 700, screens));
        Assert.False(MainWindow.IsPositionOnAnyScreen(new PixelPoint(2500, 100), 1000, 700, screens));
        Assert.False(MainWindow.IsPositionOnAnyScreen(new PixelPoint(100, 1200), 1000, 700, screens));
    }

    // SHELL-27: RefreshExternalFontsAsync preserves EpubFontChoiceIndex
    [Fact]
    public async Task RefreshExternalFontsAsync_PreservesSelectedFontIndex()
    {
        var (main, settingsVm, _, _, _, settings, _, _) = CreateShell("shell27.db");
        using (main)
        {
            var fonts = EpubFontService.LoadFonts();
            Assert.NotEmpty(fonts);
            var target = fonts.Count > 1 ? fonts[1] : fonts[0];
            settings.EpubFontKey = target.Key;

            await settingsVm.RefreshExternalFontsCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();

            int expected = EpubFontService.FindFontIndex(target.Key, settingsVm.EpubFonts, settings.EpubFontFamily);
            Assert.Equal(expected, settingsVm.EpubFontChoiceIndex);
            Assert.Equal(target.Key, settings.EpubFontKey);
        }
    }

    // SHELL-30: ExportDialogViewModel clears _source on close and updates Quality consistently
    [Fact]
    public void ExportDialogViewModel_ClearsSourceOnClose_AndSyncsFormatQuality()
    {
        string cbz = CreateSampleCbz("exp_src.cbz");
        var (main, _, exportVm, _, settingsRepo, settings, _, _) = CreateShell("shell30.db");
        using (main)
        using (var source = ComicSourceFactory.Open(cbz))
        {
            exportVm.OpenForComic(source, "exp_src", new ComicImageSettings());
            var srcField = typeof(ExportDialogViewModel).GetField("_source", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Assert.Same(source, srcField.GetValue(exportVm));

            exportVm.FormatIndex = 2; // jpg -> 85
            Assert.Equal(85, exportVm.Quality);
            Assert.Equal(85, settings.ExportQuality);
            Assert.Equal(85, settingsRepo.Load().ExportQuality);

            exportVm.CancelOrCloseCommand.Execute(null);
            Assert.False(exportVm.IsOpen);
            Assert.Null(srcField.GetValue(exportVm));
        }
    }

    // SHELL-31: ShowToast keeps latest toast visible across rapid replacements
    [Fact]
    public void ShowToast_RapidSecondCall_ReplacesCtsAndStaysVisible()
    {
        var (main, _, _, _, _, _, _, _) = CreateShell("shell31.db");
        using (main)
        {
            var ctsField = typeof(MainWindowViewModel).GetField("_toastCts", BindingFlags.Instance | BindingFlags.NonPublic)!;
            main.ShowToast("First");
            Dispatcher.UIThread.RunJobs();
            var cts1 = (CancellationTokenSource?)ctsField.GetValue(main);
            Assert.NotNull(cts1);

            main.ShowToast("Second");
            Dispatcher.UIThread.RunJobs();
            var cts2 = (CancellationTokenSource?)ctsField.GetValue(main);
            Assert.NotNull(cts2);
            Assert.NotSame(cts1, cts2);
            Assert.True(main.IsToastVisible);
            Assert.Equal("Second", main.ToastMessage);
        }
    }

    // BUG-04: MainWindowViewModel unsubscribes from LocalizationService.PropertyChanged on Dispose
    [Fact]
    public void MainWindowViewModel_Dispose_UnsubscribesLocalizationChanged()
    {
        var (main, _, _, _, _, _, _, _) = CreateShell("bug04.db");
        var locField = typeof(MainWindowViewModel).GetField("_loc", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var loc = (LocalizationService)locField.GetValue(main)!;
        var propChangedField = typeof(LocalizationService).GetField("PropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic)!;

        int beforeForMain = ((Delegate?)propChangedField.GetValue(loc))?.GetInvocationList().Count(d => ReferenceEquals(d.Target, main)) ?? 0;
        Assert.Equal(1, beforeForMain);

        main.Dispose();

        int afterForMain = ((Delegate?)propChangedField.GetValue(loc))?.GetInvocationList().Count(d => ReferenceEquals(d.Target, main)) ?? 0;
        Assert.Equal(0, afterForMain);
    }
}
