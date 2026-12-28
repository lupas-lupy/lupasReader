using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.ViewModels;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// PERF-05: la búsqueda de la biblioteca tiene debounce (como el Explorador) y el
/// troceado de filas del grid es O(n) en vez de O(n²).
/// </summary>
public sealed class LibrarySearchPerfTests : IDisposable
{
    private readonly string _tempDir;

    public LibrarySearchPerfTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_SearchPerf_{Guid.NewGuid():N}");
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
        catch
        {
            // Ignorar errores de limpieza en Windows.
        }
    }

    private LibraryViewModel CreateVmWithThreeItems(string dbName)
    {
        var db = new AppDatabase(Path.Combine(_tempDir, dbName));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        var vm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, log: null!);

        for (int i = 0; i < 3; i++)
        {
            string[] names = ["alpha.cbz", "beta.cbz", "gamma.cbz"];
            string f = Path.Combine(_tempDir, names[i]);
            File.WriteAllText(f, "dummy");
            libRepo.TouchOpened(f, 1, new ComicImageSettings());
        }
        vm.Refresh();
        return vm;
    }

    [Fact]
    public void SearchQuery_DefaultDebounceMatchesExplorer()
    {
        using var vm = CreateVmWithThreeItems("debounce_default.db");
        Assert.Equal(180, vm.SearchDebounceMs);
    }

    [Fact]
    public void SearchQuery_BurstTriggersSingleDebouncedRebuild()
    {
        using var vm = CreateVmWithThreeItems("debounce_burst.db");
        vm.SearchDebounceMs = 5000; // sin riesgo de que el tick real dispare durante el test

        vm.Refresh();
        Assert.Equal(3, vm.DisplayItems.Count);
        int before = vm.DisplayRebuildCount;

        // Ráfaga de teclas: nada de reconstrucciones inmediatas.
        vm.SearchQuery = "a";
        vm.SearchQuery = "al";
        vm.SearchQuery = "alp";
        vm.SearchQuery = "alpha";
        Assert.Equal(before, vm.DisplayRebuildCount);

        // Al "calmarse" (flush), una única rebuild con el filtro aplicado.
        vm.FlushSearchDebounce();
        Assert.Equal(before + 1, vm.DisplayRebuildCount);
        Assert.Single(vm.DisplayItems); // solo alpha coincide
    }

    [Fact]
    public void SearchQuery_ClearAndZeroMs_AreImmediate()
    {
        using var vm = CreateVmWithThreeItems("debounce_immediate.db");

        vm.SearchDebounceMs = 0;
        int before = vm.DisplayRebuildCount;

        vm.SearchQuery = "beta";
        Assert.Equal(before + 1, vm.DisplayRebuildCount); // inmediato con debounce 0
        Assert.Single(vm.DisplayItems);

        vm.SearchQuery = ""; // borrar búsqueda: inmediato siempre
        Assert.Equal(before + 2, vm.DisplayRebuildCount);
        Assert.Equal(3, vm.DisplayItems.Count);
    }

    [Fact]
    public void DisplayRows_ChunkingIsOrderPreservingWithPartialLastRow()
    {
        using var vm = CreateVmWithThreeItems("rows_chunking.db");

        vm.ColumnsPerRow = 2;
        Assert.Equal([2, 1], vm.DisplayRows.Select(r => r.Count).ToArray()); // 3 ítems, fila final parcial
        Assert.Equal(vm.DisplayItems, vm.DisplayRows.SelectMany(r => r).ToList());

        vm.ColumnsPerRow = 6;
        Assert.Equal([3], vm.DisplayRows.Select(r => r.Count).ToArray());
    }
}