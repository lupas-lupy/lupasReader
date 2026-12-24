using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LupasReader.Tests;

public sealed class MultiExplorerTabsTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dirA;
    private readonly string _dirB;
    private readonly string _dirC;

    public MultiExplorerTabsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_MultiExp_{Guid.NewGuid():N}");
        _dirA = Path.Combine(_tempDir, "FolderA");
        _dirB = Path.Combine(_tempDir, "FolderB");
        _dirC = Path.Combine(_tempDir, "FolderC");
        Directory.CreateDirectory(_dirA);
        Directory.CreateDirectory(_dirB);
        Directory.CreateDirectory(_dirC);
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

    [Fact]
    public void SettingsRepository_PersistsExplorerAllowMultipleTabs()
    {
        string dbPath = Path.Combine(_tempDir, "settings_multi.db");
        var db = new AppDatabase(dbPath);
        var repo = new SettingsRepository(db);

        var loadedDefault = repo.Load();
        Assert.False(loadedDefault.ExplorerAllowMultipleTabs);

        loadedDefault.ExplorerAllowMultipleTabs = true;
        repo.SaveAll(loadedDefault);

        var reloaded = repo.Load();
        Assert.True(reloaded.ExplorerAllowMultipleTabs);

        reloaded.ExplorerAllowMultipleTabs = false;
        repo.SaveAll(reloaded);
        Assert.False(repo.Load().ExplorerAllowMultipleTabs);
    }

    [Fact]
    public void SingleTabMode_OpenExplorerTab_ReusesExistingTab()
    {
        var (mainVm, settingsRepo, settings, _) = CreateHost("single_mode.db", allowMultiple: false);
        using (mainVm)
        {
            Assert.False(settings.ExplorerAllowMultipleTabs);

            mainVm.OpenExplorerTab();
            var firstTab = mainVm.ActiveTab;
            Assert.NotNull(firstTab);
            Assert.True(firstTab!.IsExplorerMode);
            int countAfterFirst = mainVm.Tabs.Count(t => t.IsExplorerMode);
            Assert.Equal(1, countAfterFirst);

            mainVm.NewTab();
            Assert.False(mainVm.ActiveTab!.IsExplorerMode);

            mainVm.OpenExplorerTab();
            Assert.Same(firstTab, mainVm.ActiveTab);
            Assert.Equal(1, mainVm.Tabs.Count(t => t.IsExplorerMode));
        }

        Assert.False(settingsRepo.Load().ExplorerAllowMultipleTabs);
    }

    [Fact]
    public void MultiTabMode_OpenExplorerTab_CreatesIndependentInstancesAndPaths()
    {
        var (mainVm, _, _, expPrimary) = CreateHost("multi_mode.db", allowMultiple: true);
        using (mainVm)
        {
            mainVm.OpenExplorerTab();
            var tab1 = mainVm.ActiveTab!;
            var exp1 = tab1.Explorer!;
            exp1.NavigateTo(_dirA, recordHistory: false);

            mainVm.OpenExplorerTab();
            var tab2 = mainVm.ActiveTab!;
            var exp2 = tab2.Explorer!;
            exp2.NavigateTo(_dirB, recordHistory: false);

            Assert.NotSame(tab1, tab2);
            Assert.NotSame(exp1, exp2);
            Assert.Same(expPrimary, exp1);
            Assert.Equal(2, mainVm.Tabs.Count(t => t.IsExplorerMode));
            Assert.Equal(_dirA, exp1.CurrentPath.TrimEnd(Path.DirectorySeparatorChar));
            Assert.Equal(_dirB, exp2.CurrentPath.TrimEnd(Path.DirectorySeparatorChar));
            Assert.Same(exp2, mainVm.ActiveExplorer);
            Assert.Contains(_dirB, mainVm.WindowTitle);

            mainVm.ActivateTab(tab1);
            Assert.Same(exp1, mainVm.ActiveExplorer);
            Assert.Contains(_dirA, mainVm.WindowTitle);

            // Closing the owned extra tab must not break the primary Explorer instance.
            mainVm.CloseTab(tab2);
            Assert.Equal(1, mainVm.Tabs.Count(t => t.IsExplorerMode));
            Assert.Same(expPrimary, mainVm.ActiveExplorer);
            expPrimary.NavigateTo(_dirC, recordHistory: false);
            Assert.Equal(_dirC, expPrimary.CurrentPath.TrimEnd(Path.DirectorySeparatorChar));
        }
    }

    [Fact]
    public void DisablingMultiMode_WithMultipleExplorerTabs_PromptsAllowsCancelAndConfirm()
    {
        var (mainVm, settingsRepo, settings, _) = CreateHost("downgrade_warn.db", allowMultiple: true);
        using (mainVm)
        {
            mainVm.OpenExplorerTab();
            var tab1 = mainVm.ActiveTab!;
            tab1.Explorer!.NavigateTo(_dirA, recordHistory: false);

            mainVm.OpenExplorerTab();
            var tab2 = mainVm.ActiveTab!;
            tab2.Explorer!.NavigateTo(_dirB, recordHistory: false);

            // User tries to disable multi-explorer mode in Settings.
            mainVm.SettingsVm.ExplorerAllowMultipleTabs = false;

            Assert.True(mainVm.IsDisableMultiExplorerDialogOpen);
            Assert.Contains("2", mainVm.DisableMultiExplorerPromptText);
            Assert.True(settings.ExplorerAllowMultipleTabs);
            Assert.True(settingsRepo.Load().ExplorerAllowMultipleTabs);
            Assert.Equal(2, mainVm.Tabs.Count(t => t.IsExplorerMode));

            // Cancel reverts the checkbox and closes no tabs.
            mainVm.CancelDisableMultiExplorerCommand.Execute(null);
            Assert.False(mainVm.IsDisableMultiExplorerDialogOpen);
            Assert.True(mainVm.SettingsVm.ExplorerAllowMultipleTabs);
            Assert.True(settings.ExplorerAllowMultipleTabs);
            Assert.Equal(2, mainVm.Tabs.Count(t => t.IsExplorerMode));

            // Try again and confirm: keeps the currently active Explorer tab (tab2) and persists false.
            mainVm.ActivateTab(tab2);
            mainVm.SettingsVm.ExplorerAllowMultipleTabs = false;
            Assert.True(mainVm.IsDisableMultiExplorerDialogOpen);

            mainVm.ConfirmDisableMultiExplorerCommand.Execute(null);
            Assert.False(mainVm.IsDisableMultiExplorerDialogOpen);
            Assert.False(mainVm.SettingsVm.ExplorerAllowMultipleTabs);
            Assert.False(settings.ExplorerAllowMultipleTabs);
            Assert.False(settingsRepo.Load().ExplorerAllowMultipleTabs);
            var remaining = mainVm.Tabs.Where(t => t.IsExplorerMode).ToList();
            Assert.Single(remaining);
            Assert.Same(tab2, remaining[0]);
            Assert.Equal(_dirB, remaining[0].Explorer!.CurrentPath.TrimEnd(Path.DirectorySeparatorChar));
        }
    }

    [Fact]
    public void DisablingMultiMode_WithSingleExplorerTab_AppliesImmediatelyWithoutDialog()
    {
        var (mainVm, settingsRepo, settings, _) = CreateHost("downgrade_single.db", allowMultiple: true);
        using (mainVm)
        {
            mainVm.OpenExplorerTab();
            Assert.Equal(1, mainVm.Tabs.Count(t => t.IsExplorerMode));

            mainVm.SettingsVm.ExplorerAllowMultipleTabs = false;

            Assert.False(mainVm.IsDisableMultiExplorerDialogOpen);
            Assert.False(settings.ExplorerAllowMultipleTabs);
            Assert.False(settingsRepo.Load().ExplorerAllowMultipleTabs);
            Assert.Equal(1, mainVm.Tabs.Count(t => t.IsExplorerMode));
        }
    }

    [Fact]
    public async Task MultiTabMode_SessionSaveAndRestore_RestoresBothExplorerTabsWithSavedPaths()
    {
        string dbName = "multi_restore.db";
        var (vm1, _, _, _) = CreateHost(dbName, allowMultiple: true);
        vm1.OpenExplorerTab();
        vm1.ActiveTab!.Explorer!.NavigateTo(_dirA, recordHistory: false);

        vm1.OpenExplorerTab();
        vm1.ActiveTab!.Explorer!.NavigateTo(_dirB, recordHistory: false);

        vm1.SaveAllOnShutdown();
        vm1.Dispose();

        // Reopen with a brand-new MainWindowViewModel reading the same SQLite DB.
        var (vm2, _, _, _) = CreateHost(dbName, allowMultiple: true);
        using (vm2)
        {
            await vm2.InitializeSessionAsync(null);

            var explorerTabs = vm2.Tabs.Where(t => t.IsExplorerMode || t.IsPendingExplorer).ToList();
            Assert.Equal(2, explorerTabs.Count);

            // Second tab was active at shutdown, so it is materialized immediately at dirB.
            Assert.Same(explorerTabs[1], vm2.ActiveTab);
            Assert.True(explorerTabs[1].IsExplorerMode);
            Assert.Equal(_dirB, explorerTabs[1].Explorer!.CurrentPath.TrimEnd(Path.DirectorySeparatorChar));

            // First tab is still pending at dirA; activating it materializes a separate Explorer at dirA.
            Assert.True(explorerTabs[0].IsPendingExplorer);
            vm2.ActivateTab(explorerTabs[0]);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await WaitUntilAsync(() => explorerTabs[0].IsExplorerMode, 3000);

            Assert.True(explorerTabs[0].IsExplorerMode);
            Assert.NotSame(explorerTabs[0].Explorer, explorerTabs[1].Explorer);
            Assert.Equal(_dirA, explorerTabs[0].Explorer!.CurrentPath.TrimEnd(Path.DirectorySeparatorChar));
            Assert.Equal(_dirB, explorerTabs[1].Explorer!.CurrentPath.TrimEnd(Path.DirectorySeparatorChar));
        }
    }

    [Theory]
    [InlineData(@"C:\Users\Usuario\Comics", "📁 Comics")]
    [InlineData(@"C:\Users\Usuario\Comics\", "📁 Comics")]
    [InlineData(@"C:\", "📁 C:\\")]
    [InlineData("d:/", "📁 D:\\")]
    [InlineData("/", "📁 /")]
    [InlineData("/home/user/manga", "📁 manga")]
    [InlineData("/home/user/manga/", "📁 manga")]
    [InlineData("", "📁 Explorador")]
    [InlineData(null, "📁 Explorador")]
    public void FormatExplorerTabTitle_HandlesDirectoriesWindowsDriveRootsLinuxRootAndEmpty(string? path, string expected)
    {
        string actual = TabViewModel.FormatExplorerTabTitle(path, "Explorador");
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ExplorerTab_NavigatingUpdatesTitleAndKeepsFullPathToolTip()
    {
        var (mainVm, _, _, _) = CreateHost("tab_title.db", allowMultiple: true);
        using (mainVm)
        {
            mainVm.OpenExplorerTab();
            var tab = mainVm.ActiveTab!;
            var exp = tab.Explorer!;

            exp.NavigateTo(_dirA, recordHistory: false);
            Assert.Equal($"📁 {Path.GetFileName(_dirA)}", tab.Title);
            Assert.Equal(_dirA, tab.ToolTipText.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

            exp.NavigateTo(_dirB, recordHistory: false);
            Assert.Equal($"📁 {Path.GetFileName(_dirB)}", tab.Title);
            Assert.Equal(_dirB, tab.ToolTipText.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

            var loc = new LocalizationService();
            loc.SetLanguage("es");
            var pendingTab = new TabViewModel(loc);
            pendingTab.SetPending($"explorer://{_dirA}");
            Assert.Equal($"📁 {Path.GetFileName(_dirA)}", pendingTab.Title);
            Assert.Equal(_dirA, pendingTab.ToolTipText);
            pendingTab.Dispose();
        }
    }

    private (MainWindowViewModel MainVm, SettingsRepository SettingsRepo, AppSettings Settings, ExplorerViewModel PrimaryExplorer)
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

        return (mainVm, settingsRepo, settings, expVm);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            if (condition()) return;
            await Task.Delay(25);
        }
        Assert.True(condition());
    }
}
