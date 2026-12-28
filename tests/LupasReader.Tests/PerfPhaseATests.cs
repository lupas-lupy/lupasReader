using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.ViewModels;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Fase A de PERF-01/PERF-02: títulos fuera del lock global,
/// guardado de sesión en background con coalescing y drag async.
/// </summary>
public sealed class PerfPhaseATests : IDisposable
{
    private readonly string _tempDir;

    public PerfPhaseATests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_PerfA_{Guid.NewGuid():N}");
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

    // ── A1: títulos calculados fuera del lock, con el mismo resultado ──

    [Fact]
    public void GetAll_ComputesFolderAndFileTitles()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "titles.db"));
        var repo = new LibraryRepository(db);

        var file = Path.Combine(_tempDir, "comic.cbz");
        File.WriteAllText(file, "x");
        repo.TouchOpened(file, 5, new ComicImageSettings());

        var dir = Path.Combine(_tempDir, "Folder With Space");
        Directory.CreateDirectory(dir);
        repo.TouchOpened(dir, 0, new ComicImageSettings());

        var all = repo.GetAll();
        Assert.Equal(2, all.Count);

        var byPath = all.ToDictionary(e => e.FilePath, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("comic", byPath[file].Title);
        Assert.Equal("Folder With Space", byPath[dir].Title);

        // La variante única también mantiene el título correcto.
        Assert.Equal("comic", repo.GetByPath(file)!.Title);
        Assert.Equal("Folder With Space", repo.GetByPath(dir)!.Title);
    }

    // ── A2: sesión se persiste en background y el shutdown la consolida ──

    [Fact]
    public async Task PersistSession_BackgroundSave_AndShutdownFlushPreservesTabs()
    {
        string cbzPath = Path.Combine(_tempDir, "session.cbz");
        using (var bmp = new SkiaSharp.SKBitmap(16, 16))
        {
            bmp.Erase(SkiaSharp.SKColors.CornflowerBlue);
            using var img = SkiaSharp.SKImage.FromBitmap(bmp);
            using var png = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
            using var fs = File.Create(cbzPath);
            using var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create);
            var entry = zip.CreateEntry("001.png");
            using var es = entry.Open();
            png.SaveTo(es);
        }

        var db = new AppDatabase(Path.Combine(_tempDir, "session.db"));
        var sessionRepo = new SessionRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var annRepo = new EbookAnnotationRepository(db);
        var presetRepo = new EffectPresetRepository(db);
        var expRepo = new ExplorerRepository(db);
        var scRepo = new ShortcutRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        var imgProc = new ImageProcessingService();
        var log = new LogService(settings, settingsRepo);
        var tts = new LupasReader.Services.Epub.NullTtsService();
        var dict = new LupasReader.Services.Epub.DictionaryService();
        var coverSvc = new ExplorerCoverService(imgProc);
        var shortcuts = new ShortcutService(scRepo);
        var libVm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, log);
        var expVm = new ExplorerViewModel(expRepo, libRepo, settingsRepo, coverSvc, imgProc, settings, loc, log);
        var settingsVm = new SettingsViewModel(settingsRepo, db, thumbRepo, expRepo, log, loc, settings, dict);
        var helpVm = new HelpDialogViewModel(loc, db, shortcuts);
        var exportVm = new ExportDialogViewModel(new CbzExportService(imgProc), new EpubExportService(imgProc, log), new PdfExportService(imgProc), settingsRepo, loc, settings);
        var batchVm = new BatchExportViewModel(new CbzExportService(imgProc), settings, loc, presetRepo, log);

        using var vm = new MainWindowViewModel(
            settingsRepo, libRepo, db, thumbRepo, sessionRepo, annRepo, presetRepo,
            imgProc, log, tts, dict, loc, settings, libVm, expVm, settingsVm, helpVm, exportVm, batchVm, shortcuts);

        await vm.OpenComicAsync(cbzPath, openInNewTabIfReading: true);
        // Varios PersistSession en cadena (coalescing) + flush síncrono al cerrar.
        vm.PersistSession();
        vm.PersistSession();
        vm.SaveAllOnShutdown();

        var saved = sessionRepo.GetTabs();
        Assert.Equal(2, saved.Count); // library:// + la obra
        Assert.Contains(saved, t => t.FilePath == "library://");
        Assert.Contains(saved, t => string.Equals(t.FilePath, cbzPath, StringComparison.OrdinalIgnoreCase));
    }

    // ── PERF-06: listado de colecciones sin BLOBs; portada bajo demanda ──

    [Fact]
    public void GetAllCollections_IsLightweight_AndCoverLoadsOnDemand()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "covers.db"));
        var repo = new LibraryRepository(db);

        var withCover = repo.CreateCollection("ConPortada");
        var withoutCover = repo.CreateCollection("SinPortada");
        var bytes = new byte[] { 1, 2, 3, 4, 5 };
        repo.SetCollectionCover(withCover.Id, bytes);

        var all = repo.GetAllCollections();
        Assert.Equal(2, all.Count);

        var c1 = all.Single(c => c.Id == withCover.Id);
        Assert.True(c1.HasCustomCover);
        Assert.Null(c1.CustomCoverBytes); // el BLOB no se carga en el listado

        var c2 = all.Single(c => c.Id == withoutCover.Id);
        Assert.False(c2.HasCustomCover);

        Assert.Equal(bytes, repo.GetCollectionCover(withCover.Id));
        Assert.Null(repo.GetCollectionCover(withoutCover.Id));
        Assert.Null(repo.GetCollectionCover(999999));
    }

    // ── A3: drag async mueve selección y emite el mismo toast ──

    [Fact]
    public async Task MoveSelectionToCollectionAsync_MovesFilesAndEmitsToast()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "drag_async.db"));
        var repo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        var vm = new LibraryViewModel(repo, settingsRepo, settings, loc, null!);

        var target = repo.CreateCollection("Favoritos");
        var f1 = Path.Combine(_tempDir, "1.cbz");
        var f2 = Path.Combine(_tempDir, "2.cbz");
        File.WriteAllText(f1, "1");
        File.WriteAllText(f2, "2");
        repo.TouchOpened(f1, 10, new ComicImageSettings());
        repo.TouchOpened(f2, 10, new ComicImageSettings());
        await vm.RefreshAsync();

        string? toast = null;
        vm.ToastRequested += msg => toast = msg;

        var result = await vm.MoveSelectionToCollectionAsync([f1, f2], [], target.Id);
        Assert.Equal(2, result.MovedFiles);
        Assert.Equal(0, result.MovedCollections);
        Assert.Equal(0, result.FailedCollections);
        Assert.Equal(target.Id, repo.GetByPath(f1)!.CollectionId);
        Assert.Equal(target.Id, repo.GetByPath(f2)!.CollectionId);
        Assert.Equal(loc.Translate("toast.itemsMovedToCollection", ("count", 2), ("target", "Favoritos")), toast);
    }
}