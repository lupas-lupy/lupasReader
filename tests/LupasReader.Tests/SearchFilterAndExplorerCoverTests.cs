using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.ViewModels;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LupasReader.Tests;

public sealed class SearchFilterAndExplorerCoverTests : IDisposable
{
    private readonly string _tempDir;

    public SearchFilterAndExplorerCoverTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_SearchFilter_{Guid.NewGuid():N}");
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

    [Fact]
    public void LibraryViewModel_HasSearchQuery_TogglesAndRaisesPropertyChanged()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "lib_search.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var lib = new LibraryViewModel(libRepo, settingsRepo, settings, loc, log: null!);

        var changed = new List<string?>();
        lib.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.False(lib.HasSearchQuery);

        lib.SearchQuery = "   ";
        Assert.False(lib.HasSearchQuery);

        changed.Clear();
        lib.SearchQuery = "bat";
        Assert.True(lib.HasSearchQuery);
        Assert.Contains(nameof(LibraryViewModel.HasSearchQuery), changed);

        changed.Clear();
        lib.SearchQuery = "";
        Assert.False(lib.HasSearchQuery);
        Assert.Contains(nameof(LibraryViewModel.HasSearchQuery), changed);
    }

    [Fact]
    public void ExplorerViewModel_HasSearchQuery_TogglesAndRaisesPropertyChanged()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "exp_search.db"));
        var expRepo = new ExplorerRepository(db);
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var imgProc = new ImageProcessingService();
        var coverSvc = new ExplorerCoverService(imgProc);
        var log = new LogService(settings, settingsRepo);

        using var exp = new ExplorerViewModel(expRepo, libRepo, settingsRepo, coverSvc, imgProc, settings, loc, log)
        {
            SearchDebounceMs = 0
        };

        var changed = new List<string?>();
        exp.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.False(exp.HasSearchQuery);

        exp.SearchQuery = "   ";
        Assert.False(exp.HasSearchQuery);

        changed.Clear();
        exp.SearchQuery = "alpha";
        Assert.True(exp.HasSearchQuery);
        Assert.Contains(nameof(ExplorerViewModel.HasSearchQuery), changed);

        changed.Clear();
        exp.SearchQuery = "";
        Assert.False(exp.HasSearchQuery);
        Assert.Contains(nameof(ExplorerViewModel.HasSearchQuery), changed);
    }

    [Fact]
    public void SettingsViewModel_ExplorerFilterBehavior_PersistsToRepository()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "exp_filter_cfg.db"));
        var settingsRepo = new SettingsRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var expRepo = new ExplorerRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var log = new LogService(settings, settingsRepo);

        using var settingsVm = new SettingsViewModel(settingsRepo, db, thumbRepo, expRepo, log, loc, settings);
        Assert.False(settings.ExplorerClearFilterOnNavigate);
        Assert.Equal(0, settingsVm.ExplorerFilterBehaviorIndex);

        settingsVm.ExplorerFilterBehaviorIndex = 1;
        Assert.True(settings.ExplorerClearFilterOnNavigate);
        Assert.True(settingsRepo.Load().ExplorerClearFilterOnNavigate);

        settingsVm.ExplorerFilterBehaviorIndex = 0;
        Assert.False(settings.ExplorerClearFilterOnNavigate);
        Assert.False(settingsRepo.Load().ExplorerClearFilterOnNavigate);
    }

    [Fact]
    public void ExplorerViewModel_NavigateTo_RespectsExplorerClearFilterOnNavigateSetting()
    {
        string dirA = Path.Combine(_tempDir, "dirA");
        string dirB = Path.Combine(dirA, "dirB");
        Directory.CreateDirectory(dirB);
        File.WriteAllBytes(Path.Combine(dirA, "a.cbz"), [1]);
        File.WriteAllBytes(Path.Combine(dirB, "b.cbz"), [1]);

        var db = new AppDatabase(Path.Combine(_tempDir, "exp_nav_filter.db"));
        var expRepo = new ExplorerRepository(db);
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var imgProc = new ImageProcessingService();
        var coverSvc = new ExplorerCoverService(imgProc);
        var log = new LogService(settings, settingsRepo);

        using var exp = new ExplorerViewModel(expRepo, libRepo, settingsRepo, coverSvc, imgProc, settings, loc, log)
        {
            SearchDebounceMs = 0
        };

        // 1. Default (false): keep filter when navigating to another folder.
        settings.ExplorerClearFilterOnNavigate = false;
        exp.NavigateTo(dirA);
        exp.SearchQuery = "alpha";
        exp.NavigateTo(dirB);
        Assert.Equal("alpha", exp.SearchQuery);
        Assert.True(exp.HasSearchQuery);

        // 2. When enabled (true): navigating to the SAME folder does NOT clear filter.
        settings.ExplorerClearFilterOnNavigate = true;
        exp.NavigateTo(dirB);
        Assert.Equal("alpha", exp.SearchQuery);
        Assert.True(exp.HasSearchQuery);

        // 3. When enabled (true): navigating to a DIFFERENT folder clears filter and notifies HasSearchQuery.
        var changed = new List<string?>();
        exp.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        exp.NavigateTo(dirA);
        Assert.Equal("", exp.SearchQuery);
        Assert.False(exp.HasSearchQuery);
        Assert.Contains(nameof(ExplorerViewModel.SearchQuery), changed);
        Assert.Contains(nameof(ExplorerViewModel.HasSearchQuery), changed);
    }
}
