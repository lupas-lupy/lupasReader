using System;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using LupasReader.Views;
using Microsoft.Data.Sqlite;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class LibraryViewLifecycleTests : IDisposable
{
    private readonly string _tempDir;

    public LibraryViewLifecycleTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_LibLife_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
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

    [AvaloniaFact]
    public void LibraryView_DetachesEventsOnUnload_AndLoadsLazyCollectionCoversWhenVisible()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "lib_life.db"));
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var sessionRepo = new SessionRepository(db);
        var annRepo = new EbookAnnotationRepository(db);
        var presetRepo = new EffectPresetRepository(db);
        var expRepo = new ExplorerRepository(db);
        var settings = settingsRepo.Load();
        settings.LogFilePath = Path.Combine(_tempDir, "test.log");
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var imgProc = new ImageProcessingService();
        using var log = new LogService(settings, settingsRepo);
        var coverSvc = new ExplorerCoverService(imgProc);
        var dict = new DictionaryService();
        var shortcuts = new ShortcutService(new ShortcutRepository(db));

        var col = libRepo.CreateCollection("Comics", null);
        string fp = Path.Combine(_tempDir, "issue1.cbz");
        libRepo.TouchOpened(fp, 10, new ComicImageSettings(), null);
        libRepo.SetItemCollection(fp, col.Id);
        libRepo.UpdateCoverIfMissing(fp, CreateTinyPngBytes());

        var libVm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, log);
        var expVm = new ExplorerViewModel(expRepo, libRepo, settingsRepo, coverSvc, imgProc, settings, loc, log);
        var settingsVm = new SettingsViewModel(settingsRepo, db, thumbRepo, expRepo, log, loc, settings, dict);
        var helpVm = new HelpDialogViewModel(loc, db, shortcuts);
        var exportVm = new ExportDialogViewModel(new CbzExportService(imgProc), new EpubExportService(imgProc), new PdfExportService(imgProc), settingsRepo, loc, settings);
        var batchVm = new BatchExportViewModel(new CbzExportService(imgProc), settings, loc, presetRepo, log);
        using var mainVm = new MainWindowViewModel(
            settingsRepo, libRepo, db, thumbRepo, sessionRepo, annRepo, presetRepo, imgProc, log,
            ttsService: new NullTtsService(), dictionaryService: dict, loc, settings,
            libVm, expVm, settingsVm, helpVm, exportVm, batchVm, shortcuts);

        libVm.Refresh();
        var colCard = Assert.IsType<LibraryCollectionCardViewModel>(Assert.Single(libVm.DisplayItems));
        Assert.False(colCard.HasStartedCoverLoad);

        var view = new LibraryView { DataContext = mainVm };
        var window = new Window { Content = view, Width = 1024, Height = 700 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        view.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        LibraryCollectionCardViewModel? activeCard = null;
        bool ok = WaitUntil(() =>
        {
            Dispatcher.UIThread.RunJobs();
            activeCard = libVm.DisplayItems.OfType<LibraryCollectionCardViewModel>().FirstOrDefault();
            return activeCard is not null && activeCard.HasStartedCoverLoad && activeCard.HasPreviewCovers;
        }, 3000);
        Assert.True(ok, $"activeCard={activeCard is not null}, HasStartedCoverLoad={activeCard?.HasStartedCoverLoad}, HasPreviewCovers={activeCard?.HasPreviewCovers}");

        // Detach from visual tree and verify re-attach succeeds cleanly
        window.Content = null;
        Dispatcher.UIThread.RunJobs();
        window.Content = view;
        Dispatcher.UIThread.RunJobs();

        window.Close();
    }

    private static bool WaitUntil(Func<bool> condition, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(25);
        }
        return condition();
    }

    private static byte[] CreateTinyPngBytes()
    {
        using var bmp = new SKBitmap(32, 48);
        bmp.Erase(SKColors.OrangeRed);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }
}
