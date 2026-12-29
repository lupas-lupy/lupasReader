using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.ViewModels;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 7 (Sección 7 — Biblioteca y Explorador):
/// - LIB-03: Refresh() síncrono interrumpiendo RefreshAsync() limpia IsLibraryLoading.
/// - LIB-04: ShowCardsGrid es false cuando IsEmpty, HasNoVisibleItems o IsLibraryLoading son true.
/// - LIB-05: ExplorerViewModel.Dispose ignora eventos de FileSystemWatcher y ProcessPendingFsChanges.
/// - LIB-06: Collage loader de colecciones fotografía sus rutas en UI thread y es thread-safe frente a Refresh().
/// </summary>
public sealed class Block7LibraryExplorerTests : IDisposable
{
    private readonly string _tempDir;

    public Block7LibraryExplorerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "lupas_block7_tests_" + Guid.NewGuid().ToString("N"));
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

    private (LibraryViewModel Library, LibraryRepository LibRepo, AppDatabase Db) CreateLibraryVm(string dbName)
    {
        var db = new AppDatabase(Path.Combine(_tempDir, dbName));
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var settings = new AppSettings();
        var loc = new LocalizationService();
        var log = new LogService(settings, settingsRepo);
        var vm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, log);
        return (vm, libRepo, db);
    }

    [Fact]
    public async Task LibraryViewModel_SyncRefreshInterruptingRefreshAsync_ClearsIsLibraryLoading()
    {
        var (vm, libRepo, _) = CreateLibraryVm("lib03.db");
        for (int i = 0; i < 10; i++)
            libRepo.TouchOpened(Path.Combine(_tempDir, $"c{i}.cbz"), 10, new ComicImageSettings());

        var asyncTask = vm.RefreshAsync();
        vm.Refresh();
        await asyncTask;

        Assert.False(vm.IsLibraryLoading);
    }

    [Fact]
    public void LibraryViewModel_ShowCardsGrid_IsFalseWhenEmptyOrHasNoVisibleItems()
    {
        var (vm, libRepo, _) = CreateLibraryVm("lib04.db");
        vm.Refresh();
        Assert.True(vm.IsEmpty);
        Assert.False(vm.ShowCardsGrid);

        var col = libRepo.CreateCollection("EmptyCol");
        vm.Refresh();
        Assert.False(vm.IsEmpty);
        Assert.True(vm.ShowCardsGrid);

        vm.EnterCollection(col.Id);
        Assert.True(vm.HasNoVisibleItems);
        Assert.False(vm.ShowCardsGrid);
    }

    [Fact]
    public void ExplorerViewModel_Dispose_IgnoresWatcherEventsAndProcessPendingFsChanges()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "lib05.db"));
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var expRepo = new ExplorerRepository(db);
        var settings = new AppSettings();
        var loc = new LocalizationService();
        var imgProc = new ImageProcessingService();
        var coverSvc = new ExplorerCoverService(imgProc);
        var log = new LogService(settings, settingsRepo);
        var expVm = new ExplorerViewModel(expRepo, libRepo, settingsRepo, coverSvc, imgProc, settings, loc, log);

        expVm.EnqueueWatcherChangeForTest(WatcherChangeTypes.Created, Path.Combine(_tempDir, "new.cbz"));
        expVm.Dispose();
        expVm.ProcessPendingFsChanges(); // no debe lanzar ni recargar
    }

    [Fact]
    public async Task LibraryViewModel_CollectionCollageLoader_ThreadSafeDuringConcurrentRefresh()
    {
        var (vm, libRepo, _) = CreateLibraryVm("lib06.db");
        var col = libRepo.CreateCollection("Series");
        byte[] cover = [1, 2, 3, 4];
        for (int i = 0; i < 6; i++)
        {
            string fp = Path.Combine(_tempDir, $"vol{i}.cbz");
            libRepo.TouchOpened(fp, 20, new ComicImageSettings());
            libRepo.UpdateCover(fp, cover);
            libRepo.SetItemCollection(fp, col.Id);
        }
        vm.Refresh();

        var fetcher = vm.CreateAutoPreviewCoverFetcher(col.Id);
        var loaderTask = Task.Run(() =>
        {
            for (int i = 0; i < 20; i++)
            {
                var covers = fetcher();
                Assert.NotEmpty(covers);
            }
        });
        for (int i = 0; i < 20; i++)
            vm.Refresh();

        await loaderTask;
    }
}
