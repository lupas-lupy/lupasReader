using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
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

public sealed class SearchFilterHighlightTests : IDisposable
{
    private readonly string _tempDir;

    public SearchFilterHighlightTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_SearchUi_{Guid.NewGuid():N}");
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
    public void LibrarySearchBox_AppliesGreenBackgroundWhenFilterActive_AndRestoresWhenCleared()
    {
        var (mainVm, _, _) = CreateMainVm("lib_ui.db");
        using (mainVm)
        {
            var view = new LibraryView { DataContext = mainVm };
            var window = new Window { Content = view, Width = 1024, Height = 700 };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var searchBox = view.FindControl<TextBox>("LibrarySearchBox");
            Assert.NotNull(searchBox);

            var activeBrush = ResolveThemeBrush("FilterActiveBgBrush");
            var normalBrush = ResolveThemeBrush("BgInputBrush");

            Assert.DoesNotContain("filter-active", searchBox.Classes);
            Assert.Equal(GetColor(normalBrush), GetColor(searchBox.Background));

            mainVm.Library.SearchQuery = "batman";
            Dispatcher.UIThread.RunJobs();

            Assert.Contains("filter-active", searchBox.Classes);
            Assert.Equal(GetColor(activeBrush), GetColor(searchBox.Background));

            mainVm.Library.SearchQuery = "";
            Dispatcher.UIThread.RunJobs();

            Assert.DoesNotContain("filter-active", searchBox.Classes);
            Assert.Equal(GetColor(normalBrush), GetColor(searchBox.Background));

            window.Close();
        }
    }

    [AvaloniaFact]
    public void ExplorerSearchBox_AppliesGreenBackgroundWhenFilterActive_AndRestoresWhenCleared()
    {
        var (mainVm, _, expVm) = CreateMainVm("exp_ui.db");
        using (mainVm)
        {
            var view = new ExplorerView { DataContext = expVm };
            var window = new Window { Content = view, Width = 1024, Height = 700 };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var searchBox = view.FindControl<TextBox>("ExplorerSearchBox");
            Assert.NotNull(searchBox);

            var activeBrush = ResolveThemeBrush("FilterActiveBgBrush");
            var normalBrush = ResolveThemeBrush("BgInputBrush");

            Assert.DoesNotContain("filter-active", searchBox.Classes);
            Assert.Equal(GetColor(normalBrush), GetColor(searchBox.Background));

            expVm.SearchQuery = "alpha";
            Dispatcher.UIThread.RunJobs();

            Assert.Contains("filter-active", searchBox.Classes);
            Assert.Equal(GetColor(activeBrush), GetColor(searchBox.Background));

            expVm.SearchQuery = "";
            Dispatcher.UIThread.RunJobs();

            Assert.DoesNotContain("filter-active", searchBox.Classes);
            Assert.Equal(GetColor(normalBrush), GetColor(searchBox.Background));

            window.Close();
        }
    }

    [AvaloniaFact]
    public void ExplorerViewModel_ClearingSearchFilter_LoadsPreviouslyHiddenCoversWithoutDroppingLoadedOne()
    {
        string folder = Path.Combine(_tempDir, "comics");
        Directory.CreateDirectory(folder);
        CreateSampleCbz(Path.Combine(folder, "alpha.cbz"), SKColors.Crimson);
        CreateSampleCbz(Path.Combine(folder, "beta.cbz"), SKColors.RoyalBlue);

        var db = new AppDatabase(Path.Combine(_tempDir, "exp_covers.db"));
        var expRepo = new ExplorerRepository(db);
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var imgProc = new ImageProcessingService();
        var coverSvc = new ExplorerCoverService(imgProc);
        var log = new LogService(settings, settingsRepo);

        using var exp = new ExplorerViewModel(expRepo, libRepo, settingsRepo, coverSvc, imgProc, settings, loc, log)
        {
            SearchDebounceMs = 0
        };

        exp.SearchQuery = "alpha";
        exp.NavigateTo(folder);

        // Esperar a que cargue alpha.cbz con su portada mientras beta.cbz está oculto por el filtro.
        Assert.True(WaitUntil(() =>
        {
            Dispatcher.UIThread.RunJobs();
            return exp.Files.Count == 1 && exp.Files[0].HasCover;
        }, timeoutMs: 8000), "alpha.cbz should finish loading its cover while filtered.");

        var alphaItem = exp.Files[0];
        var alphaCoverBefore = alphaItem.CoverImage;
        Assert.NotNull(alphaCoverBefore);

        // Limpiar el filtro: debe aparecer beta.cbz y cargarse su portada, conservando la de alpha.cbz.
        exp.SearchQuery = "";

        Assert.True(WaitUntil(() =>
        {
            Dispatcher.UIThread.RunJobs();
            return exp.Files.Count == 2 && exp.Files.All(f => f.HasCover);
        }, timeoutMs: 8000), "beta.cbz should load its cover after clearing the search filter.");

        var alphaAfter = exp.Files.Single(f => f.Name == "alpha.cbz");
        var betaAfter = exp.Files.Single(f => f.Name == "beta.cbz");

        Assert.Same(alphaCoverBefore, alphaAfter.CoverImage);
        Assert.True(betaAfter.HasCover);
        Assert.NotNull(betaAfter.CoverImage);
    }

    private (MainWindowViewModel Main, LibraryViewModel Lib, ExplorerViewModel Exp) CreateMainVm(string dbName)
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
        var coverSvc = new ExplorerCoverService(imgProc);
        var dict = new DictionaryService();
        var shortcuts = new ShortcutService(new ShortcutRepository(db));
        var libVm = new LibraryViewModel(libRepo, settingsRepo, settings, loc, log);
        var expVm = new ExplorerViewModel(expRepo, libRepo, settingsRepo, coverSvc, imgProc, settings, loc, log)
        {
            SearchDebounceMs = 0
        };
        var settingsVm = new SettingsViewModel(settingsRepo, db, thumbRepo, expRepo, log, loc, settings, dict);
        var helpVm = new HelpDialogViewModel(loc, db, shortcuts);
        var exportVm = new ExportDialogViewModel(new CbzExportService(imgProc), new EpubExportService(imgProc), new PdfExportService(imgProc), settingsRepo, loc, settings);
        var batchVm = new BatchExportViewModel(new CbzExportService(imgProc), settings, loc, presetRepo, log);
        var mainVm = new MainWindowViewModel(
            settingsRepo, libRepo, db, thumbRepo, sessionRepo, annRepo, presetRepo, imgProc, log,
            ttsService: new NullTtsService(), dictionaryService: dict, loc, settings,
            libVm, expVm, settingsVm, helpVm, exportVm, batchVm, shortcuts);
        return (mainVm, libVm, expVm);
    }

    private static IBrush ResolveThemeBrush(string key)
    {
        var app = Application.Current!;
        Assert.True(app.TryFindResource(key, app.ActualThemeVariant, out var res));
        return Assert.IsAssignableFrom<IBrush>(res);
    }

    private static Color? GetColor(IBrush? brush)
        => brush is ISolidColorBrush scb ? scb.Color : null;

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

    private static void CreateSampleCbz(string path, SKColor color)
    {
        using var bmp = new SKBitmap(64, 96, SKColorType.Bgra8888, SKAlphaType.Premul);
        bmp.Erase(color);
        using var img = SKImage.FromBitmap(bmp);
        using var png = img.Encode(SKEncodedImageFormat.Png, 90);
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("001.png");
        using var es = entry.Open();
        png.SaveTo(es);
    }
}
