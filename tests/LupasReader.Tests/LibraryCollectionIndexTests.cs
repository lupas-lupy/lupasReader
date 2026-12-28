using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.ViewModels;
using Xunit;

namespace LupasReader.Tests;

public sealed class LibraryCollectionIndexTests : IDisposable
{
    private readonly string _tempDir;

    public LibraryCollectionIndexTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_CollectionIndexTests_{Guid.NewGuid():N}");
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
    public void LibraryViewModel_PrecomputedCounts_MatchNestedHierarchyAcrossNavigationSearchAndMutations()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "nested_counts.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();

        var parentA = libRepo.CreateCollection("ParentA");
        var parentB = libRepo.CreateCollection("ParentB");
        var childA1 = libRepo.CreateCollection("ChildA1", parentA.Id);
        var childA2 = libRepo.CreateCollection("ChildA2", parentA.Id);
        var grandChildA1a = libRepo.CreateCollection("GrandChildA1a", childA1.Id);

        string CreateItem(string name, long? collectionId)
        {
            var path = Path.Combine(_tempDir, name);
            File.WriteAllText(path, name);
            libRepo.TouchOpened(path, 10, new ComicImageSettings());
            if (collectionId.HasValue)
                libRepo.SetItemCollection(path, collectionId.Value);
            return path;
        }

        _ = CreateItem("root_item.cbz", null);
        var parentAItem = CreateItem("parent_a_item.cbz", parentA.Id);
        _ = CreateItem("child_a1_item.cbz", childA1.Id);
        _ = CreateItem("child_a2_item.cbz", childA2.Id);
        var grandItem = CreateItem("grand_special_item.cbz", grandChildA1a.Id);
        _ = CreateItem("parent_b_item.cbz", parentB.Id);

