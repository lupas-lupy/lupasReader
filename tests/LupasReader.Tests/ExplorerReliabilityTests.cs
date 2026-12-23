using System.IO.Compression;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.ViewModels;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class ExplorerReliabilityTests : IDisposable
{
    private readonly string _tempDir;

    public ExplorerReliabilityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_ExplorerRelTests_{Guid.NewGuid():N}");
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
    public async Task ExplorerRepository_ConcurrentUpsertCover_DoesNotThrowDatabaseLocked()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "concurrent.db"));
        var repo = new ExplorerRepository(db);
        string folder = Path.Combine(_tempDir, "Comics");

        var tasks = Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
        {
            for (int i = 0; i < 5; i++)
            {
                int id = worker * 5 + i;
                string path = Path.Combine(folder, $"issue_{id:D2}.cbz");
                repo.UpsertCover(path, folder, 100 + id, 1000 + id, [(byte)id, 0xFF, 0xD8]);
            }
        }));

        await Task.WhenAll(tasks);

        for (int id = 0; id < 40; id++)
        {
            string path = Path.Combine(folder, $"issue_{id:D2}.cbz");
            var cover = repo.GetCover(path, 100 + id, 1000 + id);
            Assert.NotNull(cover);
            Assert.Equal((byte)id, cover[0]);
        }
    }

    [Fact]
    public void ExplorerRepository_DeleteCoversInFolder_EscapesPercentAndUnderscoreWildcards()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "wildcards.db"));
        var repo = new ExplorerRepository(db);

        string serieUnderscore = Path.Combine(_tempDir, "Serie_1");
        string serieWildcardMatch = Path.Combine(_tempDir, "SerieA1");
        string serieUnderscoreSub = Path.Combine(serieUnderscore, "Sub");
        string percentFolder = Path.Combine(_tempDir, "100%");
        string percentWildcardMatch = Path.Combine(_tempDir, "1000");

        string p1 = Path.Combine(serieUnderscore, "a.cbz");
        string p2 = Path.Combine(serieWildcardMatch, "b.cbz");
        string p3 = Path.Combine(serieUnderscoreSub, "c.cbz");
        string p4 = Path.Combine(percentFolder, "d.cbz");
        string p5 = Path.Combine(percentWildcardMatch, "e.cbz");

        byte[] sample = [1, 2, 3];
        repo.UpsertCover(p1, serieUnderscore, 10, 100, sample);
        repo.UpsertCover(p2, serieWildcardMatch, 10, 100, sample);
        repo.UpsertCover(p3, serieUnderscoreSub, 10, 100, sample);
        repo.UpsertCover(p4, percentFolder, 10, 100, sample);
        repo.UpsertCover(p5, percentWildcardMatch, 10, 100, sample);

        int deletedUnderscore = repo.DeleteCoversInFolder(serieUnderscore);
        Assert.Equal(2, deletedUnderscore);
        Assert.Null(repo.GetCover(p1, 10, 100));
        Assert.Null(repo.GetCover(p3, 10, 100));
        Assert.NotNull(repo.GetCover(p2, 10, 100));

        int deletedPercent = repo.DeleteCoversInFolder(percentFolder);
        Assert.Equal(1, deletedPercent);
        Assert.Null(repo.GetCover(p4, 10, 100));
        Assert.NotNull(repo.GetCover(p5, 10, 100));
    }

    [Fact]
    public void ExplorerRepository_CoversAndBookmarks_AreCaseInsensitiveOnWindows()
    {
        if (!OperatingSystem.IsWindows()) return;

        var db = new AppDatabase(Path.Combine(_tempDir, "casing.db"));
        var repo = new ExplorerRepository(db);

        string folderLower = Path.Combine(_tempDir, "myfolder").ToLowerInvariant();
        string folderUpper = folderLower.ToUpperInvariant();
        string fileLower = Path.Combine(folderLower, "test.cbz");
        string fileUpper = Path.Combine(folderUpper, "TEST.CBZ");

        repo.UpsertCover(fileLower, folderLower, 50, 200, [1, 2]);
        repo.UpsertCover(fileUpper, folderUpper, 50, 200, [3, 4]);

        var cover = repo.GetCover(fileLower, 50, 200);
        Assert.NotNull(cover);
        Assert.Equal(new byte[] { 3, 4 }, cover);
        Assert.Equal(1, repo.DeleteCoversInFolder(folderUpper));

        repo.UpsertBookmark(folderLower, "First");
        repo.UpsertBookmark(folderUpper, "Updated");
        Assert.True(repo.IsBookmarked(folderLower));
        Assert.True(repo.IsBookmarked(folderUpper));
        var bm = Assert.Single(repo.GetAllBookmarks());
        Assert.Equal("Updated", bm.Comment);

        repo.DeleteBookmarkByPath(folderUpper);
        Assert.False(repo.IsBookmarked(folderLower));
    }

    [Fact]
    public async Task ExplorerViewModel_AddFolderToLibraryAsync_ReportsPartialFailureAlert()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "partial_add.db"));
        var explorerRepo = new ExplorerRepository(db);
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var imgSvc = new ImageProcessingService();
        var coverSvc = new ExplorerCoverService(imgSvc);

        var vm = new ExplorerViewModel(explorerRepo, libRepo, settingsRepo, coverSvc, imgSvc, settings, loc);
        vm.FilterIndex = 2; // Cómics + PDF + Libros

        var folderPath = Path.Combine(_tempDir, "MixedFolder");
        Directory.CreateDirectory(folderPath);

        var validCbz = Path.Combine(folderPath, "01_valid.cbz");
        using (var zip = ZipFile.Open(validCbz, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("001.png");
            using var entryStream = entry.Open();
            using var bmp = new SKBitmap(20, 30);
            using var canvas = new SKCanvas(bmp);
            canvas.Clear(SKColors.CornflowerBlue);
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            data.SaveTo(entryStream);
        }

        var corruptCbz = Path.Combine(folderPath, "02_corrupt.cbz");
        File.WriteAllText(corruptCbz, "this is definitely not a zip archive");

        string? alertMessage = null;
        vm.AlertRequested += msg => alertMessage = msg;

        var folderVm = new ExplorerFolderItemViewModel(folderPath, "MixedFolder", DateTime.UtcNow, isBookmarked: false, isParentEntry: false);
        await vm.AddFolderToLibraryAsync(folderVm);

        var entryAdded = Assert.Single(libRepo.GetAll());
        Assert.Equal(validCbz, entryAdded.FilePath);
        Assert.Equal(loc.Translate("explorer.addPartialError", ("added", 1), ("failed", 1)), alertMessage);
    }
}
