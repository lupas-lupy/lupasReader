using Avalonia.Threading;
using LupasReader.Data;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Sources;
using LupasReader.ViewModels;
using Microsoft.Data.Sqlite;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// UI-05: OpenClipboardComicAsync tiene una guarda "en progreso" — una
/// pulsación duplicada (Ctrl+V repetido) se ignora en vez de abrir una
/// segunda pestaña efímera, y la guarda se libera al terminar cada llamada.
/// </summary>
public sealed class ClipboardOpenGuardTests : IDisposable
{
    private readonly string _tempDir;

    public ClipboardOpenGuardTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_ClipGuard_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        Dispatcher.UIThread.RunJobs();
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private MainWindowViewModel CreateShell(string dbName)
    {
        var db = new AppDatabase(Path.Combine(_tempDir, dbName));
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var sessionRepo = new SessionRepository(db);
        var annRepo = new EbookAnnotationRepository(db);
        var presetRepo = new EffectPresetRepository(db);
        var expRepo = new ExplorerRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var imgProc = new ImageProcessingService();
        var log = new LogService(settings, settingsRepo);
        var tts = new NullTtsService();
        var dict = new DictionaryService();
        var coverSvc = new ExplorerCoverService(imgProc);
        var shortcuts = new ShortcutService(new ShortcutRepository(db));
        var libVm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, log);
        var expVm = new ExplorerViewModel(expRepo, libRepo, settingsRepo, coverSvc, imgProc, settings, loc, log);
        var settingsVm = new SettingsViewModel(settingsRepo, db, thumbRepo, expRepo, log, loc, settings, dict);
        var helpVm = new HelpDialogViewModel(loc, db, shortcuts);
        var cbzExp = new CbzExportService(imgProc);
        var epubExp = new EpubExportService(imgProc, log);
        var pdfExp = new PdfExportService(imgProc);
        var exportVm = new ExportDialogViewModel(cbzExp, epubExp, pdfExp, settingsRepo, loc, settings, log);
        var batchVm = new BatchExportViewModel(cbzExp, settings, loc, presetRepo, log);

        return new MainWindowViewModel(
            settingsRepo, libRepo, db, thumbRepo, sessionRepo, annRepo, presetRepo,
            imgProc, log, tts, dict, loc, settings, libVm, expVm, settingsVm, helpVm, exportVm, batchVm, shortcuts);
    }

    private static byte[] PngBytes()
    {
        using var bmp = new SKBitmap(8, 6);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [Fact]
    public async Task OpenClipboardComic_DuplicateConcurrentCall_OpensSingleTab_AndGuardReleases()
    {
        using var main = CreateShell("ui05.db");
        var tcs = new TaskCompletionSource<byte[]?>();
        main.RequestClipboardImageAsync = () => tcs.Task;

        int tabsBefore = main.Tabs.Count;

        // Primera llamada en vuelo (bloqueada en la lectura del portapapeles).
        var first = main.OpenClipboardComicAsync();
        // Pulsación duplicada: la guarda la descarta y retorna de inmediato.
        var second = main.OpenClipboardComicAsync();
        await second;
        Assert.Equal(tabsBefore, main.Tabs.Count); // aún no hay pestaña nueva

        // Se libera la primera: crea exactamente UNA pestaña.
        tcs.SetResult(PngBytes());
        await first;
        Assert.Equal(tabsBefore + 1, main.Tabs.Count);

        // La guarda quedó liberada: una llamada posterior (secuencial) funciona.
        var third = main.OpenClipboardComicAsync();
        await third;
        Assert.Equal(tabsBefore + 2, main.Tabs.Count);
    }

    [Fact]
    public async Task OpenClipboardComic_SequentialCalls_EachOpensItsOwnTab()
    {
        using var main = CreateShell("ui05b.db");
        main.RequestClipboardImageAsync = () => Task.FromResult<byte[]?>(PngBytes());

        int tabsBefore = main.Tabs.Count;
        await main.OpenClipboardComicAsync();
        await main.OpenClipboardComicAsync();

        Assert.Equal(tabsBefore + 2, main.Tabs.Count);
        Assert.All(main.Tabs.Skip(tabsBefore), t => Assert.NotNull(t.Reader));
    }
}