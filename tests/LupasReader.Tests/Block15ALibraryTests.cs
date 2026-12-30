using System.IO;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.ViewModels;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 15A — Biblioteca:
/// LIB-07, LIB-10, LIB-11, LIB-12, LIB-15, LIB-19.
/// </summary>
public sealed class Block15ALibraryTests : IDisposable
{
    private readonly string _tempDir;

    public Block15ALibraryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LupasReader_Block15A_" + Guid.NewGuid().ToString("N"));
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

    private (LibraryViewModel Vm, LibraryRepository LibRepo, SettingsRepository SettingsRepo, AppSettings Settings) CreateVm()
    {
        string dbPath = Path.Combine(_tempDir, $"{Guid.NewGuid():N}.db");
        var db = new AppDatabase(dbPath);
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = new AppSettings();
        var loc = new LocalizationService();
        var log = new LogService(settings, settingsRepo);
        var vm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, log);
        return (vm, libRepo, settingsRepo, settings);
    }

    // ── LIB-07: CardScaleIndex assignment persists and raises CardScaleChanged ──

    [Fact]
    public void CardScaleIndex_PersistsAndRaisesEvent_AndRespectsSuppressFlag()
    {
        var (vm, _, settingsRepo, settings) = CreateVm();
        using (vm)
        {
            int raised = 0;
            vm.CardScaleChanged += () => raised++;

            // Direct binding update (ComboBox SelectedIndex)
            vm.CardScaleIndex = 2;
            Assert.Equal(2, settings.LibraryCardScaleIndex);
            Assert.Equal(2, settingsRepo.Load().LibraryCardScaleIndex);
            Assert.Equal(1, raised);

            // Non-persisting update must not persist or notify
            vm.SetCardScaleIndex(0, persist: false);
            Assert.Equal(0, vm.CardScaleIndex);
            Assert.Equal(2, settings.LibraryCardScaleIndex);
            Assert.Equal(1, raised);
        }
    }

    // ── LIB-11: Deleting collection with child subcollections requires confirmation ──

    [Fact]
    public void RequestDeleteCollection_WithSubcollectionsAndNoDirectItems_RequiresConfirmation()
    {
        var (vm, libRepo, _, _) = CreateVm();
        using (vm)
        {
            var parent = libRepo.CreateCollection("Parent");
            libRepo.CreateCollection("Child", parent.Id);
            vm.Refresh();

            vm.RequestDeleteCollection(parent.Id);

            Assert.True(vm.IsDeleteCollectionDialogOpen);
            Assert.Contains(libRepo.GetAllCollections(), c => c.Id == parent.Id);
        }
    }

    // ── LIB-12: Drag validation uses top-level collections (no-op parent+child to root) ──

    [Fact]
    public void CanDropSelectionOnCollection_ParentAndChildAlreadyAtRoot_ReturnsFalse()
    {
        var (vm, libRepo, _, _) = CreateVm();
        using (vm)
        {
            var parent = libRepo.CreateCollection("Parent");
            var child = libRepo.CreateCollection("Child", parent.Id);
            vm.Refresh();

            // Parent is already at root (null). Dragging parent+child to root is a no-op.
            bool canDrop = vm.CanDropSelectionOnCollection([], [parent.Id, child.Id], targetCollectionId: null);
            Assert.False(canDrop);
        }
    }

    // ── LIB-15: Dispose stops search debounce cleanly ──

    [Fact]
    public void Dispose_AfterSearchQueryChange_DoesNotThrow()
    {
        var (vm, _, _, _) = CreateVm();
        vm.SearchDebounceMs = 200;
        vm.SearchQuery = "batman";
        vm.Dispose();
        // Second dispose is safe no-op
        vm.Dispose();
    }

    // ── LIB-19: CoverPickerRows chunks accurately without Skip/Take ──

    [Fact]
    public void BeginPickCoverFromItem_ChunksItemsIntoRowsOfExpectedWidth()
    {
        var (vm, libRepo, _, _) = CreateVm();
        using (vm)
        {
            var col = libRepo.CreateCollection("Comics");
            for (int i = 0; i < 11; i++)
            {
                string path = Path.Combine(_tempDir, $"comic_{i:D2}.cbz");
                File.WriteAllBytes(path, [1, 2, 3]);
                libRepo.UpdateProgress(path, 0, 10);
                libRepo.UpdateCover(path, [0x89, 0x50, 0x4E, 0x47]);
                libRepo.SetItemsCollection([path], col.Id);
            }
            vm.Refresh();

            vm.BeginPickCoverFromItem(col.Id);

            Assert.True(vm.IsCoverPickerOpen);
            Assert.Equal(11, vm.CoverPickerItems.Count);
            Assert.Equal(11, vm.CoverPickerRows.Sum(r => r.Count));
            Assert.All(vm.CoverPickerRows.Take(vm.CoverPickerRows.Count - 1),
                r => Assert.Equal(LibraryViewModel.CoverPickerColumnsPerRow, r.Count));
        }
    }
}
