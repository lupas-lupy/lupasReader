using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.ViewModels;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// UI-01: las acciones del menú contextual (favoritos, estado de lectura,
/// mover a colección) tienen variantes async que sacan las escrituras SQLite
/// del hilo de la UI y refrescan con RefreshAsync.
/// </summary>
public sealed class LibraryAsyncBatchActionsTests : IDisposable
{
    private readonly string _tempDir;

    public LibraryAsyncBatchActionsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_AsyncBatch_{Guid.NewGuid():N}");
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

    [Fact]
    public async Task SetReadingStateForPathsAsync_UpdatesDbAndRebuiltCards()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "state_async.db"));
        var repo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        var vm = new LibraryViewModel(repo, settingsRepo, settings, loc, log: null!);

        string f1 = Path.Combine(_tempDir, "1.cbz");
        File.WriteAllText(f1, "x");
        repo.TouchOpened(f1, 1, new ComicImageSettings());
        vm.Refresh();

        await vm.SetReadingStateForPathsAsync([f1], LibraryReadingState.Read);

        Assert.Equal(LibraryReadingState.Read, repo.GetByPath(f1)!.ReadingState);
        var card = Assert.Single(vm.DisplayItems.OfType<LibraryCardViewModel>());
        Assert.Equal(LibraryReadingState.Read, card.ReadingState);
    }

    [Fact]
    public async Task MovePathsToCollectionAsync_MovesDbAndHidesItemAtRoot()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "move_async.db"));
        var repo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        var vm = new LibraryViewModel(repo, settingsRepo, settings, loc, log: null!);

        var col = repo.CreateCollection("Destino");
        string f1 = Path.Combine(_tempDir, "1.cbz");
        File.WriteAllText(f1, "x");
        repo.TouchOpened(f1, 1, new ComicImageSettings());
        vm.Refresh();
        Assert.Single(vm.DisplayItems.OfType<LibraryCardViewModel>());

        await vm.MovePathsToCollectionAsync([f1], col.Id);

        Assert.Equal(col.Id, repo.GetByPath(f1)!.CollectionId);
        // En raíz se ocultan los ítems que pertenecen a una colección.
        Assert.Empty(vm.DisplayItems.OfType<LibraryCardViewModel>());
    }
}