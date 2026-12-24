using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Ocr;
using LupasReader.Services.Sources;
using LupasReader.ViewModels;
using SkiaSharp;
using Xunit;

namespace LupasReader.HeadlessTests;

public sealed class DispatcherDependentViewModelTests : IDisposable
{
    private readonly string _tempDir;

    public DispatcherDependentViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LupasReader_DispatcherVmTests_" + Guid.NewGuid().ToString("N"));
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

    private static void WaitForUiCondition(Func<bool> predicate, int timeoutMs = 4000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            Dispatcher.UIThread.RunJobs();
            if (predicate())
                return;
            Thread.Sleep(15);
        }
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task ExplorerViewModel_AddSelectedToLibraryInCollectionAsync_AddsSingleFileToCollection()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "exp_file_col.db"));
        var explorerRepo = new ExplorerRepository(db);
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        var imgSvc = new ImageProcessingService();
        var coverSvc = new ExplorerCoverService(imgSvc);

        var folderPath = Path.Combine(_tempDir, "SingleFileFolder");
        Directory.CreateDirectory(folderPath);
        var cbz1 = CreateSampleCbz("single.cbz");
        var dest1 = Path.Combine(folderPath, "single.cbz");
        File.Copy(cbz1, dest1);

        var col = libRepo.CreateCollection("Favoritos");
        using var expVm = new ExplorerViewModel(explorerRepo, libRepo, settingsRepo, coverSvc, imgSvc, settings, loc);
        expVm.NavigateTo(folderPath);

        WaitForUiCondition(() => expVm.DisplayItems.OfType<ExplorerFileItemViewModel>().Any());
        var fileItem = Assert.Single(expVm.DisplayItems.OfType<ExplorerFileItemViewModel>());
        expVm.SelectFile(fileItem, ctrl: false, shift: false, isRightClick: false);

        await expVm.AddSelectedToLibraryInCollectionAsync(col.Id);

        var entry = libRepo.GetByPath(dest1);
        Assert.NotNull(entry);
        Assert.Equal(col.Id, entry!.CollectionId);
        Assert.True(fileItem.IsInLibrary);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void ExplorerViewModel_TypeAheadSelect_SupportsPrefixCyclingAndTimeout()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "exp_typeahead.db"));
        var explorerRepo = new ExplorerRepository(db);
        var libRepo = new LibraryRepository(db);
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        var loc = new LocalizationService();
        var imgSvc = new ImageProcessingService();
        var coverSvc = new ExplorerCoverService(imgSvc);

        var folderPath = Path.Combine(_tempDir, "TypeAheadFolder");
        Directory.CreateDirectory(folderPath);
        Directory.CreateDirectory(Path.Combine(folderPath, "AlphaDir"));
        var sample = CreateSampleCbz("sample_ta.cbz");
        File.Copy(sample, Path.Combine(folderPath, "Asterix.cbz"));
        File.Copy(sample, Path.Combine(folderPath, "Sandman.cbz"));
        File.Copy(sample, Path.Combine(folderPath, "Spider-Man.cbz"));

        using var expVm = new ExplorerViewModel(explorerRepo, libRepo, settingsRepo, coverSvc, imgSvc, settings, loc);
        expVm.NavigateTo(folderPath);

        WaitForUiCondition(() => expVm.DisplayItems.Count >= 4);

        var t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        // Multi-char prefix: "s" -> Sandman.cbz, then "p" -> Spider-Man.cbz
        int idxS = expVm.TypeAheadSelect("s", t0);
        Assert.True(idxS >= 0);
        Assert.Equal("Sandman.cbz", ((ExplorerFileItemViewModel)expVm.DisplayItems[idxS]).Name);

        int idxSp = expVm.TypeAheadSelect("p", t0.AddMilliseconds(200));
        Assert.True(idxSp >= 0);
        Assert.Equal("Spider-Man.cbz", ((ExplorerFileItemViewModel)expVm.DisplayItems[idxSp]).Name);

        // After timeout (>900ms), repeated 'a' cycles AlphaDir -> Asterix.cbz
        int idxA1 = expVm.TypeAheadSelect("a", t0.AddSeconds(2));
        Assert.True(idxA1 >= 0);
        Assert.Equal("AlphaDir", ((ExplorerFolderItemViewModel)expVm.DisplayItems[idxA1]).Name);

        int idxA2 = expVm.TypeAheadSelect("a", t0.AddSeconds(2.2));
        Assert.True(idxA2 >= 0);
        Assert.Equal("Asterix.cbz", ((ExplorerFileItemViewModel)expVm.DisplayItems[idxA2]).Name);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task ReaderViewModel_GuidedView_SavesAndRestoresModesAndNavigatesPanels()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "guided_view.db"));
        var settingsRepo = new SettingsRepository(db);
        var libRepo = new LibraryRepository(db);
        var thumbRepo = new ThumbnailCacheRepository(db);
        var settings = new AppSettings { ViewMode = ViewMode.Double, FitMode = FitMode.Original };
        var loc = new LocalizationService();
        var imgSvc = new ImageProcessingService();

        // Create 2-page CBZ where page 0 has 2 panels
        var cbzPath = Path.Combine(_tempDir, "guided_test.cbz");
        byte[] twoPanelBytes;
        using (var bmp = new SKBitmap(400, 600, SKColorType.Bgra8888, SKAlphaType.Premul))
        {
            using (var c = new SKCanvas(bmp))
            {
                c.Clear(SKColors.White);
                using var p = new SKPaint { Color = SKColors.Navy };
                c.DrawRect(20, 20, 360, 260, p);
                c.DrawRect(20, 320, 360, 260, p);
            }
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 90);
            twoPanelBytes = data.ToArray();
        }
        using (var fs = File.Create(cbzPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            for (int i = 0; i < 2; i++)
            {
                var entry = zip.CreateEntry($"p{i:D2}.png");
                using var es = entry.Open();
                es.Write(twoPanelBytes);
            }
        }

        using var source = ComicSourceFactory.Open(cbzPath);
        using var vm = new ReaderViewModel(
            source, imgSvc, libRepo, thumbRepo, settings, loc,
            new ComicImageSettings(), 0, () => { },
            settingsRepo: settingsRepo, ocrService: new FakeOcrService());

        await vm.RenderCurrentPageAsync();
        vm.SetZoomFromDoubleClick(1.75);

        vm.ToggleGuidedView();
        WaitForUiCondition(() => vm.TotalPanelsInPage == 2);

        Assert.True(vm.IsGuidedViewActive);
        Assert.Equal(ViewMode.Single, vm.ViewMode);
        Assert.False(vm.CanSwitchToDoubleOrWebtoon);
        Assert.False(vm.CanChangeFitOrZoom);
        Assert.False(vm.CanZoomManually);
        Assert.Equal(2, vm.TotalPanelsInPage);
        Assert.Equal(0, vm.CurrentPanelIndex);
        Assert.Equal("1 / 2", vm.GuidedPanelLabel);

        vm.NextPanel();
        Assert.Equal(1, vm.CurrentPanelIndex);
        Assert.Equal("2 / 2", vm.GuidedPanelLabel);

        // Persist AutoTts & AutoAdvance
        vm.GuidedViewAutoTts = true;
        vm.GuidedViewAutoAdvance = true;
        vm.FlushPendingOcrSettingsSave();
        var reloaded = settingsRepo.Load();
        Assert.True(reloaded.GuidedViewAutoTts);
        Assert.True(reloaded.GuidedViewAutoAdvance);

        // Exit Guided View restores previous mode/fit/zoom
        vm.ToggleGuidedView();
        Assert.False(vm.IsGuidedViewActive);
        Assert.Equal(ViewMode.Double, vm.ViewMode);
        Assert.Equal(FitMode.Original, vm.FitMode);
        Assert.Equal(1.75, vm.ZoomFactor);
        Dispatcher.UIThread.RunJobs();
    }

    private string CreateSampleCbz(string fileName)
    {
        string path = Path.Combine(_tempDir, fileName);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var bmp = new SKBitmap(16, 24);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.SteelBlue);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        byte[] png = data.ToArray();

        var entry = zip.CreateEntry("001.png");
        using var s = entry.Open();
        s.Write(png);
        return path;
    }

    private sealed class FakeOcrService : IOcrService
    {
        public bool IsSupported => true;

        public IReadOnlyList<OcrLanguageOption> GetAvailableLanguages(string systemLanguageLabel) =>
        [
            new("auto", systemLanguageLabel),
            new("en-US", "English (US)")
        ];

        public Task<OcrRecognitionResult> RecognizeAsync(SKBitmap bitmap, string? languageTag, CancellationToken ct = default)
            => Task.FromResult(new OcrRecognitionResult(true, $"TEXT-{languageTag ?? "auto"}"));
    }
}
