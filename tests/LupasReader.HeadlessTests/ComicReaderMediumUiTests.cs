using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using LupasReader.Controls;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Ocr;
using LupasReader.Services.Sources;
using LupasReader.ViewModels;
using LupasReader.Views;
using Microsoft.Data.Sqlite;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class ComicReaderMediumUiTests : IDisposable
{
    private readonly string _tempDir;

    public ComicReaderMediumUiTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_ComicMedUi_{Guid.NewGuid():N}");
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
    public void ComicCanvasControl_GuidedView_StopsAnimTimerOnDetach_AndRoutesWheel()
    {
        var canvas = new ComicCanvasControl { IsGuidedView = true, Width = 800, Height = 600 };
        var win = new Window { Content = canvas, Width = 800, Height = 600 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        int wheelDelta = 0;
        canvas.GuidedPanelWheelRequested += d => wheelDelta = d;

        canvas.RaiseEvent(new PointerWheelEventArgs(
            canvas,
            new Pointer(1, PointerType.Mouse, true),
            win,
            new Point(100, 100),
            0,
            new PointerPointProperties(),
            KeyModifiers.None,
            new Vector(0, -1))
        {
            RoutedEvent = InputElement.PointerWheelChangedEvent
        });
        Assert.Equal(1, wheelDelta);

        var bmp = new SKBitmap(400, 600);
        var shared = new SharedBitmap(bmp);
        canvas.LeftBitmap = shared;
        canvas.GuidedPanelRect = new SKRectI(0, 0, 100, 100);
        Assert.True(canvas.IsGuidedAnimTimerRunningForTest);

        // Detach must stop the 16 ms animation timer immediately.
        win.Content = null;
        Dispatcher.UIThread.RunJobs();
        Assert.False(canvas.IsGuidedAnimTimerRunningForTest);

        shared.Release();
        win.Close();
    }

    [AvaloniaFact]
    public void ReaderView_OcrOverlay_PointerCaptureLostHidesRect_AndWebtoonCtrlWheelZooms()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "rv_med.db"));
        var settings = new SettingsRepository(db).Load();
        settings.ViewMode = ViewMode.Webtoon;
        using var vm = new ReaderViewModel(
            new FakeSource(),
            new ImageProcessingService(),
            new LibraryRepository(db),
            new ThumbnailCacheRepository(db),
            settings,
            new LocalizationService(),
            new ComicImageSettings { ViewMode = ViewMode.Webtoon },
            initialPage: 0,
            onSessionChanged: () => { },
            ocrService: new StubOcr(),
            ttsService: new NullTtsService(),
            isNotInLibrary: true);

        var view = new ReaderView { DataContext = vm };
        var win = new Window { Content = view, Width = 900, Height = 650 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var overlay = view.FindControl<Panel>("OcrSelectionOverlay");
        var rect = view.FindControl<Control>("OcrSelectionRect");
        Assert.NotNull(overlay);
        Assert.NotNull(rect);

        // COMIC-18: PointerCaptureLost hides selection rect
        rect.IsVisible = true;
        overlay.RaiseEvent(new PointerCaptureLostEventArgs(
            overlay,
            new Pointer(1, PointerType.Mouse, true))
        {
            RoutedEvent = InputElement.PointerCaptureLostEvent
        });
        Assert.False(rect.IsVisible);

        // COMIC-17: Ctrl+Wheel on OCR overlay in Webtoon mode zooms via _vm.ZoomIn()
        double initialZoom = vm.ZoomFactor;
        overlay.RaiseEvent(new PointerWheelEventArgs(
            overlay,
            new Pointer(1, PointerType.Mouse, true),
            win,
            new Point(200, 200),
            0,
            new PointerPointProperties(),
            KeyModifiers.Control,
            new Vector(0, 1))
        {
            RoutedEvent = InputElement.PointerWheelChangedEvent
        });
        Assert.True(vm.ZoomFactor > initialZoom);

        // COMIC-16: Double tap does not change zoom in Guided View
        vm.ToggleGuidedView();
        double guidedZoom = vm.ZoomFactor;
        var canvas = view.FindControl<ComicCanvasControl>("CanvasControl")!;
        canvas.RaiseEvent(new TappedEventArgs(
            InputElement.DoubleTappedEvent,
            new PointerEventArgs(InputElement.PointerPressedEvent, canvas, new Pointer(1, PointerType.Mouse, true), win, new Point(100, 100), 0, new PointerPointProperties(), KeyModifiers.None)));
        Assert.Equal(guidedZoom, vm.ZoomFactor);

        win.Close();
    }

    private sealed class FakeSource : IComicSource
    {
        private readonly byte[] _png;
        public string FilePath => "fake.cbz";
        public System.Collections.Generic.IReadOnlyList<ComicPage> Pages { get; }
        public System.Collections.Generic.IReadOnlyList<ChapterInfo> Chapters { get; } = [];
        public ComicMetadata? Metadata => null;
        public bool IsSolidStream => false;

        public FakeSource()
        {
            using var bmp = new SKBitmap(40, 60);
            bmp.Erase(SKColors.DarkSlateGray);
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 90);
            _png = data.ToArray();
            Pages = [new ComicPage(0, "001.png", "001.png", "", "001.png")];
        }

        public Task<byte[]?> GetPageBytesAsync(int pageIndex, CancellationToken ct = default)
            => Task.FromResult<byte[]?>(_png);
        public Task<SKBitmap?> DecodePageAsync(int pageIndex, CancellationToken ct = default)
            => Task.FromResult<SKBitmap?>(SKBitmap.Decode(_png));
        public Task<ImageMetadataInfo?> GetPageInfoAsync(int pageIndex, CancellationToken ct = default)
            => Task.FromResult<ImageMetadataInfo?>(new ImageMetadataInfo(40, 60, 32, "PNG"));
        public void Dispose() { }
    }

    private sealed class StubOcr : IOcrService
    {
        public bool IsSupported => true;
        public System.Collections.Generic.IReadOnlyList<OcrLanguageOption> GetAvailableLanguages(string systemLabel)
            => [new OcrLanguageOption(OcrLanguageOption.SystemLanguageTag, systemLabel)];
        public Task<OcrRecognitionResult> RecognizeAsync(SKBitmap bitmap, string? languageTag, CancellationToken ct = default)
            => Task.FromResult(new OcrRecognitionResult(true, "Text"));
    }
}
