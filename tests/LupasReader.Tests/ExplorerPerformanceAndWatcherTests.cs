using System.IO.Compression;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.ViewModels;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class ExplorerPerformanceAndWatcherTests : IDisposable
{
    private readonly string _tempDir;

    public ExplorerPerformanceAndWatcherTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_ExpPerfTests_{Guid.NewGuid():N}");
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
            // Ignorar errores de limpieza de SQLite en Windows.
        }
    }

    private (ExplorerViewModel Vm, LibraryRepository LibRepo, LocalizationService Loc) CreateHarness(string dbName)
    {
        var db = new AppDatabase(Path.Combine(_tempDir, dbName));
        var explorerRepo = new ExplorerRepository(db);
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var imgSvc = new ImageProcessingService();
        var coverSvc = new ExplorerCoverService(imgSvc);
        var vm = new ExplorerViewModel(explorerRepo, libRepo, settingsRepo, coverSvc, imgSvc, settings, loc)
        {
            AutoLoadIncrementalCovers = false
        };
        return (vm, libRepo, loc);
    }

    private static string CreateValidCbz(string dir, string name)
    {
        string path = Path.Combine(dir, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("001.png");
        using var entryStream = entry.Open();
        using var bmp = new SKBitmap(16, 24);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.DarkSlateBlue);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        data.SaveTo(entryStream);
        return path;
    }

    [Fact]
    public void Dispose_UnsubscribesLocalizationPropertyChanged()
    {
        var (vm, _, loc) = CreateHarness("dispose_loc.db");
        vm.QuickAccess.Clear();

        vm.Dispose();
        loc.SetLanguage("en");

        Assert.Empty(vm.QuickAccess);
    }

    [Fact]
    public void LibraryCache_ReusesCachedSnapshotAndInvalidatesOnRefresh()
    {
        var (vm, libRepo, _) = CreateHarness("lib_cache.db");
        var folder = Path.Combine(_tempDir, "BooksDir");
        Directory.CreateDirectory(folder);
        var filePath = CreateValidCbz(folder, "01.cbz");

        vm.NavigateTo(folder, recordHistory: false);
        vm.EnqueueWatcherChangeForTest(WatcherChangeTypes.Created, filePath);
        vm.ProcessPendingFsChanges();

        var item = Assert.Single(vm.Files);
        Assert.False(item.IsInLibrary);

        // Escribir directamente en la BD sin invalidar caché: RefreshQuickAccess no re-lee
        libRepo.TouchOpened(filePath, 10, new ComicImageSettings());
        vm.RefreshQuickAccess();
        Assert.DoesNotContain(vm.QuickAccess, q => string.Equals(q.FolderPath, folder, StringComparison.OrdinalIgnoreCase));

        // Al invalidar y refrescar badges se actualiza tanto el badge como el acceso rápido
        vm.RefreshLibraryBadges();
        Assert.True(item.IsInLibrary);
        Assert.Contains(vm.QuickAccess, q => string.Equals(q.FolderPath, folder, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task RefreshLibraryBadgesAsync_AppliesBadgesAndQuickAccess()
    {
        // PERF-08: la variante async aplica el mismo resultado que la sync
        // (snapshot SQLite y Directory.Exists fuera del hilo de la UI).
        var (vm, libRepo, _) = CreateHarness("lib_cache_async.db");
        var folder = Path.Combine(_tempDir, "BooksDirAsync");
        Directory.CreateDirectory(folder);
        var filePath = CreateValidCbz(folder, "01.cbz");

        vm.NavigateTo(folder, recordHistory: false);
        vm.EnqueueWatcherChangeForTest(WatcherChangeTypes.Created, filePath);
        vm.ProcessPendingFsChanges();

        var item = Assert.Single(vm.Files);
        Assert.False(item.IsInLibrary);

        libRepo.TouchOpened(filePath, 10, new ComicImageSettings());
        await vm.RefreshLibraryBadgesAsync();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs(); // aplica el QuickAccess posteado

        Assert.True(item.IsInLibrary);
        Assert.Contains(vm.QuickAccess, q => string.Equals(q.FolderPath, folder, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task InvalidateLibraryCache_WarmsSnapshotInBackground()
    {
        // PERF-09: al invalidar, el snapshot se precalienta en background sin
        // necesidad de ninguna llamada desde la UI.
        var (vm, libRepo, _) = CreateHarness("cache_warm.db");
        var folder = Path.Combine(_tempDir, "WarmDir");
        Directory.CreateDirectory(folder);
        CreateValidCbz(folder, "01.cbz");
        libRepo.TouchOpened(Path.Combine(folder, "01.cbz"), 1, new ComicImageSettings());

        vm.InvalidateLibraryCache();

        // El precalentamiento es fire-and-forget: bajo saturación del thread pool
        // puede completarse antes de cualquier assert (carrera) o encolarse
        // varios segundos. Re-disparamos cada 2 s si sigue frío.
        var deadline = DateTime.UtcNow.AddSeconds(30);
        var nextRedispatch = DateTime.UtcNow.AddSeconds(2);
        while (!vm.IsLibraryCacheWarm && DateTime.UtcNow < deadline)
        {
            if (DateTime.UtcNow >= nextRedispatch)
            {
                vm.InvalidateLibraryCache();
                nextRedispatch = DateTime.UtcNow.AddSeconds(2);
            }
            await Task.Delay(50);
        }

        Assert.True(vm.IsLibraryCacheWarm); // precalentado en background
    }

    [Fact]
    public void IncrementalWatcher_IgnoresUnsupportedFilesAndPreservesSelectionAcrossCreateRenameDelete()
    {
        var (vm, _, _) = CreateHarness("inc_watcher.db");
        var folder = Path.Combine(_tempDir, "SeriesDir");
        Directory.CreateDirectory(folder);
        var f1 = CreateValidCbz(folder, "01_first.cbz");
        var f2 = CreateValidCbz(folder, "02_second.cbz");

        vm.NavigateTo(folder, recordHistory: false);
        vm.EnqueueWatcherChangeForTest(WatcherChangeTypes.Created, f1);
        vm.EnqueueWatcherChangeForTest(WatcherChangeTypes.Created, f2);
        vm.ProcessPendingFsChanges();

        Assert.Equal(2, vm.Files.Count);
        var firstItem = vm.Files.Single(f => f.FilePath == f1);
        firstItem.IsSelected = true;

        // 1. Fichero no soportado: ignorado, selección intacta
        var tmpFile = Path.Combine(folder, "download.tmp");
        File.WriteAllText(tmpFile, "temp");
        vm.EnqueueWatcherChangeForTest(WatcherChangeTypes.Created, tmpFile);
        vm.ProcessPendingFsChanges();
        Assert.Equal(2, vm.Files.Count);
        Assert.True(firstItem.IsSelected);

        // 2. Creación de un tercer cómic: añadido sin perder selección
        var f3 = CreateValidCbz(folder, "03_third.cbz");
        vm.EnqueueWatcherChangeForTest(WatcherChangeTypes.Created, f3);
        vm.ProcessPendingFsChanges();
        Assert.Equal(3, vm.Files.Count);
        Assert.True(firstItem.IsSelected);

        // 3. Renombrado del segundo cómic: reemplazado sin perder selección
        var f2Renamed = Path.Combine(folder, "02_renamed.cbz");
        File.Move(f2, f2Renamed);
        vm.EnqueueWatcherChangeForTest(WatcherChangeTypes.Renamed, f2Renamed, f2);
        vm.ProcessPendingFsChanges();
        Assert.Equal(3, vm.Files.Count);
        Assert.DoesNotContain(vm.Files, f => f.FilePath == f2);
        Assert.Contains(vm.Files, f => f.FilePath == f2Renamed);
        Assert.True(firstItem.IsSelected);

        // 4. Borrado del tercer cómic: eliminado sin perder selección
        File.Delete(f3);
        vm.EnqueueWatcherChangeForTest(WatcherChangeTypes.Deleted, f3);
        vm.ProcessPendingFsChanges();
        Assert.Equal(2, vm.Files.Count);
        Assert.DoesNotContain(vm.Files, f => f.FilePath == f3);
        Assert.True(firstItem.IsSelected);
    }

    [Fact]
    public void SearchQuery_HasDefaultDebounceAndFiltersProperly()
    {
        var (vm, _, _) = CreateHarness("search_debounce.db");
        Assert.Equal(180, vm.SearchDebounceMs);

        var folder = Path.Combine(_tempDir, "SearchDir");
        Directory.CreateDirectory(folder);
        var f1 = CreateValidCbz(folder, "Alpha.cbz");
        var f2 = CreateValidCbz(folder, "Beta.cbz");

        vm.NavigateTo(folder, recordHistory: false);
        vm.EnqueueWatcherChangeForTest(WatcherChangeTypes.Created, f1);
        vm.EnqueueWatcherChangeForTest(WatcherChangeTypes.Created, f2);
        vm.ProcessPendingFsChanges();
        Assert.Equal(2, vm.Files.Count);

        vm.SearchDebounceMs = 0;
        vm.SearchQuery = "Alpha";
        Assert.Single(vm.Files);
        Assert.Equal("Alpha.cbz", vm.Files[0].Name);

        vm.SearchQuery = "";
        Assert.Equal(2, vm.Files.Count);
    }

    [Fact]
    public void FolderPreviewDecodeWidth_IsSizedForCollage()
    {
        Assert.Equal(260, ExplorerViewModel.FolderPreviewDecodeWidth);
    }

    [Fact]
    public void PrioritizeFolderPreview_IgnoresParentAndAlreadyLoadedFolders()
    {
        var (vm, _, _) = CreateHarness("folder_priority.db");

        var parent = new ExplorerFolderItemViewModel(_tempDir, "..", DateTime.MinValue, isBookmarked: false, isParentEntry: true);
        var loaded = new ExplorerFolderItemViewModel(Path.Combine(_tempDir, "Loaded"), "Loaded", DateTime.UtcNow, isBookmarked: false)
        {
            PreviewQueuedOrLoaded = true
        };
        var normal = new ExplorerFolderItemViewModel(Path.Combine(_tempDir, "Normal"), "Normal", DateTime.UtcNow, isBookmarked: false);

        vm.PrioritizeFolderPreview(parent);
        vm.PrioritizeFolderPreview(loaded);
        vm.PrioritizeFolderPreview(normal);

        Assert.False(normal.PreviewQueuedOrLoaded);
        Assert.True(loaded.PreviewQueuedOrLoaded);
    }
}
