using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.ViewModels;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LupasReader.Tests;

public sealed class ExplorerMediumFixesTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dirA;
    private readonly string _dirB;

    public ExplorerMediumFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_ExplMed_{Guid.NewGuid():N}");
        _dirA = Path.Combine(_tempDir, "DirA");
        _dirB = Path.Combine(_tempDir, "DirB");
        Directory.CreateDirectory(_dirA);
        Directory.CreateDirectory(_dirB);
    }

    public void Dispose()
    {
        try
        {
            Dispatcher.UIThread.RunJobs();
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private (ExplorerViewModel Vm, LibraryRepository LibRepo, ExplorerRepository ExpRepo) CreateVm(string dbName)
    {
        var db = new AppDatabase(Path.Combine(_tempDir, dbName));
        var expRepo = new ExplorerRepository(db);
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var imgProc = new ImageProcessingService();
        var log = new LogService(settings, settingsRepo);
        var vm = new ExplorerViewModel(expRepo, libRepo, settingsRepo, new ExplorerCoverService(imgProc), imgProc, settings, loc, log)
        {
            SearchDebounceMs = 0,
            AutoLoadIncrementalCovers = false
        };
        return (vm, libRepo, expRepo);
    }

    [Fact]
    public async Task CollectionDuplicateCheck_ScopesByParentAndPromptsForExistingRoot()
    {
        var (vm, libRepo, _) = CreateVm("expl05.db");
        using (vm)
        {
            var parent1 = libRepo.CreateCollection("Parent1");
            var parent2 = libRepo.CreateCollection("Parent2");
            var existingChild = libRepo.CreateCollection("SameName", parent1.Id);
            Assert.Equal(parent1.Id, existingChild.ParentCollectionId);

            string folderPath = Path.Combine(_dirA, "SameName");
            Directory.CreateDirectory(folderPath);
            var folderVm = new ExplorerFolderItemViewModel(folderPath, "SameName", DateTime.UtcNow, isBookmarked: false);

            // Adding under parent2 MUST succeed without triggering duplicate dialog from parent1.
            await vm.AddFolderToCollectionAsync(folderVm, parent2.Id);
            Assert.False(vm.IsCollectionExistsDialogOpen);
            Assert.Contains(libRepo.GetAllCollections(), c =>
                c.ParentCollectionId == parent2.Id &&
                string.Equals(c.Name, "SameName", StringComparison.OrdinalIgnoreCase));

            // Adding root collection via NewCollection dialog when root with same name exists MUST prompt.
            libRepo.CreateCollection("RootDup");
            vm.BeginAddFolderToNewCollection(folderVm);
            vm.NewCollectionNameInput = "RootDup";
            await vm.ConfirmNewCollectionDialogAsync();
            Assert.True(vm.IsCollectionExistsDialogOpen);
            vm.CancelCollectionExistsDialog();
            Assert.False(vm.IsCollectionExistsDialogOpen);
        }
    }

    [Fact]
    public async Task AddSelectedToLibrary_EmptyZip_DoesNotMarkIsInLibraryOrInsert()
    {
        var (vm, libRepo, _) = CreateVm("expl06.db");
        using (vm)
        {
            string emptyZip = Path.Combine(_dirA, "empty.cbz");
            using (var zip = ZipFile.Open(emptyZip, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("readme.txt");
                using var w = new StreamWriter(entry.Open());
                w.Write("no images");
            }

            vm.NavigateTo(_dirA, recordHistory: false);
            var item = new ExplorerFileItemViewModel(emptyZip, _dirA, "empty.cbz", new FileInfo(emptyZip).Length, DateTime.UtcNow, ExplorerFileKind.Comic, false, 0)
            {
                IsSelected = true
            };
            vm.Files.Add(item);

            await vm.AddSelectedToLibraryAsync();

            Assert.False(item.IsInLibrary);
            Assert.Null(libRepo.GetByPath(emptyZip));
        }
    }

    [Fact]
    public void RapidNavigate_DoesNotThrowObjectDisposedExceptionOnCancel()
    {
        var (vm, _, _) = CreateVm("expl07.db");
        using (vm)
        {
            for (int i = 0; i < 10; i++)
            {
                vm.NavigateTo(i % 2 == 0 ? _dirA : _dirB, recordHistory: false);
                Dispatcher.UIThread.RunJobs();
            }
        }
    }

    [Fact]
    public void IncrementalWatcher_ChangedEventIgnoresDirectoriesAndUpdatesFiles()
    {
        var (vm, _, _) = CreateVm("expl10.db");
        using (vm)
        {
            string subDir = Path.Combine(_dirA, "Sub");
            Directory.CreateDirectory(subDir);
            string cbz = Path.Combine(_dirA, "a.cbz");
            File.WriteAllBytes(cbz, [1, 2, 3]);

            vm.NavigateTo(_dirA, recordHistory: false);
            Dispatcher.UIThread.RunJobs();

            // Wait briefly for initial directory load to publish into _allFilesInDir/Folders.
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < deadline && (vm.Files.Count == 0 || vm.Folders.Count < 2))
            {
                Dispatcher.UIThread.RunJobs();
                System.Threading.Thread.Sleep(20);
            }

            var folder = vm.Folders.First(f => !f.IsParentEntry);
            folder.PreviewLoadedOrAttempted = true;

            // Directory Changed event must be ignored (no replacement / flag preserved).
            vm.EnqueueWatcherChangeForTest(WatcherChangeTypes.Changed, subDir);
            vm.ProcessPendingFsChanges();
            Assert.Same(folder, vm.Folders.First(f => !f.IsParentEntry));
            Assert.True(folder.PreviewLoadedOrAttempted);

            // File Changed event with larger file must update file size and keep selection.
            var file = vm.Files.First(f => string.Equals(f.FilePath, cbz, StringComparison.OrdinalIgnoreCase));
            file.IsSelected = true;
            File.WriteAllBytes(cbz, new byte[64]);
            vm.EnqueueWatcherChangeForTest(WatcherChangeTypes.Changed, cbz);
            vm.ProcessPendingFsChanges();

            var updated = vm.Files.First(f => string.Equals(f.FilePath, cbz, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(64, updated.FileSize);
            Assert.True(updated.IsSelected);
        }
    }

    [Fact]
    public void GoBack_ToDeletedDirectory_DoesNotCorruptForwardStack()
    {
        var (vm, _, _) = CreateVm("expl12.db");
        using (vm)
        {
            string tempFolder = Path.Combine(_tempDir, "TransientDir");
            Directory.CreateDirectory(tempFolder);

            vm.NavigateTo(tempFolder, recordHistory: false);
            vm.NavigateTo(_dirA, recordHistory: true);
            Assert.True(vm.CanGoBack);
            Assert.False(vm.CanGoForward);

            Directory.Delete(tempFolder, recursive: true);

            vm.GoBackCommand.Execute(null);
            Assert.Equal(_dirA, vm.CurrentPath);
            Assert.False(vm.CanGoBack);
            Assert.False(vm.CanGoForward);
        }
    }
}
