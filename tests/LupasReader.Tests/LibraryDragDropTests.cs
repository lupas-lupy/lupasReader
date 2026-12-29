using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.ViewModels;
using Xunit;

namespace LupasReader.Tests;

public sealed class LibraryDragDropTests : IDisposable
{
    private readonly string _tempDir;

    public LibraryDragDropTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_DragDropTests_{Guid.NewGuid():N}");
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
    public void CanDropSelectionOnCollection_AllowsValidTargetsAndRejectsSelfCyclesAndNoOps()
    {
        var (vm, repo, _) = CreateHarness("can_drop.db");
        var parent = repo.CreateCollection("Parent");
        var child = repo.CreateCollection("Child", parent.Id);
        var grandChild = repo.CreateCollection("GrandChild", child.Id);
        var target = repo.CreateCollection("Target");

        var rootFile = AddItem(repo, "root.cbz", null);
        var targetFile = AddItem(repo, "in_target.cbz", target.Id);
        vm.Refresh();

        // Destino vacío / inexistente
        Assert.False(vm.CanDropSelectionOnCollection([], [], target.Id));
        Assert.False(vm.CanDropSelectionOnCollection([rootFile], [], 9999));

        // Obra de raíz -> target válido; ya en target -> no-op; ya en raíz -> no-op
        Assert.True(vm.CanDropSelectionOnCollection([rootFile], [], target.Id));
        Assert.False(vm.CanDropSelectionOnCollection([targetFile], [], target.Id));
        Assert.False(vm.CanDropSelectionOnCollection([rootFile], [], null));

        // Colección sobre sí misma o descendiente -> bloqueado
        Assert.False(vm.CanDropSelectionOnCollection([], [parent.Id], parent.Id));
        Assert.False(vm.CanDropSelectionOnCollection([], [parent.Id], child.Id));
        Assert.False(vm.CanDropSelectionOnCollection([], [parent.Id], grandChild.Id));
        Assert.False(vm.CanDropSelectionOnCollection([rootFile], [parent.Id], child.Id));

        // Colección hacia otro destino o raíz -> permitido si cambia padre
        Assert.True(vm.CanDropSelectionOnCollection([], [parent.Id], target.Id));
        Assert.False(vm.CanDropSelectionOnCollection([], [parent.Id], null));
        Assert.True(vm.CanDropSelectionOnCollection([], [child.Id], null));
    }

    [Fact]
    public void BeginDragValidation_PrecomputedValidator_MatchesCanDropSemantics()
    {
        // UI-04: el validador precomputado (ruta que usa el drag en cada move)
        // debe dar exactamente los mismos resultados que CanDropSelectionOnCollection.
        var (vm, repo, _) = CreateHarness("validator.db");
        var parent = repo.CreateCollection("Parent");
        var child = repo.CreateCollection("Child", parent.Id);
        var other = repo.CreateCollection("Other");

        var rootFile = AddItem(repo, "root.cbz", null);
        var childFile = AddItem(repo, "child.cbz", child.Id);
        vm.Refresh();

        // El target desconocido lo rechaza el wrapper (CanDrop); el validador
        // precomputado asume target conocido (lo documenta).
        Assert.False(vm.CanDropSelectionOnCollection([rootFile], [], 9999));

        long?[] targets = [null, parent.Id, child.Id, other.Id];

        foreach (var (files, cols) in new (string[] Files, long[] Cols)[]
        {
            ([rootFile, childFile], []),
            ([childFile], []),
            ([], [parent.Id]),
            ([rootFile], [child.Id]),
        })
        {
            var validator = vm.BeginDragValidation(files, cols);
            foreach (var t in targets)
            {
                Assert.Equal(
                    vm.CanDropSelectionOnCollection(files, cols, t),
                    validator.IsValidTarget(t));
            }
        }

        // Casos fijos adicionales (documentan la semántica del validador).
        var fileValidator = vm.BeginDragValidation([childFile], []);
        Assert.False(fileValidator.IsValidTarget(child.Id));  // no-op
        Assert.True(fileValidator.IsValidTarget(other.Id));   // cambio de colección
        Assert.True(fileValidator.IsValidTarget(null));       // a raíz

        var colValidator = vm.BeginDragValidation([], [parent.Id]);
        Assert.False(colValidator.IsValidTarget(parent.Id));  // sobre sí misma
        Assert.False(colValidator.IsValidTarget(child.Id));   // sobre descendiente
        Assert.False(colValidator.IsValidTarget(null));       // ya está en raíz
        Assert.True(colValidator.IsValidTarget(other.Id));    // cambia de padre
    }

