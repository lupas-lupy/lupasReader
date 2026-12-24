using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.ViewModels;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LupasReader.Tests;

public sealed class LibAndExplHighFixesTests : IDisposable
{
    private readonly string _tempDir;

    public LibAndExplHighFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_LibExplHigh_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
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

    private (LibraryViewModel Lib, LibraryRepository Repo, LocalizationService Loc, AppDatabase Db) CreateLibraryVm(string dbName)
    {
        var db = new AppDatabase(Path.Combine(_tempDir, dbName));
        var repo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var lib = new LibraryViewModel(repo, settingsRepo, settings, loc, log: null!);
        return (lib, repo, loc, db);
    }

    // ═══════════════════════════════════════════════════════════════
    // LIB-01: RebuildDisplayItems clears DisplayRows when empty
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void LibraryViewModel_RebuildDisplayItems_ClearsDisplayRowsWhenEmptied()
    {
        var (lib, repo, _, _) = CreateLibraryVm("lib01.db");
        string p1 = Path.Combine(_tempDir, "a.cbz");
        File.WriteAllBytes(p1, [1]);
        repo.TouchOpened(p1, 10, new ComicImageSettings());
        lib.Refresh();

        Assert.NotEmpty(lib.DisplayItems);
        Assert.NotEmpty(lib.DisplayRows);

        lib.ClearAll();
        Assert.True(lib.IsEmpty);
        Assert.Empty(lib.DisplayItems);
        Assert.Empty(lib.DisplayRows);
    }

    // ═══════════════════════════════════════════════════════════════
    // LIB-02: Tri-state multi-item tag editing preserves partial tags
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void LibraryViewModel_MultiItemTagEdit_PreservesIndeterminatePartialTags()
    {
        var (lib, repo, _, _) = CreateLibraryVm("lib02.db");
        string p1 = Path.Combine(_tempDir, "b1.cbz");
        string p2 = Path.Combine(_tempDir, "b2.cbz");
        File.WriteAllBytes(p1, [1]);
        File.WriteAllBytes(p2, [2]);
        repo.TouchOpened(p1, 10, new ComicImageSettings());
        repo.TouchOpened(p2, 10, new ComicImageSettings());
        repo.SetItemTags(p1, ["Shared", "OnlyFirst"]);
        repo.SetItemTags(p2, ["Shared"]);
        lib.Refresh();

        lib.BeginManageTags([p1, p2]);

        var sharedChoice = Assert.Single(lib.TagChoices, t => t.Name == "Shared");
        var partialChoice = Assert.Single(lib.TagChoices, t => t.Name == "OnlyFirst");
        Assert.True(sharedChoice.IsChecked);
        Assert.Null(partialChoice.IsChecked);
        Assert.True(partialChoice.IsThreeState);

        // Save without touching partial tag; add a new tag.
        lib.NewTagInput = "AddedToBoth";
        lib.ConfirmTags();

        var e1 = repo.GetByPath(p1)!;
        var e2 = repo.GetByPath(p2)!;
        Assert.Contains("Shared", e1.Tags);
        Assert.Contains("OnlyFirst", e1.Tags);
        Assert.Contains("AddedToBoth", e1.Tags);
        Assert.Contains("Shared", e2.Tags);
        Assert.DoesNotContain("OnlyFirst", e2.Tags);
        Assert.Contains("AddedToBoth", e2.Tags);
    }

    // ═══════════════════════════════════════════════════════════════
    // LIB-03: SelectByDelta extends using _focusedIndex
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void LibraryViewModel_SelectByDelta_ExtendsMultipleStepsWithShift()
    {
        var (lib, repo, _, _) = CreateLibraryVm("lib03.db");
        for (int i = 0; i < 5; i++)
        {
            string p = Path.Combine(_tempDir, $"c{i}.cbz");
            File.WriteAllBytes(p, [(byte)i]);
            repo.TouchOpened(p, 10, new ComicImageSettings());
        }
        lib.Refresh();
        Assert.Equal(5, lib.DisplayItems.Count);

        lib.HandleItemClick(lib.DisplayItems[0], ctrl: false, shift: false);
        Assert.Equal(1, lib.SelectedCount);

        int idx1 = lib.SelectByDelta(1, extendSelection: true);
        int idx2 = lib.SelectByDelta(1, extendSelection: true);
        int idx3 = lib.SelectByDelta(1, extendSelection: true);
        Assert.Equal(1, idx1);
        Assert.Equal(2, idx2);
        Assert.Equal(3, idx3);
        Assert.Equal(4, lib.SelectedCount);

        // Shrinking back one step keeps 3 selected.
        int idxBack = lib.SelectByDelta(-1, extendSelection: true);
        Assert.Equal(2, idxBack);
        Assert.Equal(3, lib.SelectedCount);
    }

    // ═══════════════════════════════════════════════════════════════
    // LIB-04: DeleteCollectionsNow handles exceptions gracefully
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void LibraryViewModel_DeleteCollection_ReportsToastOnValidAndHandlesNullLog()
    {
        var (lib, repo, loc, _) = CreateLibraryVm("lib04.db");
        string? toast = null;
        lib.ToastRequested += msg => toast = msg;

        var col = repo.CreateCollection("Temp");
        lib.Refresh();
        lib.RequestDeleteCollection(col.Id);

        Assert.Equal(loc["toast.collectionDeleted"], toast);
        Assert.Empty(repo.GetAllCollections());
    }

    // ═══════════════════════════════════════════════════════════════
    // EXPL-02: SelectFolder / OpenSelectedFolder aligns with FilteredFolders
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void ExplorerViewModel_SelectFolderAndOpenSelectedFolder_UsesFilteredIndex()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "expl02.db"));
        var expRepo = new ExplorerRepository(db);
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var imgProc = new ImageProcessingService();
        var loc = new LocalizationService();
        using var vm = new ExplorerViewModel(expRepo, libRepo, settingsRepo, new ExplorerCoverService(imgProc), imgProc, settings, loc);

        string root = Path.Combine(_tempDir, "exp_root");
        string alpha = Path.Combine(root, "Alpha");
        string beta = Path.Combine(root, "Beta");
        string gamma = Path.Combine(root, "Gamma");
        Directory.CreateDirectory(alpha);
        Directory.CreateDirectory(beta);
        Directory.CreateDirectory(gamma);

        vm.NavigateTo(root);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (vm.FilteredFolders.Count < 3 && DateTime.UtcNow < deadline)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            System.Threading.Thread.Sleep(15);
        }
        Assert.True(vm.Folders.Count >= 4); // ".." + 3 subfolders
        Assert.Equal(3, vm.FilteredFolders.Count);

        // Select Alpha (Folders index 1 because of "..", FilteredFolders index 0).
        var alphaVm = vm.FilteredFolders.Single(f => f.Name == "Alpha");
        vm.SelectFolder(alphaVm);
        Assert.Equal(0, vm.FocusedFolderIndex);

        vm.OpenSelectedFolder();
        Assert.Equal(Path.GetFullPath(alpha), Path.GetFullPath(vm.CurrentPath));
    }
}
