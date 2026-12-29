using System.IO.Compression;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 6C (Shell ciclo de vida):
/// - SHL-05: RefreshPluginsInfoAsync dispara PluginsChanged.
/// - SHL-20: OpenComicAsync evita pestañas duplicadas ante doble clic concurrente y CloseTab limpia IsAdjacentComicDialogOpen.
/// </summary>
public sealed class Block6CShellLifecycleTests : IDisposable
{
    private readonly string _tempDir;

    public Block6CShellLifecycleTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "lupas_block6c_tests_" + Guid.NewGuid().ToString("N"));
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

    private MainWindowViewModel CreateMainVm(string dbName, out SettingsViewModel settingsVm)
    {
        var db = new AppDatabase(Path.Combine(_tempDir, dbName));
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
        var tts = new NullTtsService();
        var dict = new DictionaryService();
        var coverSvc = new ExplorerCoverService(imgProc);
        var shortcuts = new ShortcutService(scRepo);
        shortcuts.Load();
        var libVm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, log);
        var expVm = new ExplorerViewModel(expRepo, libRepo, settingsRepo, coverSvc, imgProc, settings, loc, log);
        settingsVm = new SettingsViewModel(settingsRepo, db, thumbRepo, expRepo, log, loc, settings, dict);
        var helpVm = new HelpDialogViewModel(loc, db, shortcuts);
        var exportVm = new ExportDialogViewModel(new CbzExportService(imgProc), new EpubExportService(imgProc, log), new PdfExportService(imgProc), settingsRepo, loc, settings);
        var batchVm = new BatchExportViewModel(new CbzExportService(imgProc), settings, loc, presetRepo, log);

        return new MainWindowViewModel(
            settingsRepo, libRepo, db, thumbRepo, sessionRepo, annRepo, presetRepo,
            imgProc, log, tts, dict, loc, settings, libVm, expVm, settingsVm, helpVm, exportVm, batchVm, shortcuts);
    }

    private string CreateTinyCbz(string name)
    {
        string path = Path.Combine(_tempDir, name);
        byte[] png;
        using (var bmp = new SKBitmap(16, 16))
        {
            bmp.Erase(SKColors.DodgerBlue);
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 90);
            png = data.ToArray();
        }

        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("001.png");
        using var es = entry.Open();
        es.Write(png);
        return path;
    }

    [Fact]
    public async Task MainWindowViewModel_OpenComicAsync_ConcurrentDoubleClickDoesNotDuplicateTab()
    {
        string cbz = CreateTinyCbz("doubleclick.cbz");
        using var vm = CreateMainVm("shl20_dup.db", out _);

        var t1 = vm.OpenComicAsync(cbz, openInNewTabIfReading: true, addToLibrary: false);
        var t2 = vm.OpenComicAsync(cbz, openInNewTabIfReading: true, addToLibrary: false);
        await Task.WhenAll(t1, t2);

        int readerTabsForComic = vm.Tabs.Count(t =>
            t.IsReaderMode && string.Equals(t.Reader?.ComicPath, cbz, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, readerTabsForComic);
    }

    [Fact]
    public void MainWindowViewModel_CloseTab_ClearsPendingAdjacentDialog()
    {
        using var vm = CreateMainVm("shl20_close.db", out _);
        vm.NewTab();
        vm.IsAdjacentComicDialogOpen = true;

        vm.CloseTab(vm.ActiveTab);
        Assert.False(vm.IsAdjacentComicDialogOpen);
    }

    [Fact]
    public async Task SettingsViewModel_RefreshPluginsInfoAsync_RaisesPluginsChanged()
    {
        using var vm = CreateMainVm("shl05.db", out var settingsVm);
        int fired = 0;
        settingsVm.PluginsChanged += () => Interlocked.Increment(ref fired);

        await settingsVm.RefreshPluginsInfoAsync();
        Assert.True(fired >= 1);
    }
}