        var vm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, null!);
        vm.SearchDebounceMs = 0; // PERF-05: rebuild inmediata en tests de búsqueda
        vm.Refresh();

        var rootCols = vm.DisplayItems.OfType<LibraryCollectionCardViewModel>().ToList();
        Assert.Equal(2, rootCols.Count);
        var parentACard = rootCols.Single(c => c.Id == parentA.Id);
        var parentBCard = rootCols.Single(c => c.Id == parentB.Id);
        Assert.Equal(2, parentACard.SubCollectionCount);
        Assert.Equal(4, parentACard.ItemCount);
        Assert.Equal(0, parentBCard.SubCollectionCount);
        Assert.Equal(1, parentBCard.ItemCount);
        Assert.Single(vm.DisplayItems.OfType<LibraryCardViewModel>());

        // NavegaciÃ³n dentro de ParentA y ChildA1
        vm.EnterCollection(parentA.Id);
        var parentAChildren = vm.DisplayItems.OfType<LibraryCollectionCardViewModel>().ToList();
        Assert.Equal(2, parentAChildren.Count);
        Assert.Equal(1, parentAChildren.Single(c => c.Id == childA1.Id).SubCollectionCount);
        Assert.Equal(2, parentAChildren.Single(c => c.Id == childA1.Id).ItemCount);
        Assert.Equal(0, parentAChildren.Single(c => c.Id == childA2.Id).SubCollectionCount);
        Assert.Equal(1, parentAChildren.Single(c => c.Id == childA2.Id).ItemCount);
        Assert.Single(vm.DisplayItems.OfType<LibraryCardViewModel>());

        // BÃºsqueda dentro de ParentA encuentra subcolecciÃ³n nieta y obra nieta
        vm.SearchQuery = "GrandChildA1a";
        var searchedCol = Assert.Single(vm.DisplayItems.OfType<LibraryCollectionCardViewModel>());
        Assert.Equal(grandChildA1a.Id, searchedCol.Id);
        Assert.Equal(0, searchedCol.SubCollectionCount);
        Assert.Equal(1, searchedCol.ItemCount);
        var searchedItem = Assert.Single(vm.DisplayItems.OfType<LibraryCardViewModel>());
        Assert.Equal(grandItem, searchedItem.FilePath);

        vm.SearchQuery = "";
        vm.EnterCollection(childA1.Id);
        var gcCard = Assert.Single(vm.DisplayItems.OfType<LibraryCollectionCardViewModel>());
        Assert.Equal(grandChildA1a.Id, gcCard.Id);
        Assert.Equal(1, gcCard.ItemCount);

        // MutaciÃ³n: mover obra de ParentA a ParentB y volver a raÃ­z
        vm.GoHome();
        vm.MovePathsToCollection([parentAItem], parentB.Id);
        rootCols = vm.DisplayItems.OfType<LibraryCollectionCardViewModel>().ToList();
        Assert.Equal(3, rootCols.Single(c => c.Id == parentA.Id).ItemCount);
        Assert.Equal(2, rootCols.Single(c => c.Id == parentB.Id).ItemCount);

        // MutaciÃ³n: mover subcolecciÃ³n ChildA1 (con 2 obras) bajo ParentB
        vm.MoveCollectionToParent(childA1.Id, parentB.Id);
        rootCols = vm.DisplayItems.OfType<LibraryCollectionCardViewModel>().ToList();
        Assert.Equal(1, rootCols.Single(c => c.Id == parentA.Id).SubCollectionCount);
        Assert.Equal(1, rootCols.Single(c => c.Id == parentA.Id).ItemCount);
        Assert.Equal(1, rootCols.Single(c => c.Id == parentB.Id).SubCollectionCount);
        Assert.Equal(4, rootCols.Single(c => c.Id == parentB.Id).ItemCount);
    }

    [Fact]
    public void LibraryViewModel_PrecomputedIndexes_HandlesLargeCollectionTreeQuicklyAndAccurately()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "large_tree.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();

        var rootIds = new List<long>();
        int entryIndex = 0;
        for (int r = 0; r < 10; r++)
        {
            var root = libRepo.CreateCollection($"Root_{r:D2}");
            rootIds.Add(root.Id);
            for (int c = 0; c < 5; c++)
            {
                var child = libRepo.CreateCollection($"Child_{r:D2}_{c:D2}", root.Id);
                for (int i = 0; i < 12; i++)
                {
                    var path = Path.Combine(_tempDir, $"book_{entryIndex:D4}.cbz");
                    File.WriteAllText(path, "x");
                    libRepo.TouchOpened(path, 5, new ComicImageSettings());
                    libRepo.SetItemCollection(path, child.Id);
                    entryIndex++;
                }
            }
        }

        var vm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, null!);
        vm.SearchDebounceMs = 0; // PERF-05: rebuild inmediata en tests de búsqueda
        vm.Refresh();

        var rootCards = vm.DisplayItems.OfType<LibraryCollectionCardViewModel>().ToList();
        Assert.Equal(10, rootCards.Count);
        foreach (var card in rootCards)
        {
            Assert.Contains(card.Id, rootIds);
            Assert.Equal(5, card.SubCollectionCount);
            Assert.Equal(60, card.ItemCount);
        }

        // Reconstrucciones por bÃºsqueda repetida mantienen conteos y resultados exactos
        vm.SearchQuery = "Child_03_02";
        var filteredCol = Assert.Single(vm.DisplayItems.OfType<LibraryCollectionCardViewModel>());
        Assert.Equal("Child_03_02", filteredCol.Name);
        Assert.Equal(12, filteredCol.ItemCount);
        Assert.Equal(12, vm.DisplayItems.OfType<LibraryCardViewModel>().Count());

        vm.SearchQuery = "Root_07";
        var filteredRoot = Assert.Single(vm.DisplayItems.OfType<LibraryCollectionCardViewModel>());
        Assert.Equal("Root_07", filteredRoot.Name);
        Assert.Equal(5, filteredRoot.SubCollectionCount);
        Assert.Equal(60, filteredRoot.ItemCount);
        Assert.Equal(60, vm.DisplayItems.OfType<LibraryCardViewModel>().Count());

        vm.SearchQuery = "";
        Assert.Equal(10, vm.DisplayItems.OfType<LibraryCollectionCardViewModel>().Count());
    }
}
