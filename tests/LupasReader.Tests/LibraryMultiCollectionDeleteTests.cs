using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.ViewModels;
using Xunit;

namespace LupasReader.Tests;

public sealed class LibraryMultiCollectionDeleteTests : IDisposable
{
    private readonly string _tempDir;

    public LibraryMultiCollectionDeleteTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_MultiDelTests_{Guid.NewGuid():N}");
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

    private (LibraryViewModel Vm, LibraryRepository Repo, LocalizationService Loc) CreateHarness(string dbName)
    {
        var db = new AppDatabase(Path.Combine(_tempDir, dbName));
        var repo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        var vm = new LibraryViewModel(repo, settingsRepo, settings, loc, null!);
        return (vm, repo, loc);
    }

    private string AddItem(LibraryRepository repo, string name, long? collectionId)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllText(path, name);
        repo.TouchOpened(path, 10, new ComicImageSettings());
        if (collectionId.HasValue)
            repo.SetItemCollection(path, collectionId.Value);
        return path;
    }

    [Fact]
    public void RequestDeleteCollections_AllEmpty_DeletesImmediatelyWithoutDialog()
    {
        var (vm, repo, loc) = CreateHarness("empty_multi.db");
        var c1 = repo.CreateCollection("Empty1");
        var c2 = repo.CreateCollection("Empty2");
        vm.Refresh();

        string? toast = null;
        vm.ToastRequested += msg => toast = msg;

        vm.RequestDeleteCollections([c1.Id, c2.Id]);

        Assert.False(vm.IsDeleteCollectionDialogOpen);
        Assert.Empty(repo.GetAllCollections());
        Assert.Equal(loc.Translate("toast.collectionsDeleted", ("count", 2)), toast);
    }

    [Fact]
    public void RequestDeleteCollections_InRoot_ShowsRootWarningAndMovesItemsToRoot()
    {
        var (vm, repo, loc) = CreateHarness("root_multi.db");
        var c1 = repo.CreateCollection("RootA");
        var c2 = repo.CreateCollection("RootB");
        var f1 = AddItem(repo, "a.cbz", c1.Id);
        var f2 = AddItem(repo, "b.cbz", c2.Id);
        vm.Refresh();

        vm.RequestDeleteCollections([c1.Id, c2.Id]);

        Assert.True(vm.IsDeleteCollectionDialogOpen);
        Assert.Equal(loc.Translate("library.deleteCollectionsConfirmRoot", ("count", 2)), vm.DeleteCollectionPrompt);

        vm.ConfirmDeleteCollection();

        Assert.False(vm.IsDeleteCollectionDialogOpen);
        Assert.Empty(repo.GetAllCollections());
        Assert.Null(repo.GetByPath(f1)!.CollectionId);
        Assert.Null(repo.GetByPath(f2)!.CollectionId);
    }

    [Fact]
    public void RequestDeleteCollections_SameParent_ShowsParentWarningAndMovesItemsToParent()
    {
        var (vm, repo, loc) = CreateHarness("same_parent_multi.db");
        var parent = repo.CreateCollection("Manga");
        var c1 = repo.CreateCollection("Shonen", parent.Id);
        var c2 = repo.CreateCollection("Seinen", parent.Id);
        var f1 = AddItem(repo, "s1.cbz", c1.Id);
        var f2 = AddItem(repo, "s2.cbz", c2.Id);
        vm.Refresh();

        vm.RequestDeleteCollections([c1.Id, c2.Id]);

        Assert.True(vm.IsDeleteCollectionDialogOpen);
        Assert.Equal(
            loc.Translate("library.deleteCollectionsConfirmParent", ("count", 2), ("parent", "Manga")),
            vm.DeleteCollectionPrompt);

        vm.ConfirmDeleteCollection();

        Assert.Equal(parent.Id, repo.GetByPath(f1)!.CollectionId);
        Assert.Equal(parent.Id, repo.GetByPath(f2)!.CollectionId);
        Assert.Single(repo.GetAllCollections());
    }

    [Fact]
    public void RequestDeleteCollections_DifferentParents_ShowsMixedParentWarningAndMovesItemsToEachParent()
    {
        var (vm, repo, loc) = CreateHarness("mixed_parent_multi.db");
        var p1 = repo.CreateCollection("P1");
        var p2 = repo.CreateCollection("P2");
        var c1 = repo.CreateCollection("C1", p1.Id);
        var c2 = repo.CreateCollection("C2", p2.Id);
        var f1 = AddItem(repo, "m1.cbz", c1.Id);
        var f2 = AddItem(repo, "m2.cbz", c2.Id);
        vm.Refresh();

        vm.RequestDeleteCollections([c1.Id, c2.Id]);

        Assert.True(vm.IsDeleteCollectionDialogOpen);
        Assert.Equal(loc.Translate("library.deleteCollectionsConfirmMixedParent", ("count", 2)), vm.DeleteCollectionPrompt);

        vm.ConfirmDeleteCollection();

        Assert.Equal(p1.Id, repo.GetByPath(f1)!.CollectionId);
        Assert.Equal(p2.Id, repo.GetByPath(f2)!.CollectionId);
        Assert.Equal(2, repo.GetAllCollections().Count);
    }

    [Fact]
    public void RequestDeleteCollectionsWithItems_DoubleConfirm_DeletesSubtreesAndAvoidsDoubleCountingNestedSelection()
    {
        var (vm, repo, loc) = CreateHarness("with_items_nested.db");
        var parent = repo.CreateCollection("Parent");
        var selectedChild = repo.CreateCollection("SelectedChild", parent.Id);
        var unselectedGrandChild = repo.CreateCollection("UnselectedGrand", selectedChild.Id);
        var other = repo.CreateCollection("Other");
        var surviving = repo.CreateCollection("Surviving");

        AddItem(repo, "p.cbz", parent.Id);
        AddItem(repo, "c.cbz", selectedChild.Id);
        AddItem(repo, "g.cbz", unselectedGrandChild.Id);
        AddItem(repo, "o.cbz", other.Id);
        var survivingFile = AddItem(repo, "keep.cbz", surviving.Id);
        vm.Refresh();

        string? toast = null;
        vm.ToastRequested += msg => toast = msg;

        // Seleccionar parent + selectedChild + other (3 seleccionadas):
        // Solo unselectedGrandChild es subcolección no seleccionada (1 subcolección),
        // y son 4 elementos en total (sin contar doble selectedChild ni unselectedGrand).
        vm.RequestDeleteCollectionsWithItems([parent.Id, selectedChild.Id, other.Id]);

        Assert.True(vm.IsDeleteWithItemsDialogOpen);
        string expectedContents = $"{loc["library.delSubColsOne"]} {loc.Translate("library.delItems", ("count", 4))}";
        Assert.Equal(
            loc.Translate("library.deleteCollectionsWithItemsConfirm", ("count", 3), ("contents", expectedContents)),
            vm.DeleteWithItemsPrompt);

        vm.ConfirmDeleteWithItems();
        Assert.False(vm.IsDeleteWithItemsDialogOpen);
        Assert.True(vm.IsDeleteWithItemsFinalDialogOpen);
        Assert.Equal(loc["library.deleteWithItemsFinalConfirm"], vm.DeleteWithItemsFinalPrompt);

        vm.ConfirmDeleteWithItemsFinal();
        Assert.False(vm.IsDeleteWithItemsFinalDialogOpen);
        Assert.Equal(loc.Translate("toast.collectionsDeleted", ("count", 3)), toast);

        var remainingCol = Assert.Single(repo.GetAllCollections());
        Assert.Equal(surviving.Id, remainingCol.Id);
        var remainingItem = Assert.Single(repo.GetAll());
        Assert.Equal(survivingFile, remainingItem.FilePath);
    }

    [Fact]
    public void RequestDeleteCollectionsWithItems_AllEmpty_DeletesImmediatelyWithoutDialog()
    {
        var (vm, repo, loc) = CreateHarness("with_items_empty.db");
        var c1 = repo.CreateCollection("E1");
        var c2 = repo.CreateCollection("E2");
        vm.Refresh();

        string? toast = null;
        vm.ToastRequested += msg => toast = msg;

        vm.RequestDeleteCollectionsWithItems([c1.Id, c2.Id]);

        Assert.False(vm.IsDeleteWithItemsDialogOpen);
        Assert.False(vm.IsDeleteWithItemsFinalDialogOpen);
        Assert.Empty(repo.GetAllCollections());
        Assert.Equal(loc.Translate("toast.collectionsDeleted", ("count", 2)), toast);
    }

    [Fact]
    public void CancelDeleteDialogs_LeavesCollectionsAndItemsIntact()
    {
        var (vm, repo, _) = CreateHarness("cancel_multi.db");
        var c1 = repo.CreateCollection("Keep1");
        var c2 = repo.CreateCollection("Keep2");
        AddItem(repo, "k1.cbz", c1.Id);
        AddItem(repo, "k2.cbz", c2.Id);
        vm.Refresh();

        vm.RequestDeleteCollections([c1.Id, c2.Id]);
        Assert.True(vm.IsDeleteCollectionDialogOpen);
        vm.CancelDeleteCollection();
        Assert.False(vm.IsDeleteCollectionDialogOpen);

        vm.RequestDeleteCollectionsWithItems([c1.Id, c2.Id]);
        Assert.True(vm.IsDeleteWithItemsDialogOpen);
        vm.CancelDeleteWithItems();
        Assert.False(vm.IsDeleteWithItemsDialogOpen);

        vm.RequestDeleteCollectionsWithItems([c1.Id, c2.Id]);
        vm.ConfirmDeleteWithItems();
        Assert.True(vm.IsDeleteWithItemsFinalDialogOpen);
        vm.CancelDeleteWithItemsFinal();
        Assert.False(vm.IsDeleteWithItemsFinalDialogOpen);

        Assert.Equal(2, repo.GetAllCollections().Count);
        Assert.Equal(2, repo.GetAll().Count);
    }
}
