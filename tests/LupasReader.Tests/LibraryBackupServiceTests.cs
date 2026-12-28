using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class LibraryBackupServiceTests : IDisposable
{
    private readonly string _tempDir;

    public LibraryBackupServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_BackupTests_{Guid.NewGuid():N}");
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

    private static void SaveSamplePng(string filePath, int width = 40, int height = 60)
    {
        using var bmp = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.SteelBlue);
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(filePath, data.ToArray());
    }

    [Fact]
    public async Task RegenerateCoversAsync_GeneratesCoversAndPersistsJpeg()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "regen.db"));
        var libRepo = new LibraryRepository(db);
        var service = new LibraryBackupService(db, libRepo, new ImageProcessingService(), null);

        var comicDir = Path.Combine(_tempDir, "SampleComic");
        Directory.CreateDirectory(comicDir);
        SaveSamplePng(Path.Combine(comicDir, "001.png"));
        libRepo.TouchOpened(comicDir, 1, new ComicImageSettings());

        var missingPath = Path.Combine(_tempDir, "DoesNotExist.cbz");

        int generated = await service.RegenerateCoversAsync([comicDir, missingPath]);

        Assert.Equal(1, generated);
        var cover = libRepo.GetCoverBytes(comicDir);
        Assert.NotNull(cover);
        Assert.True(cover.Length > 2);
        Assert.Equal(0xFF, cover[0]);
        Assert.Equal(0xD8, cover[1]);
    }

    [Fact]
    public async Task RegenerateCoversAsync_HonorsCancellationToken()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "regen_cancel.db"));
        var libRepo = new LibraryRepository(db);
        var service = new LibraryBackupService(db, libRepo, new ImageProcessingService(), null);

        var comicDir = Path.Combine(_tempDir, "CancelComic");
        Directory.CreateDirectory(comicDir);
        SaveSamplePng(Path.Combine(comicDir, "001.png"));
        libRepo.TouchOpened(comicDir, 1, new ComicImageSettings());

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.RegenerateCoversAsync([comicDir], cts.Token));

        Assert.Null(libRepo.GetCoverBytes(comicDir));
    }

    [Fact]
    public void Export_ReadBackup_And_Import_RoundTripPreservesCollectionsItemsAndTags()
    {
        var sourceDb = new AppDatabase(Path.Combine(_tempDir, "source.db"));
        var sourceRepo = new LibraryRepository(sourceDb);
        var sourceService = new LibraryBackupService(sourceDb, sourceRepo, new ImageProcessingService(), null);

        var col = sourceRepo.CreateCollection("SciFi");
        var itemPath = Path.Combine(_tempDir, "dune.cbz");
        File.WriteAllText(itemPath, "dummy");
        sourceRepo.TouchOpened(itemPath, 100, new ComicImageSettings());
        sourceRepo.SetItemCollection(itemPath, col.Id);
        sourceRepo.SetItemTags(itemPath, ["favorito", "clasico"]);

        var jsonPath = Path.Combine(_tempDir, "backup.json");
        int exported = sourceService.Export(jsonPath);
        Assert.Equal(1, exported);

        var targetDb = new AppDatabase(Path.Combine(_tempDir, "target.db"));
        var targetRepo = new LibraryRepository(targetDb);
        var targetService = new LibraryBackupService(targetDb, targetRepo, new ImageProcessingService(), null);

        var backupData = targetService.ReadBackup(jsonPath);
        Assert.NotNull(backupData);

        var stats = targetService.Import(backupData, replace: true);
        Assert.Equal(1, stats.Added);
        Assert.Equal(0, stats.Skipped);

        var importedCol = Assert.Single(targetRepo.GetAllCollections());
        Assert.Equal("SciFi", importedCol.Name);

        var importedItem = Assert.Single(targetRepo.GetAll());
        Assert.Equal(itemPath, importedItem.FilePath);
        Assert.Equal(importedCol.Id, importedItem.CollectionId);
        Assert.Contains("favorito", importedItem.Tags);
        Assert.Contains("clasico", importedItem.Tags);
    }

    // ═══════════════════════════════════════════════════════════════
    // PERS-01: portadas custom de colecciones en el respaldo
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public void Export_Import_PreservesCustomCollectionCover()
    {
        var sourceDb = new AppDatabase(Path.Combine(_tempDir, "cover_src.db"));
        var sourceRepo = new LibraryRepository(sourceDb);
        var sourceService = new LibraryBackupService(sourceDb, sourceRepo, new ImageProcessingService(), null);

        var parent = sourceRepo.CreateCollection("Saga");
        var child = sourceRepo.CreateCollection("Tomos", parent.Id);
        var plain = sourceRepo.CreateCollection("Sin portada");

        var itemPath = Path.Combine(_tempDir, "tomo1.cbz");
        File.WriteAllText(itemPath, "dummy");
        sourceRepo.TouchOpened(itemPath, 1, new ComicImageSettings());
        sourceRepo.SetItemCollection(itemPath, child.Id);

        byte[] customCover = [0x01, 0x02, 0xFF, 0x7F, 0x33];
        sourceRepo.SetCollectionCover(parent.Id, customCover);
        sourceRepo.SetCollectionCover(child.Id, customCover);

        var jsonPath = Path.Combine(_tempDir, "cover_backup.json");
        sourceService.Export(jsonPath);

        // El JSON contiene el BLOB en base64.
        Assert.Contains(Convert.ToBase64String(customCover), File.ReadAllText(jsonPath));

        var targetDb = new AppDatabase(Path.Combine(_tempDir, "cover_target.db"));
        var targetRepo = new LibraryRepository(targetDb);
        var targetService = new LibraryBackupService(targetDb, targetRepo, new ImageProcessingService(), null);

        var backupData = targetService.ReadBackup(jsonPath);
        Assert.NotNull(backupData);
        var stats = targetService.Import(backupData!, replace: true);
        Assert.Equal(1, stats.Added);

        var imported = targetRepo.GetAllCollections();
        Assert.Equal(3, imported.Count);
        var importedParent = Assert.Single(imported, c => c.Name == "Saga");
        var importedChild = Assert.Single(imported, c => c.Name == "Tomos");
        var importedPlain = Assert.Single(imported, c => c.Name == "Sin portada");

        // Jerarquía conservada y portadas restauradas sobre las filas nuevas.
        Assert.Equal(importedParent.Id, importedChild.ParentCollectionId);
        Assert.Equal(customCover, targetRepo.GetCollectionCover(importedParent.Id));
        Assert.Equal(customCover, targetRepo.GetCollectionCover(importedChild.Id));
        Assert.Null(targetRepo.GetCollectionCover(importedPlain.Id));

        var importedItem = Assert.Single(targetRepo.GetAll());
        Assert.Equal(importedChild.Id, importedItem.CollectionId);
    }

    [Fact]
    public void Import_LegacyBackupWithoutCoverField_StillRestoresCollections()
    {
        // Respaldo con esquema anterior a PERS-01: sin propiedad CustomCoverBytes.
        var db = new AppDatabase(Path.Combine(_tempDir, "legacy.db"));
        var repo = new LibraryRepository(db);
        var service = new LibraryBackupService(db, repo, new ImageProcessingService(), null);

        string json = """
            {
              "Version": 1,
              "ExportedUtc": "2026-01-01T00:00:00Z",
              "Collections": [ { "Id": 7, "ParentId": null, "Name": "Vieja" } ],
              "Items": []
            }
            """;
        string jsonPath = Path.Combine(_tempDir, "legacy.json");
        File.WriteAllText(jsonPath, json);

        var backupData = service.ReadBackup(jsonPath);
        Assert.NotNull(backupData);
        var stats = service.Import(backupData!, replace: true);

        var col = Assert.Single(repo.GetAllCollections());
        Assert.Equal("Vieja", col.Name);
        Assert.Null(repo.GetCollectionCover(col.Id));
    }
}
