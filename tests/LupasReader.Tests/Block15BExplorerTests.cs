using System.IO;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.ViewModels;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 15B — Cierre de Sección 7 (Explorador):
/// LIB-08, LIB-09, LIB-13, LIB-14, LIB-16, LIB-17.
/// </summary>
public sealed class Block15BExplorerTests : IDisposable
{
    private readonly string _tempDir;

    public Block15BExplorerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LupasReader_Block15B_" + Guid.NewGuid().ToString("N"));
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

    // ── LIB-08: RefreshDrives raises SelectedDrive notification even if unchanged ──

    [Fact]
    public void RefreshDrives_RaisesPropertyChangedForSelectedDrive()
    {
        string dbPath = Path.Combine(_tempDir, $"{Guid.NewGuid():N}.db");
        var db = new AppDatabase(dbPath);
        var expRepo = new ExplorerRepository(db);
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = new AppSettings();
        var loc = new LocalizationService();
        var log = new LogService(settings, settingsRepo);
        var imgSvc = new ImageProcessingService();
        var coverSvc = new ExplorerCoverService(imgSvc);

        using var vm = new ExplorerViewModel(expRepo, libRepo, settingsRepo, coverSvc, imgSvc, settings, loc, log);

        int selectedDriveEvents = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ExplorerViewModel.SelectedDrive))
                selectedDriveEvents++;
        };

        vm.RefreshDrives();
        Assert.True(selectedDriveEvents >= 1);
    }

    // ── LIB-14: Atomic deduplication on priority queues ──

    [Fact]
    public void ExplorerItems_DeduplicatePriorityEnqueueAtomically()
    {
        var file = new ExplorerFileItemViewModel(
            @"C:\comics\a.cbz", @"C:\comics", "a.cbz", 100, DateTime.UtcNow, ExplorerFileKind.Comic, false, 0);

        Assert.True(file.TryMarkPriorityEnqueued());
        for (int i = 0; i < 20; i++)
            Assert.False(file.TryMarkPriorityEnqueued());

        file.ResetPriorityEnqueued();
        Assert.True(file.TryMarkPriorityEnqueued());

        var folder = new ExplorerFolderItemViewModel(@"C:\comics\sub", "sub", DateTime.UtcNow, false);
        Assert.True(folder.TryMarkPreviewEnqueued());
        Assert.False(folder.TryMarkPreviewEnqueued());
        folder.ResetPreviewEnqueued();
        Assert.True(folder.TryMarkPreviewEnqueued());
    }

    // ── LIB-16: Root breadcrumb label on Unix & consistent ReadingState progress ──

    [Theory]
    [InlineData("/", "/")]
    [InlineData(@"C:\", "C:")]
    public void FormatRootBreadcrumbLabel_PreservesUnixRoot(string root, string expected)
    {
        Assert.Equal(expected, ExplorerViewModel.FormatRootBreadcrumbLabel(root));
    }

    [Fact]
    public void ComputeReadingProgressPercent_RespectsReadingState()
    {
        Assert.Equal(0, ExplorerViewModel.ComputeReadingProgressPercent(null));

        var read = new LibraryEntry { FilePath = "a.cbz", CurrentPage = 0, TotalPages = 1, ReadingState = LibraryReadingState.Read };
        Assert.Equal(100, ExplorerViewModel.ComputeReadingProgressPercent(read));

        var unread = new LibraryEntry { FilePath = "b.cbz", CurrentPage = 5, TotalPages = 10, ReadingState = LibraryReadingState.Unread };
        Assert.Equal(0, ExplorerViewModel.ComputeReadingProgressPercent(unread));

        var reading = new LibraryEntry { FilePath = "c.cbz", CurrentPage = 3, TotalPages = 10, ReadingState = LibraryReadingState.Reading };
        Assert.Equal(30, ExplorerViewModel.ComputeReadingProgressPercent(reading));
    }
}
