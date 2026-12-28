using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.ViewModels;
using Xunit;

namespace LupasReader.Tests;

public sealed class LibraryCoverPickerTests : IDisposable
{
    private readonly string _tempDir;

    public LibraryCoverPickerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_CoverPickerTests_{Guid.NewGuid():N}");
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
    public void LibraryCoverPickerItemViewModel_DoesNotFetchBytesUntilCoverImageRequested()
    {
        int fetchCalls = 0;
        var item = new LibraryCoverPickerItemViewModel(
            "libro.cbz",
            "Libro",
            () =>
            {
                fetchCalls++;
                return [1, 2, 3];
            },
            null);

        Assert.Equal(0, fetchCalls);

        item.MarkDetached();
        Assert.Null(item.CoverImage);
        Assert.Equal(0, fetchCalls);
    }

    [Fact]
    public void LibraryCoverPickerItemViewModel_ThumbnailDecodeWidth_IsSmall()
    {
        Assert.InRange(LibraryCoverPickerItemViewModel.ThumbnailDecodeWidth, 150, 220);
    }

    [Fact]
    public void LibraryViewModel_CoverPicker_PopulatesVirtualizedRowsAndSelectsCoverOnDemand()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "picker.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();

        var parent = libRepo.CreateCollection("Parent");
        var child = libRepo.CreateCollection("Child", parent.Id);

        var expectedBytesByPath = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i <= 7; i++)
        {
            var path = Path.Combine(_tempDir, $"comic_{i}.cbz");
            File.WriteAllText(path, $"data_{i}");
            var bytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, (byte)i, (byte)(i + 10) };
            expectedBytesByPath[path] = bytes;

            libRepo.TouchOpened(path, 20, new ComicImageSettings());
            libRepo.UpdateCoverIfMissing(path, bytes);
            libRepo.SetItemCollection(path, i <= 4 ? parent.Id : child.Id);
        }

        var noCoverPath = Path.Combine(_tempDir, "no_cover.cbz");
        File.WriteAllText(noCoverPath, "empty");
        libRepo.TouchOpened(noCoverPath, 10, new ComicImageSettings());
        libRepo.SetItemCollection(noCoverPath, parent.Id);

        var vm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, null!);
        vm.Refresh();

        vm.BeginPickCoverFromItem(parent.Id);

        Assert.True(vm.IsCoverPickerOpen);
        Assert.Equal(7, vm.CoverPickerItems.Count);
        Assert.Equal(3, vm.CoverPickerRows.Count);
        Assert.Equal(3, vm.CoverPickerRows[0].Count);
        Assert.Equal(3, vm.CoverPickerRows[1].Count);
        Assert.Single(vm.CoverPickerRows[2]);
        Assert.Null(typeof(LibraryCoverPickerItemViewModel).GetProperty("CoverBytes"));

        var chosen = vm.CoverPickerItems[5];
        Assert.True(expectedBytesByPath.ContainsKey(chosen.FilePath));

        string? toast = null;
        vm.ToastRequested += msg => toast = msg;

        vm.SelectCoverFromItem(chosen);

        Assert.False(vm.IsCoverPickerOpen);
        Assert.Empty(vm.CoverPickerItems);
        Assert.Empty(vm.CoverPickerRows);
        Assert.Equal(loc["toast.coverSet"], toast);

        var updatedParent = libRepo.GetAllCollections().Single(c => c.Id == parent.Id);
        Assert.True(updatedParent.HasCustomCover);
        Assert.Equal(expectedBytesByPath[chosen.FilePath], libRepo.GetCollectionCover(parent.Id));
    }

    [Fact]
    public void LibraryViewModel_CoverPicker_CancelClearsItemsAndRows()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "picker_cancel.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();

        var col = libRepo.CreateCollection("Col");
        var path = Path.Combine(_tempDir, "item.cbz");
        File.WriteAllText(path, "data");
        libRepo.TouchOpened(path, 5, new ComicImageSettings());
        libRepo.UpdateCoverIfMissing(path, [1, 2, 3, 4]);
        libRepo.SetItemCollection(path, col.Id);

        var vm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, null!);
        vm.Refresh();

        vm.BeginPickCoverFromItem(col.Id);
        Assert.True(vm.IsCoverPickerOpen);
        Assert.Single(vm.CoverPickerItems);
        Assert.Single(vm.CoverPickerRows);

        vm.CancelCoverPicker();
        Assert.False(vm.IsCoverPickerOpen);
        Assert.Empty(vm.CoverPickerItems);
        Assert.Empty(vm.CoverPickerRows);
    }
}
