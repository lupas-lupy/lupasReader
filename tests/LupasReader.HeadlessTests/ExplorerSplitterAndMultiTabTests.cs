using System;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using LupasReader.Views;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LupasReader.Tests;

public sealed class ExplorerSplitterAndMultiTabTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dirA;
    private readonly string _dirB;

    public ExplorerSplitterAndMultiTabTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_ExpSplit_{Guid.NewGuid():N}");
        _dirA = Path.Combine(_tempDir, "DirA");
        _dirB = Path.Combine(_tempDir, "DirB");
        Directory.CreateDirectory(_dirA);
        Directory.CreateDirectory(_dirB);
    }

    public void Dispose()
    {
        try
        {
            Dispatcher.UIThread.RunJobs();
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    [AvaloniaFact]
    public void BookmarksSplitter_ShrinkingToMinOrExpandingToMax_NeverOverlapsFoldersSection()
    {
        var (mainVm, expRepo, expVm) = CreateHost("splitter_ui.db", allowMultiple: false);
        using (mainVm)
        {
            for (int i = 0; i < 6; i++)
            {
                string bmDir = Path.Combine(_tempDir, $"Bookmark_{i}");
                Directory.CreateDirectory(bmDir);
                expRepo.UpsertBookmark(bmDir, $"Comment line for bookmark {i}");
            }
            expVm.RefreshBookmarks();
            expVm.IsSidebarOpen = true;
            expVm.IsBookmarksPanelOpen = true;

            var view = new ExplorerView { DataContext = expVm };
            var window = new Window { Content = view, Width = 1024, Height = 520 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            view.UpdateLayout();

            var splitGrid = view.FindControl<Grid>("SidebarSplitGrid");
            var bookmarksSubpanel = view.FindControl<Grid>("BookmarksSubpanel");
            var splitter = view.FindControl<GridSplitter>("BookmarksSplitter");
            var foldersSubpanel = view.FindControl<Grid>("FoldersSubpanel");

            Assert.NotNull(splitGrid);
            Assert.NotNull(bookmarksSubpanel);
            Assert.NotNull(splitter);
            Assert.NotNull(foldersSubpanel);

            Assert.True(splitGrid.ClipToBounds);
            Assert.True(bookmarksSubpanel.ClipToBounds);
            Assert.True(foldersSubpanel.ClipToBounds);

            // Shrink bookmarks row all the way down to MinHeight (110).
            splitGrid.RowDefinitions[0].Height = new GridLength(110, GridUnitType.Pixel);
            Dispatcher.UIThread.RunJobs();
            view.UpdateLayout();

            Assert.True(bookmarksSubpanel.Bounds.Bottom <= splitter.Bounds.Top + 0.5,
                $"Bookmarks bottom ({bookmarksSubpanel.Bounds.Bottom}) overlapped splitter top ({splitter.Bounds.Top}).");
            Assert.True(splitter.Bounds.Bottom <= foldersSubpanel.Bounds.Top + 0.5,
                $"Splitter bottom ({splitter.Bounds.Bottom}) overlapped folders top ({foldersSubpanel.Bounds.Top}).");
            Assert.True(foldersSubpanel.Bounds.Height >= 110 - 0.5,
                $"Folders height ({foldersSubpanel.Bounds.Height}) fell below MinHeight.");

            // Try to expand bookmarks row past the available height.
            splitGrid.RowDefinitions[0].Height = new GridLength(2000, GridUnitType.Pixel);
            Dispatcher.UIThread.RunJobs();
            view.UpdateLayout();

            Assert.True(foldersSubpanel.Bounds.Height >= 110 - 0.5,
                $"Folders height ({foldersSubpanel.Bounds.Height}) fell below MinHeight after expanding bookmarks.");
            Assert.True(bookmarksSubpanel.Bounds.Bottom <= splitter.Bounds.Top + 0.5,
                $"Bookmarks bottom ({bookmarksSubpanel.Bounds.Bottom}) overlapped splitter top ({splitter.Bounds.Top}) after expand.");
            Assert.True(splitter.Bounds.Bottom <= foldersSubpanel.Bounds.Top + 0.5,
                $"Splitter bottom ({splitter.Bounds.Bottom}) overlapped folders top ({foldersSubpanel.Bounds.Top}) after expand.");

            window.Close();
        }
    }

    [AvaloniaFact]
    public void MainWindow_MultiExplorerTabs_SwitchesExplorerViewDataContextCleanly()
    {
        var (mainVm, _, _) = CreateHost("multi_ui.db", allowMultiple: true);
        using (mainVm)
        {
            var window = new MainWindow { DataContext = mainVm, Width = 1100, Height = 720 };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            mainVm.OpenExplorerTab();
            var tab1 = mainVm.ActiveTab!;
            var exp1 = tab1.Explorer!;
            exp1.NavigateTo(_dirA, recordHistory: false);

            mainVm.OpenExplorerTab();
            var tab2 = mainVm.ActiveTab!;
            var exp2 = tab2.Explorer!;
            exp2.NavigateTo(_dirB, recordHistory: false);

            Dispatcher.UIThread.RunJobs();

            var explorerView = window.FindDescendantOfType<ExplorerView>();
            Assert.NotNull(explorerView);
            var driveCombo = explorerView.FindControl<ComboBox>("DriveComboBox");
            Assert.NotNull(driveCombo);

            Assert.Same(exp2, explorerView.DataContext);
            Assert.Equal(_dirB, exp2.CurrentPath);
            Assert.Equal(exp2.SelectedDrive, driveCombo.SelectedItem);

            mainVm.ActivateTab(tab1);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(exp1, explorerView.DataContext);
            Assert.Equal(_dirA, exp1.CurrentPath);
            Assert.Equal(_dirB, exp2.CurrentPath);
            Assert.Equal(exp1.SelectedDrive, driveCombo.SelectedItem);

            mainVm.ActivateTab(tab2);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(exp2, explorerView.DataContext);
            Assert.Equal(_dirA, exp1.CurrentPath);
            Assert.Equal(_dirB, exp2.CurrentPath);
            Assert.Equal(exp2.SelectedDrive, driveCombo.SelectedItem);

            window.Close();
        }
    }

    [AvaloniaFact]
    public void ShowFolderInExplorer_SwitchToOtherTabAndBack_PreservesFolderPath()
    {
        var (mainVm, _, _) = CreateHost("show_folder_ui.db", allowMultiple: true);
        using (mainVm)
        {
            string bookPath = Path.Combine(_dirB, "book.epub");
            File.WriteAllText(bookPath, "dummy");

            var window = new MainWindow { DataContext = mainVm, Width = 1100, Height = 720 };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var libTab = mainVm.ActiveTab!;

            // Open an existing Explorer tab at _dirA so ShowFolderInExplorer opens a second Explorer instance.
            mainVm.OpenExplorerTab();
            var tab1 = mainVm.ActiveTab!;
            var exp1 = tab1.Explorer!;
            exp1.NavigateTo(_dirA, recordHistory: false);
            Dispatcher.UIThread.RunJobs();

            // Return to Library tab and open the book's folder in Explorer.
            mainVm.ActivateTab(libTab);
            Dispatcher.UIThread.RunJobs();
            mainVm.ShowFolderInExplorer(bookPath);
            Dispatcher.UIThread.RunJobs();

            var tab2 = mainVm.ActiveTab!;
            var exp2 = tab2.Explorer!;
            var explorerView = window.FindDescendantOfType<ExplorerView>();
            Assert.NotNull(explorerView);
            var driveCombo = explorerView.FindControl<ComboBox>("DriveComboBox");
            Assert.NotNull(driveCombo);

            Assert.NotSame(tab1, tab2);
            Assert.Same(exp2, explorerView.DataContext);
            Assert.Equal(_dirB, exp2.CurrentPath);
            Assert.Equal(exp2.SelectedDrive, driveCombo.SelectedItem);

            // Switch to Library tab: ExplorerView.DataContext should not thrash back to singleton Explorer.
            mainVm.ActivateTab(libTab);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(exp2, explorerView.DataContext);
            Assert.Equal(_dirB, exp2.CurrentPath);

            // Switch back to tab2: must stay at _dirB (not jump to drive root C:\).
            mainVm.ActivateTab(tab2);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(exp2, explorerView.DataContext);
            Assert.Equal(_dirB, exp2.CurrentPath);
            Assert.Equal(exp2.SelectedDrive, driveCombo.SelectedItem);

            // Switch to tab1 and back to tab2: both tabs keep their own folder paths.
            mainVm.ActivateTab(tab1);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(exp1, explorerView.DataContext);
            Assert.Equal(_dirA, exp1.CurrentPath);
            Assert.Equal(_dirB, exp2.CurrentPath);

            mainVm.ActivateTab(tab2);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(exp2, explorerView.DataContext);
            Assert.Equal(_dirA, exp1.CurrentPath);
            Assert.Equal(_dirB, exp2.CurrentPath);
            Assert.Equal(exp2.SelectedDrive, driveCombo.SelectedItem);

            // Closing tab2 while on Library tab must release _activeExplorer back to mainVm.Explorer.
            mainVm.ActivateTab(libTab);
            Dispatcher.UIThread.RunJobs();
            mainVm.CloseTab(tab2);
            Dispatcher.UIThread.RunJobs();
            Assert.NotSame(exp2, mainVm.ActiveExplorer);
            Assert.Same(mainVm.Explorer, mainVm.ActiveExplorer);

            window.Close();
        }
    }

    private (MainWindowViewModel MainVm, ExplorerRepository ExpRepo, ExplorerViewModel ExpVm)
        CreateHost(string dbFileName, bool allowMultiple)
    {
        var db = new AppDatabase(Path.Combine(_tempDir, dbFileName));
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var sessionRepo = new SessionRepository(db);
        var annRepo = new EbookAnnotationRepository(db);
        var presetRepo = new EffectPresetRepository(db);
        var expRepo = new ExplorerRepository(db);
        var settings = settingsRepo.Load();
        settings.ExplorerAllowMultipleTabs = allowMultiple;
        settingsRepo.Set(nameof(AppSettings.ExplorerAllowMultipleTabs), allowMultiple);
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var imgProc = new ImageProcessingService();
        var log = new LogService(settings, settingsRepo);
        var coverSvc = new ExplorerCoverService(imgProc);
        var dict = new DictionaryService();
        var shortcuts = new ShortcutService(new ShortcutRepository(db));
        var libVm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, log);
        var expVm = new ExplorerViewModel(expRepo, libRepo, settingsRepo, coverSvc, imgProc, settings, loc, log)
        {
            SearchDebounceMs = 0
        };
        var settingsVm = new SettingsViewModel(settingsRepo, db, thumbRepo, expRepo, log, loc, settings, dict);
        var helpVm = new HelpDialogViewModel(loc, db, shortcuts);
        var exportVm = new ExportDialogViewModel(new CbzExportService(imgProc), new EpubExportService(imgProc), new PdfExportService(imgProc), settingsRepo, loc, settings);
        var batchVm = new BatchExportViewModel(new CbzExportService(imgProc), settings, loc, presetRepo, log);
        var mainVm = new MainWindowViewModel(
            settingsRepo, libRepo, db, thumbRepo, sessionRepo, annRepo, presetRepo, imgProc, log,
            ttsService: new NullTtsService(), dictionaryService: dict, loc, settings,
            libVm, expVm, settingsVm, helpVm, exportVm, batchVm, shortcuts);
        return (mainVm, expRepo, expVm);
    }
}
