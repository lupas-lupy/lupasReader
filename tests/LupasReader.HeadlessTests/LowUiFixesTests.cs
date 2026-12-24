using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using LupasReader.Controls;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using LupasReader.Views;
using Xunit;

namespace LupasReader.Tests;

public sealed class LowUiFixesTests : IDisposable
{
    private readonly string _tempDir;

    public LowUiFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_LowUiFixes_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore transient locks on Windows.
        }
    }

    [AvaloniaFact]
    public void Book26_JustifiedParagraph_SmallCapsPreservesOriginalCasingInSelection()
    {
        var ctrl = new JustifiedParagraphControl(
            [new EpubInlineSpan("Hola Mundo", SmallCaps: true)],
            new FontFamily("Inter"),
            16,
            24,
            FontWeight.Normal,
            Brushes.Black,
            targetWidth: 300,
            margin: new Thickness(0));

        ctrl.Measure(new Size(300, 200));
        ctrl.Arrange(new Rect(0, 0, 300, 40));
        ctrl.SetSelection(0, 10);

        Assert.Equal("Hola Mundo", ctrl.SelectedText);
    }

    [AvaloniaFact]
    public void Book27_JustifiedParagraph_TripleClickSelectsFullParagraphAndMarksHandled()
    {
        var ctrl = new JustifiedParagraphControl(
            [new EpubInlineSpan("Primera palabra segunda")],
            new FontFamily("Inter"),
            16,
            24,
            FontWeight.Normal,
            Brushes.Black,
            targetWidth: 360,
            margin: new Thickness(0));

        var window = new Window { Width = 400, Height = 200, Content = ctrl };
        window.Show();
        ctrl.Measure(new Size(360, 100));
        ctrl.Arrange(new Rect(0, 0, 360, 40));

        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
        var props = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
        var pressArgs = new PointerPressedEventArgs(
            ctrl, pointer, window, new Point(20, 12), 0, props, KeyModifiers.None, clickCount: 3);

        ctrl.RaiseEvent(pressArgs);

        Assert.True(pressArgs.Handled);
        Assert.Equal("Primera palabra segunda", ctrl.SelectedText);

        var relProps = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);
        var relArgs = new PointerReleasedEventArgs(
            ctrl, pointer, window, new Point(20, 12), 0, relProps, KeyModifiers.None, MouseButton.Left);
        ctrl.RaiseEvent(relArgs);

        Assert.True(relArgs.Handled);
        window.Close();
    }

    [AvaloniaFact]
    public void Shell33_HelpDialogViewModel_ExposesDynamicRuntimeVersion()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "help.db"));
        var loc = new LocalizationService();
        var shortcuts = new ShortcutService(new ShortcutRepository(db));
        var vm = new HelpDialogViewModel(loc, db, shortcuts);

        Assert.Contains("1.0.0", vm.VersionText);
        Assert.Contains(".NET", vm.VersionText);
        Assert.DoesNotContain(".NET 8", vm.VersionText);
    }

    [AvaloniaFact]
    public void Shell34_MainWindowViewModel_UpdatesMaximizeRestoreGlyphAndToolTip()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "mw.db"));
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var sessionRepo = new SessionRepository(db);
        var annRepo = new EbookAnnotationRepository(db);
        var presetRepo = new EffectPresetRepository(db);
        var expRepo = new ExplorerRepository(db);
        var shortcuts = new ShortcutService(new ShortcutRepository(db));
        var log = new LogService(settings, settingsRepo);
        var imgProc = new ImageProcessingService();
        var coverSvc = new ExplorerCoverService(imgProc);
        var cbzExp = new CbzExportService(imgProc);
        var epubExp = new EpubExportService(imgProc, log, loc);
        var pdfExp = new PdfExportService(imgProc);
        var libVm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, log);
        var expVm = new ExplorerViewModel(expRepo, libRepo, settingsRepo, coverSvc, imgProc, settings, loc, log);
        var setVm = new SettingsViewModel(settingsRepo, db, thumbRepo, expRepo, log, loc, settings);
        var helpVm = new HelpDialogViewModel(loc, db, shortcuts);
        var expDlgVm = new ExportDialogViewModel(cbzExp, epubExp, pdfExp, settingsRepo, loc, settings, log);
        var batchVm = new BatchExportViewModel(cbzExp, settings, loc, presetRepo, log, epubExp, pdfExp);

        using var mw = new MainWindowViewModel(
            settingsRepo, libRepo, db, thumbRepo, sessionRepo, annRepo, presetRepo,
            imgProc, log, new NullTtsService(), new DictionaryService(log), loc, settings,
            libVm, expVm, setVm, helpVm, expDlgVm, batchVm, shortcuts);

        Assert.Equal("☐", mw.MaximizeRestoreGlyph);
        Assert.Equal(loc["win.maximize"], mw.MaximizeRestoreToolTip);

        mw.IsMaximized = true;
        Assert.Equal("❐", mw.MaximizeRestoreGlyph);
        Assert.Equal(loc["win.restore"], mw.MaximizeRestoreToolTip);
    }

    [AvaloniaFact]
    public void Shell35_TtsSettingsContent_ShowPlaybackOptionsDefaultsTrueAndCanBeHidden()
    {
        var content = new TtsSettingsContent();
        Assert.True(content.ShowPlaybackOptions);

        content.ShowPlaybackOptions = false;
        Assert.False(content.ShowPlaybackOptions);
    }
}
