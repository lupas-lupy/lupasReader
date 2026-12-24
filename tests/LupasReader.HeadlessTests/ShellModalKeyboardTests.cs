using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Sources;
using LupasReader.ViewModels;
using LupasReader.Views;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class ShellModalKeyboardTests : IDisposable
{
    private readonly string _tempDir;

    public ShellModalKeyboardTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LupasReader_ShellModalKb_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            Dispatcher.UIThread.RunJobs();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    [AvaloniaFact]
    public void ExportDialog_CloseAndCancelButtons_StayEnabledWhileIsExporting()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "exp_dlg.db"));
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
            settings)
        {
            IsExporting = true
        };

        var dlg = new ExportDialog { DataContext = vm };
        var window = new Window { Content = dlg, Width = 800, Height = 600 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var cancelButtons = dlg.GetVisualDescendants()
            .OfType<Button>()
            .Where(b => ReferenceEquals(b.Command, vm.CancelOrCloseCommand))
            .ToList();

        var closeBtn = Assert.Single(cancelButtons);
        Assert.True(closeBtn.IsEnabled);
        Assert.Equal("✕", closeBtn.Content);
        window.Close();
    }

    [AvaloniaFact]
    public void MainWindow_BlockingModals_PreventGlobalAndReaderShortcuts()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "mw_kb.db"));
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

        string cbzPath = CreateSampleCbz(Path.Combine(_tempDir, "reader.cbz"), 4);
        using var src = ComicSourceFactory.Open(cbzPath);
        var reader = new ReaderViewModel(
            src,
            imgProc,
            libRepo,
            thumbRepo,
            settings,
            loc,
            new ComicImageSettings(),
            initialPage: 0,
            onSessionChanged: () => { },
            logService: log,
            annotationRepo: annRepo,
            settingsRepo: settingsRepo,
            presetRepo: presetRepo,
            ttsService: tts);
        mwvm.ActiveTab!.SetReader(reader);

        var win = new MainWindow(mwvm, settings);
        win.Show();
        Dispatcher.UIThread.RunJobs();

        int tabsCount = mwvm.Tabs.Count;

        void SendKey(Key key, KeyModifiers mods = KeyModifiers.None)
        {
            var args = new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = key,
                KeyModifiers = mods
            };
            win.DispatchKeyDownForTest(args);
        }

        // Settings modal blocks Ctrl+W, Right, Space, M
        settingsVm.IsOpen = true;
        Dispatcher.UIThread.RunJobs();
        SendKey(Key.W, KeyModifiers.Control);
        SendKey(Key.Right);
        SendKey(Key.Space);
        SendKey(Key.M);
        Assert.Equal(tabsCount, mwvm.Tabs.Count);
        Assert.Same(reader, mwvm.ActiveTab?.Reader);
        Assert.Equal(0, reader.CurrentIndex);
        Assert.False(reader.MangaMode);
        SendKey(Key.Escape);
        Assert.False(settingsVm.IsOpen);

        // Help modal blocks Ctrl+W and navigation
        helpVm.IsOpen = true;
        Dispatcher.UIThread.RunJobs();
        SendKey(Key.W, KeyModifiers.Control);
        SendKey(Key.Right);
        Assert.Equal(tabsCount, mwvm.Tabs.Count);
        Assert.Same(reader, mwvm.ActiveTab?.Reader);
        SendKey(Key.Escape);
        Assert.False(helpVm.IsOpen);

        // Import library modal blocks Ctrl+W and closes with Escape
        mwvm.IsImportLibraryDialogOpen = true;
        Dispatcher.UIThread.RunJobs();
        SendKey(Key.W, KeyModifiers.Control);
        SendKey(Key.Right);
        Assert.Equal(tabsCount, mwvm.Tabs.Count);
        Assert.Same(reader, mwvm.ActiveTab?.Reader);
        SendKey(Key.Escape);
        Assert.False(mwvm.IsImportLibraryDialogOpen);

        // IsLoading blocks Ctrl+W
        mwvm.IsLoading = true;
        Dispatcher.UIThread.RunJobs();
        SendKey(Key.W, KeyModifiers.Control);
        Assert.Equal(tabsCount, mwvm.Tabs.Count);
        Assert.Same(reader, mwvm.ActiveTab?.Reader);
        mwvm.IsLoading = false;

        // ExportDialog Escape triggers CancelOrCloseCommand even when IsExporting is true
        exportVm.IsOpen = true;
        exportVm.IsExporting = true;
        Dispatcher.UIThread.RunJobs();
        SendKey(Key.W, KeyModifiers.Control);
        Assert.Same(reader, mwvm.ActiveTab?.Reader);
        SendKey(Key.Escape);
        // Since _cts is null in this unit test, IsExporting stays true (no crash), and IsOpen remains true.
        Assert.True(exportVm.IsOpen);
        exportVm.IsExporting = false;
        SendKey(Key.Escape);
        Assert.False(exportVm.IsOpen);

        win.Close();
    }

    // ------------------------------------------------------------------
    // EXPL-01: ExplorerViewModel detaches UI items before bitmap dispose
    // ------------------------------------------------------------------

    [AvaloniaFact]
    public void ExplorerViewModel_ReloadAndNavigate_DetachItemsAndBitmapsBeforeDelayedDispose()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "explorer_uaf.db"));
        var explorerRepo = new ExplorerRepository(db);
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var imgSvc = new ImageProcessingService();
        var coverSvc = new ExplorerCoverService(imgSvc);

        using var vm = new ExplorerViewModel(explorerRepo, libRepo, settingsRepo, coverSvc, imgSvc, settings, loc);

        string dirA = Path.Combine(_tempDir, "dirA");
        string dirB = Path.Combine(_tempDir, "dirB");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);
        CreateSampleCbz(Path.Combine(dirA, "a.cbz"), 1);
        CreateSampleCbz(Path.Combine(dirB, "b.cbz"), 1);

        var oldFolder = new ExplorerFolderItemViewModel(Path.Combine(dirA, "sub"), "sub", DateTime.UtcNow, false);
        oldFolder.PreviewCovers.Add(CreateTinyBitmap());
        var oldFile = new ExplorerFileItemViewModel(Path.Combine(dirA, "a.cbz"), dirA, "a.cbz", 123, DateTime.UtcNow, ExplorerFileKind.Comic, false, 0)
        {
            CoverImage = CreateTinyBitmap()
        };

        vm.Folders.Add(oldFolder);
        vm.FilteredFolders.Add(oldFolder);
        vm.Files.Add(oldFile);
        var allFilesField = typeof(ExplorerViewModel).GetField("_allFilesInDir", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        ((List<ExplorerFileItemViewModel>)allFilesField.GetValue(vm)!).Add(oldFile);
        vm.DisplayItems = [oldFolder, oldFile];
        vm.HasDisplayItems = true;
        vm.CurrentPath = dirA;

        // Navigate triggers LoadDirectoryContents -> LoadDirectoryFiles synchronously before Task.Run completes.
        vm.NavigateTo(dirB);

        Assert.Empty(vm.DisplayItems);
        Assert.False(vm.HasDisplayItems);
        Assert.Empty(vm.FilteredFolders);
        Assert.Empty(vm.Files);
        Assert.Empty(oldFolder.PreviewCovers);
        Assert.Null(oldFile.CoverImage);

        // Reload files only must also detach old file items and null their covers synchronously.
        var reloadFile = new ExplorerFileItemViewModel(Path.Combine(dirB, "b.cbz"), dirB, "b.cbz", 123, DateTime.UtcNow, ExplorerFileKind.Comic, false, 0)
        {
            CoverImage = CreateTinyBitmap()
        };
        vm.Files.Add(reloadFile);
        ((List<ExplorerFileItemViewModel>)allFilesField.GetValue(vm)!).Add(reloadFile);
        vm.DisplayItems = [reloadFile];

        vm.RefreshCommand.Execute(null);

        Assert.DoesNotContain(reloadFile, vm.DisplayItems);
        Assert.Null(reloadFile.CoverImage);
    }

    private static WriteableBitmap CreateTinyBitmap()
        => new(new Avalonia.PixelSize(4, 4), new Avalonia.Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);

    private static string CreateSampleCbz(string path, int pageCount)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var bmp = new SKBitmap(16, 24);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.DarkSlateBlue);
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

    [AvaloniaFact]
    public void ColorSwatchButton_InitializesColorViewToInitialSelectedColor()
    {
        var swatch = new LupasReader.Controls.ColorSwatchButton();
        var cvField = typeof(LupasReader.Controls.ColorSwatchButton)
            .GetField("_colorView", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var colorView = (ColorView)cvField.GetValue(swatch)!;
        Assert.Equal(swatch.SelectedColor, colorView.Color);

        var custom = Avalonia.Media.Color.Parse("#33AA55");
        swatch.SelectedColor = custom;
        Assert.Equal(custom, colorView.Color);
    }

    [AvaloniaFact]
    public void MainWindow_BatchProgressPanel_UsesDefaultZIndex()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "zindex.db"));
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

        using var mwvm = new MainWindowViewModel(
            settingsRepo, libRepo, db, thumbRepo, sessionRepo, annRepo, presetRepo,
            imgProc, log, tts, dict, loc, settings, libVm, expVm, settingsVm, helpVm, exportVm, batchVm, shortcuts);
        var win = new MainWindow(mwvm, settings);
        var panel = win.FindControl<Border>("BatchProgressPanel");
        Assert.NotNull(panel);
        Assert.Equal(0, panel.ZIndex);
    }

    [AvaloniaFact]
    public void BatchExportDialog_HasNewTitleThreeFormatButtons_AndNoFooterCancelButton()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "batch_dlg_ui.db"));
        var presetRepo = new EffectPresetRepository(db);
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var imgProc = new ImageProcessingService();
        using var vm = new BatchExportViewModel(
            new CbzExportService(imgProc),
            new AppSettings(),
            loc,
            presetRepo,
            logService: null,
            epubExportService: new EpubExportService(imgProc),
            pdfExportService: new PdfExportService(imgProc));

        var dlg = new BatchExportDialog { DataContext = vm };
        var win = new Window { Content = dlg, Width = 960, Height = 720 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var texts = dlg.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("Conversión por lotes...", texts);

        var buttons = dlg.GetVisualDescendants().OfType<Button>().ToList();
        Assert.Contains(buttons, b => Equals(b.Content, "Convertir a EPUB") && ReferenceEquals(b.Command, vm.StartConversionEpubCommand));
        Assert.Contains(buttons, b => Equals(b.Content, "Convertir a PDF") && ReferenceEquals(b.Command, vm.StartConversionPdfCommand));
        Assert.Contains(buttons, b => Equals(b.Content, "Convertir a CBZ") && ReferenceEquals(b.Command, vm.StartConversionCommand));

        // Footer Cancel button removed; only header close (✕) button invokes CloseCommand.
        var closeBtn = Assert.Single(buttons, b => ReferenceEquals(b.Command, vm.CloseCommand));
        Assert.Equal("✕", closeBtn.Content);

        win.Close();
    }
}