    [Fact]
    public void MoveSelectionToCollection_MovesMultipleFilesIntoCollectionAndRootWithToast()
    {
        var (vm, repo, loc) = CreateHarness("move_files.db");
        var target = repo.CreateCollection("Favoritos");
        var f1 = AddItem(repo, "1.cbz", null);
        var f2 = AddItem(repo, "2.cbz", null);
        vm.Refresh();

        string? toast = null;
        vm.ToastRequested += msg => toast = msg;

        var result = vm.MoveSelectionToCollection([f1, f2], [], target.Id);
        Assert.Equal(2, result.MovedFiles);
        Assert.Equal(0, result.MovedCollections);
        Assert.Equal(0, result.FailedCollections);
        Assert.Equal(target.Id, repo.GetByPath(f1)!.CollectionId);
        Assert.Equal(target.Id, repo.GetByPath(f2)!.CollectionId);
        Assert.Equal(loc.Translate("toast.itemsMovedToCollection", ("count", 2), ("target", "Favoritos")), toast);

        // Mover de vuelta a la raíz
        var backResult = vm.MoveSelectionToCollection([f1], [], null);
        Assert.Equal(1, backResult.MovedFiles);
        Assert.Null(repo.GetByPath(f1)!.CollectionId);
        Assert.Equal(loc["toast.itemMovedToRoot"], toast);
    }

    [Fact]
    public void MoveSelectionToCollection_MovesMixedFilesAndCollectionsPreservingNestedHierarchy()
    {
        var (vm, repo, loc) = CreateHarness("move_mixed.db");
        var dest = repo.CreateCollection("Destino");
        var colParent = repo.CreateCollection("Serie");
        var colChild = repo.CreateCollection("Tomos", colParent.Id);
        var file = AddItem(repo, "extra.cbz", null);
        vm.Refresh();

        string? toast = null;
        vm.ToastRequested += msg => toast = msg;

        // Arrastrar obra + padre + hijo: el hijo debe seguir anidado bajo colParent
        var result = vm.MoveSelectionToCollection([file], [colParent.Id, colChild.Id], dest.Id);

        Assert.Equal(1, result.MovedFiles);
        Assert.Equal(1, result.MovedCollections);
        Assert.Equal(0, result.FailedCollections);
        Assert.Equal(loc.Translate("toast.itemsMovedToCollection", ("count", 2), ("target", "Destino")), toast);

        var cols = repo.GetAllCollections().ToDictionary(c => c.Id);
        Assert.Equal(dest.Id, cols[colParent.Id].ParentCollectionId);
        Assert.Equal(colParent.Id, cols[colChild.Id].ParentCollectionId);
        Assert.Equal(dest.Id, repo.GetByPath(file)!.CollectionId);
    }

    [Fact]
    public void MoveSelectionToCollection_ReportsFailureOnDuplicateCollectionNameConflict()
    {
        var (vm, repo, loc) = CreateHarness("move_conflict.db");
        var dest = repo.CreateCollection("Destino");
        _ = repo.CreateCollection("Duplicado", dest.Id);
        var source = repo.CreateCollection("Duplicado");
        vm.Refresh();

        string? toast = null;
        vm.ToastRequested += msg => toast = msg;

        var result = vm.MoveSelectionToCollection([], [source.Id], dest.Id);

        Assert.Equal(0, result.MovedFiles);
        Assert.Equal(0, result.MovedCollections);
        Assert.Equal(1, result.FailedCollections);
        Assert.Equal(loc["toast.collectionMoveFailed"], toast);
        Assert.Null(repo.GetAllCollections().Single(c => c.Id == source.Id).ParentCollectionId);
    }
}
