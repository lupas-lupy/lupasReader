using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Threading;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Sources;
using LupasReader.ViewModels;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class ComicAndBookHeadlessFixesTests : IDisposable
{
    private readonly string _tempDir;

    public ComicAndBookHeadlessFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LupasReader_ComicBookHeadless_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            Dispatcher.UIThread.RunJobs();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    // ------------------------------------------------------------------
    // COMIC-02: ThumbnailItemViewModel disposal & TOCTOU safety
    // ------------------------------------------------------------------

    [AvaloniaFact]
    public void ThumbnailItemViewModel_Dispose_And_ReaderDispose_ClearAndDisposeAllThumbnails()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "thumb_dispose.db"));
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var imgProc = new ImageProcessingService();

        string cbzPath = CreateSampleCbz(Path.Combine(_tempDir, "thumbs.cbz"), 3);
        using var src = ComicSourceFactory.Open(cbzPath);
        var reader = new ReaderViewModel(
            src,
            imgProc,
            libRepo,
            thumbRepo,
            settings,
            loc,
            new ComicImageSettings(),
            initialPage: 0,
            onSessionChanged: () => { },
            settingsRepo: settingsRepo,
            ttsService: new NullTtsService());

        Assert.Equal(3, reader.Thumbnails.Count);

        var thumb0 = reader.Thumbnails[0];
        var thumb1 = reader.Thumbnails[1];
        var bmp0 = CreateTinyBitmap();
        var bmp1 = CreateTinyBitmap();
        thumb0.ThumbnailBitmap = bmp0;
        thumb1.ThumbnailBitmap = bmp1;

        reader.Dispose();
        Dispatcher.UIThread.RunJobs();

        Assert.Empty(reader.Thumbnails);
        Assert.Null(thumb0.ThumbnailBitmap);
        Assert.Null(thumb1.ThumbnailBitmap);

        // Avalonia nulls PlatformImpl on Dispose, so Lock() throws NullReferenceException/ObjectDisposedException.
        var ex0 = Record.Exception(() => bmp0.Lock());
        var ex1 = Record.Exception(() => bmp1.Lock());
        Assert.True(ex0 is ObjectDisposedException or NullReferenceException, $"Expected disposed bitmap exception, got: {ex0?.GetType().Name}");
        Assert.True(ex1 is ObjectDisposedException or NullReferenceException, $"Expected disposed bitmap exception, got: {ex1?.GetType().Name}");
    }

    [AvaloniaFact]
    public void ThumbnailItemViewModel_PostLoadedBitmap_ToctouCancelledBeforeUiRuns_DisposesBitmap()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "thumb_toctou.db"));
        var thumbRepo = new ThumbnailCacheRepository(db);
        var settings = new AppSettings();
        using var gate = new SemaphoreSlim(1, 1);
        using var cts = new CancellationTokenSource();
        string cbzPath = CreateSampleCbz(Path.Combine(_tempDir, "toctou.cbz"), 1);
        using var src = ComicSourceFactory.Open(cbzPath);

        using var thumb = new ThumbnailItemViewModel(0, src, new ImageProcessingService(), thumbRepo, settings, 1, gate, _ => { }, cts.Token);
        var bmp = CreateTinyBitmap();

        // Queue UI assignment while token is still alive, then cancel before dispatcher runs.
        thumb.PostLoadedBitmapForTest(bmp);
        cts.Cancel();

        Dispatcher.UIThread.RunJobs();

        Assert.Null(thumb.ThumbnailBitmap);
        var ex = Record.Exception(() => bmp.Lock());
        Assert.True(ex is ObjectDisposedException or NullReferenceException, $"Expected disposed bitmap exception, got: {ex?.GetType().Name}");
    }

    // ------------------------------------------------------------------
    // BOOK-01: EpubReaderViewModel.ShowHud must not touch TTS pause/sleep
    // ------------------------------------------------------------------

    [AvaloniaFact]
    public void EpubReaderViewModel_ShowHud_PreservesTtsPauseDelayAndSleepTimer_AndDisposeIsSafe()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "epub_hud.db"));
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");

        string txtPath = Path.Combine(_tempDir, "book.txt");
        File.WriteAllText(txtPath, "Capitulo 1\n\nHola mundo desde un libro de prueba.");
        var book = EpubBook.OpenDocument(txtPath);

        var vm = new EpubReaderViewModel(
            book,
            libRepo,
            settingsRepo,
            settings,
            loc,
            initialChapterIndex: 0,
            onSessionChanged: () => { },
            ttsService: new NullTtsService());

        using var pauseCts = new CancellationTokenSource();
        var sleepTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
        sleepTimer.Start();

        typeof(EpubReaderViewModel).GetField("_ttsPauseDelayCts", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(vm, pauseCts);
        typeof(EpubReaderViewModel).GetField("_ttsSleepTimer", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(vm, sleepTimer);

        vm.ShowHud("Guardado", force: true);
        Dispatcher.UIThread.RunJobs();

        Assert.True(vm.IsHudVisible);
        Assert.Equal("Guardado", vm.HudMessage);
        Assert.False(pauseCts.IsCancellationRequested);
        Assert.True(sleepTimer.IsEnabled);

        // Accessing Token confirms pauseCts was NOT disposed by ShowHud().
        _ = pauseCts.Token;

        // Dispose (and double Dispose) must complete without ObjectDisposedException.
        vm.Dispose();
        Assert.False(sleepTimer.IsEnabled);
        Assert.True(pauseCts.IsCancellationRequested);
        vm.Dispose();
    }

    private static WriteableBitmap CreateTinyBitmap()
        => new(new PixelSize(4, 4), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);

    private static string CreateSampleCbz(string path, int pageCount)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var bmp = new SKBitmap(16, 24);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.MediumPurple);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        byte[] png = data.ToArray();

        for (int i = 0; i < pageCount; i++)
        {
            var entry = zip.CreateEntry($"p{i + 1:000}.png");
            using var s = entry.Open();
            s.Write(png);
        }

        return path;
    }
}
