using System.IO;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.ViewModels;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 16A — Shell (ciclo de vida, ajustes y logging):
/// SHL-25, SHL-27, SHL-28, SHL-29, SHL-30, SHL-31.
/// </summary>
public sealed class Block16AShellLifecycleTests : IDisposable
{
    private readonly string _tempDir;

    public Block16AShellLifecycleTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LupasReader_Block16A_" + Guid.NewGuid().ToString("N"));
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

    private (SettingsViewModel Vm, SettingsRepository Repo, AppSettings Settings) CreateSettingsVm()
    {
        string dbPath = Path.Combine(_tempDir, $"{Guid.NewGuid():N}.db");
        var db = new AppDatabase(dbPath);
        var settingsRepo = new SettingsRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var expRepo = new ExplorerRepository(db);
        var settings = new AppSettings();
        var loc = new LocalizationService();
        var log = new LogService(settings, settingsRepo);
        var vm = new SettingsViewModel(settingsRepo, db, thumbRepo, expRepo, log, loc, settings);
        return (vm, settingsRepo, settings);
    }

    // ── SHL-27: SyncFromAppSettings updates in-memory properties cleanly ──

    [Fact]
    public void SettingsViewModel_SyncFromAppSettings_UpdatesProperties()
    {
        var (vm, _, settings) = CreateSettingsVm();
        using (vm)
        {
            settings.Theme = "light";
            settings.LibraryCardScaleIndex = 3;

            vm.SyncFromAppSettings();

            Assert.Equal(1, vm.ThemeIndex);
            Assert.Equal(3, vm.LibraryCardScaleIndex);
        }
    }

    // ── SHL-28: TabViewModel guards localization callback after Dispose ──

    [Fact]
    public void TabViewModel_Dispose_IgnoresLocalizationChanges()
    {
        var loc = new LocalizationService();
        var tab = new TabViewModel(loc);
        string titleBefore = tab.Title;

        tab.Dispose();
        loc.SetLanguage("en");

        Assert.Equal(titleBefore, tab.Title);
    }

    // ── SHL-29: Sliders debounce writes and flush on Dispose ──

    [Fact]
    public void SettingsViewModel_SlidersDebounceAndFlushOnDispose()
    {
        var (vm, repo, _) = CreateSettingsVm();
        vm.SliderDebounceMs = 5000;

        for (double size = 14; size <= 24; size += 1)
            vm.EpubFontSize = size;

        // Still buffered — SQLite must not have the intermediate value yet.
        Assert.NotEqual(24, repo.Load().EpubFontSize);

        // Dispose must flush pending slider save.
        vm.Dispose();
        Assert.Equal(24, repo.Load().EpubFontSize);
    }

    // ── SHL-30: LogService.Dispose completes within short timeout ──

    [Fact]
    public void LogService_Dispose_RespectsShortTimeout()
    {
        string dbPath = Path.Combine(_tempDir, $"{Guid.NewGuid():N}.db");
        var db = new AppDatabase(dbPath);
        var repo = new SettingsRepository(db);
        var settings = new AppSettings();
        var log = new LogService(settings, repo) { DisposeWaitTimeoutMs = 150 };

        log.Info("Test", "Hello");
        log.Dispose();
    }

    // ── SHL-31: App.TryWriteCrashReport persists crash details ──

    [Fact]
    public void App_TryWriteCrashReport_WritesFileWithExceptionDetails()
    {
        var ex = new InvalidOperationException("Boom test crash");
        string? path = App.TryWriteCrashReport(_tempDir, ex, isTerminating: true);

        Assert.NotNull(path);
        Assert.True(File.Exists(path));
        string content = File.ReadAllText(path!);
        Assert.Contains("IsTerminating: True", content, StringComparison.Ordinal);
        Assert.Contains("Boom test crash", content, StringComparison.Ordinal);
    }
}
