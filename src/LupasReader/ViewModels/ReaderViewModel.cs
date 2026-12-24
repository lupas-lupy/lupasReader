using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Ocr;
using LupasReader.Services.Sources;
using LupasReader.Services.Translation;
using SkiaSharp;

namespace LupasReader.ViewModels;

public sealed partial class ThumbnailItemViewModel : ViewModelBase, IDisposable
{
    private readonly IComicSource _source;
    private readonly ImageProcessingService _imgProc;
    private readonly ThumbnailCacheRepository _thumbCache;
    private readonly AppSettings _settings;
    private readonly int _totalPages;
    private readonly SemaphoreSlim _gate;
    private readonly Action<bool> _onLoadingChanged;
    private readonly CancellationToken _lifetimeToken;
    private readonly LogService? _log;
    private bool _loading;
    private volatile bool _disposed;

    public int Index { get; }
    public int DisplayNumber => Index + 1;

    [ObservableProperty] private Bitmap? _thumbnailBitmap;
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private bool _isCorrupt;

    public ThumbnailItemViewModel(
        int index,
        IComicSource source,
        ImageProcessingService imgProc,
        ThumbnailCacheRepository thumbCache,
        AppSettings settings,
        int totalPages,
        SemaphoreSlim gate,
        Action<bool> onLoadingChanged,
        CancellationToken lifetimeToken = default,
        LogService? log = null)
    {
        Index = index;
        _source = source;
        _imgProc = imgProc;
        _thumbCache = thumbCache;
        _settings = settings;
        _totalPages = totalPages;
        _gate = gate;
        _onLoadingChanged = onLoadingChanged;
        _lifetimeToken = lifetimeToken;
        _log = log;
    }

    public void EnsureLoaded()
    {
        if (_disposed || ThumbnailBitmap is not null || _loading || _lifetimeToken.IsCancellationRequested) return;
        _loading = true;
        _onLoadingChanged(true);

        _ = Task.Run(async () =>
        {
            bool acquired = false;
            try
            {
                bool useDiskCache = _settings.EnableThumbnailCache && _totalPages >= _settings.ThumbnailCacheMinPages;
                if (useDiskCache)
                {
                    var cachedBytes = _thumbCache.GetThumbnail(_source.FilePath, Index);
                    if (cachedBytes is { Length: > 0 })
                    {
                        using var cachedMs = new MemoryStream(cachedBytes);
                        var cachedBmp = new Bitmap(cachedMs);
                        PostLoadedBitmap(cachedBmp);
                        return;
                    }
                }

                await _gate.WaitAsync(_lifetimeToken).ConfigureAwait(false);
                acquired = true;
                using var bmp = await _source.DecodePageAsync(Index, _lifetimeToken).ConfigureAwait(false);
                if (_disposed || _lifetimeToken.IsCancellationRequested) return;
                if (bmp is null)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!_disposed && !_lifetimeToken.IsCancellationRequested)
                            IsCorrupt = true;
                    });
                    return;
                }
                // Cachear siempre al tamaño grande (310x438) para que al cambiar de tamaño se vea nítido al instante
                using var thumb = _imgProc.CreateThumbnail(bmp, 310, 438);
                using var img = SKImage.FromBitmap(thumb);
                using var data = img.Encode(SKEncodedImageFormat.Jpeg, 80);
                var jpegBytes = data.ToArray();

                if (useDiskCache)
                    _thumbCache.SaveThumbnail(_source.FilePath, Index, jpegBytes);

                using var ms = new MemoryStream(jpegBytes);
                var avBmp = new Bitmap(ms);
                PostLoadedBitmap(avBmp);
            }
            catch (OperationCanceledException)
            {
                // Normal al cerrar pestaña o salir
            }
            catch (ObjectDisposedException) when (_disposed || _lifetimeToken.IsCancellationRequested)
            {
                // Normal al disponer ReaderViewModel mientras carga una miniatura
            }
            catch (Exception ex)
            {
                if (_disposed || _lifetimeToken.IsCancellationRequested) return;
                _log?.Warn("ComicThumb", $"Error cargando miniatura #{Index + 1} en '{_source.FilePath}'", ex);
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_disposed && !_lifetimeToken.IsCancellationRequested)
                        IsCorrupt = true;
                });
            }
            finally
            {
                if (acquired)
                {
                    try { _gate.Release(); } catch (ObjectDisposedException) { }
                }
                _loading = false;
                _onLoadingChanged(false);
            }
        });
    }

    internal void PostLoadedBitmapForTest(Bitmap bmp) => PostLoadedBitmap(bmp);

    private void PostLoadedBitmap(Bitmap bmp)
    {
        if (_disposed || _lifetimeToken.IsCancellationRequested)
        {
            bmp.Dispose();
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            // Re-check inside UI callback to close the TOCTOU window with Dispose()/cancellation.
            if (_disposed || _lifetimeToken.IsCancellationRequested)
            {
                bmp.Dispose();
                return;
            }

            var previous = ThumbnailBitmap;
            ThumbnailBitmap = bmp;
            DisposeBitmapSafely(previous);
        });
    }

    private static void DisposeBitmapSafely(Bitmap? bmp)
    {
        if (bmp is null) return;
        if (Avalonia.Application.Current is not null && Dispatcher.UIThread.CheckAccess())
            Dispatcher.UIThread.Post(() => bmp.Dispose(), DispatcherPriority.Background);
        else
            bmp.Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var old = ThumbnailBitmap;
        ThumbnailBitmap = null;
        DisposeBitmapSafely(old);
    }
}

public sealed partial class ChapterItemViewModel : ViewModelBase
{
    public string DisplayName { get; }
    public int FirstIndex { get; }

    [ObservableProperty] private bool _isActive;

    public ChapterItemViewModel(ChapterInfo info, LocalizationService loc)
    {
        DisplayName = info.IsRoot ? loc["chapters.root"] : info.Name;
        FirstIndex = info.FirstIndex;
    }
}

public sealed partial class WebtoonPageViewModel : ViewModelBase, IDisposable
{
    private readonly PageCacheManager _cache;
    private readonly Func<ComicImageSettings> _getFilters;
    private readonly Func<bool>? _isPreviewOriginal;
    private readonly CancellationToken _lifetimeToken;
    private readonly LogService? _log;
    private int _loadingGeneration = -1;
    private int _generation;

    public int Index { get; }
    public bool HasLoadedBitmap => PageSharedBitmap is not null;

    [ObservableProperty] private SharedBitmap? _pageSharedBitmap;
    [ObservableProperty] private bool _isCorrupt;
    [ObservableProperty] private int _knownWidth;
    [ObservableProperty] private int _knownHeight;

    public WebtoonPageViewModel(
        int index,
        PageCacheManager cache,
        Func<ComicImageSettings> getFilters,
        Func<bool>? isPreviewOriginal = null,
        CancellationToken lifetimeToken = default,
        LogService? log = null)
    {
        Index = index;
        _cache = cache;
        _getFilters = getFilters;
        _isPreviewOriginal = isPreviewOriginal;
        _lifetimeToken = lifetimeToken;
        _log = log;
    }

    private void SetPageSharedBitmap(SharedBitmap? next)
    {
        var prev = PageSharedBitmap;
        PageSharedBitmap = next;
        prev?.Release();
    }

    public void Invalidate()
    {
        Interlocked.Increment(ref _generation);
        SetPageSharedBitmap(null);
        IsCorrupt = false;
    }

    public void Unload()
    {
        Interlocked.Increment(ref _generation);
        SetPageSharedBitmap(null);
    }

    public void ReloadIfLoaded()
    {
        if (PageSharedBitmap is null && !IsCorrupt) return;
        Invalidate();
        EnsureLoaded();
    }

    public void Dispose()
    {
        Interlocked.Increment(ref _generation);
        SetPageSharedBitmap(null);
    }

    public void EnsureLoaded()
    {
        if (PageSharedBitmap is not null || _lifetimeToken.IsCancellationRequested) return;
        int gen = Volatile.Read(ref _generation);
        if (Interlocked.Exchange(ref _loadingGeneration, gen) == gen) return;

        _ = Task.Run(async () =>
        {
            SharedBitmap? shared = null;
            bool transferred = false;
            try
            {
                var filters = _getFilters();
                bool previewOrig = _isPreviewOriginal?.Invoke() == true;
                shared = await _cache.GetPageBitmapAsync(
                    Index,
                    filters.AutoLevels && !previewOrig,
                    filters.AutoCrop && !previewOrig,
                    _lifetimeToken).ConfigureAwait(false);
                if (_lifetimeToken.IsCancellationRequested || gen != Volatile.Read(ref _generation)) return;

                var skBmp = shared?.Bitmap;
                if (shared is null || skBmp is null)
                {
                    _log?.Warn("WebtoonPage", $"Página ilegible o corrupta #{Index + 1}");
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (gen == Volatile.Read(ref _generation))
                            IsCorrupt = true;
                    });
                    return;
                }

                transferred = true;
                var captured = shared;
                Dispatcher.UIThread.Post(() =>
                {
                    if (_lifetimeToken.IsCancellationRequested || gen != Volatile.Read(ref _generation))
                    {
                        captured.Release();
                        return;
                    }
                    IsCorrupt = false;
                    if (captured.Width > 0 && captured.Height > 0)
                    {
                        KnownWidth = captured.Width;
                        KnownHeight = captured.Height;
                    }
                    SetPageSharedBitmap(captured);
                });
            }
            catch (OperationCanceledException)
            {
                // Normal al cerrar pestaña o salir
            }
            catch (ObjectDisposedException) when (_lifetimeToken.IsCancellationRequested)
            {
                // Normal al disponer ReaderViewModel
            }
            catch (Exception ex)
            {
                if (_lifetimeToken.IsCancellationRequested || gen != Volatile.Read(ref _generation)) return;
                _log?.Warn("WebtoonPage", $"Error cargando página webtoon #{Index + 1}", ex);
                Dispatcher.UIThread.Post(() =>
                {
                    if (gen == Volatile.Read(ref _generation))
                        IsCorrupt = true;
                });
            }
            finally
            {
                if (!transferred)
                    shared?.Release();
                Interlocked.CompareExchange(ref _loadingGeneration, -1, gen);
            }
        });
    }

    internal static bool CanDirectCopyBgra8888(SKBitmap skBmp) =>
        skBmp.ColorType == SKColorType.Bgra8888 &&
        skBmp.AlphaType is SKAlphaType.Opaque or SKAlphaType.Premul or SKAlphaType.Unpremul &&
        skBmp.GetPixels() != IntPtr.Zero;

    internal static WriteableBitmap? CreateWriteableBitmap(SKBitmap skBmp)
    {
        if (skBmp.Width <= 0 || skBmp.Height <= 0) return null;

        var alphaFormat = CanDirectCopyBgra8888(skBmp)
            ? skBmp.AlphaType switch
            {
                SKAlphaType.Opaque => AlphaFormat.Opaque,
                SKAlphaType.Premul => AlphaFormat.Premul,
                _ => AlphaFormat.Unpremul
            }
            : AlphaFormat.Premul;

        var wb = new WriteableBitmap(
            new PixelSize(skBmp.Width, skBmp.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            alphaFormat);

        using var fb = wb.Lock();
        if (!CopySkBitmapToBuffer(skBmp, fb.Address, fb.RowBytes))
        {
            wb.Dispose();
            return null;
        }

        return wb;
    }

    public static unsafe bool CopySkBitmapToBuffer(SKBitmap skBmp, IntPtr destAddress, int destRowBytes)
    {
        if (skBmp.Width <= 0 || skBmp.Height <= 0 || destAddress == IntPtr.Zero || destRowBytes <= 0)
            return false;

        if (CanDirectCopyBgra8888(skBmp))
        {
            CopyRawPixels(skBmp.GetPixels(), skBmp.RowBytes, destAddress, destRowBytes, skBmp.Width * 4, skBmp.Height);
            return true;
        }

        var info = new SKImageInfo(skBmp.Width, skBmp.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info, destAddress, destRowBytes);
        if (surface is not null)
        {
            surface.Canvas.Clear(SKColors.Transparent);
            surface.Canvas.DrawBitmap(skBmp, 0, 0);
            return true;
        }

        using var converted = skBmp.Copy(SKColorType.Bgra8888);
        if (converted is null || converted.GetPixels() == IntPtr.Zero)
            return false;

        CopyRawPixels(converted.GetPixels(), converted.RowBytes, destAddress, destRowBytes, converted.Width * 4, converted.Height);
        return true;
    }

    private static unsafe void CopyRawPixels(
        IntPtr srcAddress,
        int srcRowBytes,
        IntPtr destAddress,
        int destRowBytes,
        int pixelRowBytes,
        int height)
    {
        if (srcRowBytes == destRowBytes)
        {
            long totalBytes = (long)destRowBytes * height;
            Buffer.MemoryCopy((void*)srcAddress, (void*)destAddress, totalBytes, totalBytes);
            return;
        }

        int copyBytes = Math.Min(pixelRowBytes, Math.Min(srcRowBytes, destRowBytes));
        byte* src = (byte*)srcAddress;
        byte* dst = (byte*)destAddress;
        for (int y = 0; y < height; y++)
            Buffer.MemoryCopy(src + (long)y * srcRowBytes, dst + (long)y * destRowBytes, destRowBytes, copyBytes);
    }
}

public sealed partial class ReaderViewModel : ViewModelBase, IDisposable
{
    private const double PanoramicRatio = 1.45;

    private readonly IComicSource _source;
    private readonly PageCacheManager _cache;
    private readonly ImageProcessingService _imgProc;
    private readonly LibraryRepository _libraryRepo;
    private readonly ThumbnailCacheRepository _thumbCacheRepo;
    private readonly AppSettings _settings;
    private readonly LocalizationService _loc;
    private readonly Action _onSessionChanged;
    private readonly LogService? _logService;
    internal LogService? LogService => _logService;
    private readonly EbookAnnotationRepository? _annotationRepo;
    private readonly SettingsRepository? _settingsRepo;
    public ComicEffectsViewModel Effects { get; }

    private readonly CancellationTokenSource _lifetimeCts = new();
    private CancellationTokenSource? _renderCts;
    private CancellationTokenSource? _saveDebounceCts;
    private CancellationTokenSource? _effectsSaveDebounceCts;
    private CancellationTokenSource? _ocrSettingsSaveDebounceCts;
    private readonly object _pendingOcrSettingsLock = new();
    private bool _hasPendingOcrSettingsSave;
    internal int OcrSettingsSaveDebounceMs { get; set; } = 300;
    private readonly object _pendingImageSettingsLock = new();
    private bool _hasPendingImageSettingsSave;
    private ComicImageSettings? _pendingImageSettings;
    private int _lastActiveThumbnailIndex = -1;
    private int _lastActiveChapterIndex = -1;
    private CancellationTokenSource? _hudCts;
    private readonly SemaphoreSlim _thumbLoadGate = new(3, 3);
    private int _activeThumbLoads;
    private readonly IOcrService _ocr;
    private readonly bool _ownsOcrService;
    private readonly ITtsService _ocrTts;
    private readonly ITranslationService? _translationService;
    private CancellationTokenSource? _ocrCts;
    private CancellationTokenSource? _ocrTranslateCts;
    private CancellationTokenSource? _guidedPanelTextCts;
    private CancellationTokenSource? _panelDetectCts;
    private readonly object _ocrCropLock = new();

    private static void CancelAndDispose(ref CancellationTokenSource? cts)
    {
        var old = Interlocked.Exchange(ref cts, null);
        if (old is null) return;
        try { old.Cancel(); } catch (ObjectDisposedException) { }
        try { old.Dispose(); } catch (ObjectDisposedException) { }
    }
    private SKBitmap? _lastOcrCrop;
    private bool _suppressOcrSave;
    private bool _disposed;

    public IComicSource Source => _source;
    public LocalizationService Loc => _loc;
    public string ComicPath => _source.FilePath;
    public string ComicTitle { get; }
    public ComicImageSettings ComicImage { get; private set; }

    /// <summary>
    /// True cuando el cómic proviene de una imagen del portapapeles (ruta virtual
    /// clipboard://). Desactiva todo lo que persiste o asume un archivo real.
    /// </summary>
    public bool IsFromClipboard { get; }

    /// <summary>Botón de añadir a biblioteca: visible solo para cómics externos con archivo real.</summary>
    public bool ShowAddToLibraryButton => IsNotInLibrary && !IsFromClipboard;

    [ObservableProperty] private int _currentIndex;
    [ObservableProperty] private int _totalPages;
    [ObservableProperty] private string _pageInputText = "1";
    [ObservableProperty] private double _progressPercent;

    [ObservableProperty] private SharedBitmap? _leftBitmap;
    [ObservableProperty] private SharedBitmap? _rightBitmap;

    partial void OnLeftBitmapChanged(SharedBitmap? oldValue, SharedBitmap? newValue)
    {
        oldValue?.Release();
    }

    partial void OnRightBitmapChanged(SharedBitmap? oldValue, SharedBitmap? newValue)
    {
        oldValue?.Release();
    }

    [ObservableProperty] private ViewMode _viewMode;
    [ObservableProperty] private FitMode _fitMode;
    [ObservableProperty] private double _zoomFactor = 1.0;
    private double? _savedNonWebtoonZoom;
    private FitMode? _savedNonWebtoonFitMode;
    private bool? _savedNonWebtoonMangaMode;
    private bool? _savedNonWebtoonAutoCrop;
    private int? _savedNonWebtoonRotation;
    private double _savedWebtoonZoom = 1.0;
    private bool _isSwitchingViewMode;
    private bool _hasInitializedViewMode;
    [ObservableProperty] private int _webtoonEffectsRevision;
    [ObservableProperty] private string _zoomLabel = "100%";
    [ObservableProperty] private int _rotation;
    [ObservableProperty] private bool _mangaMode;

    [ObservableProperty] private int _brightness = 100;
    [ObservableProperty] private int _contrast = 100;
    [ObservableProperty] private int _sharp = 0;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GammaLabel))]
    private int _gamma = 100;
    public string GammaLabel => $"{Gamma / 100.0:0.00}";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BlackLevelLabel))]
    private int _blackLevel;
    public string BlackLevelLabel => $"{BlackLevel / 100.0:0.00}";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExposureLabel))]
    private int _exposure;
    public string ExposureLabel => $"{Exposure / 10.0:+0.0;-0.0;0.0} EV";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TempOriginalLabel))]
    private int _tempOriginal = 6500;
    public string TempOriginalLabel => $"{TempOriginal} K";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TempIntendedLabel))]
    private int _tempIntended = 6500;
    public string TempIntendedLabel => $"{TempIntended} K";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaturationLabel))]
    private int _saturation = 100;
    public string SaturationLabel => $"{Saturation}%";
    [ObservableProperty] private bool _clickToTurnPage = true;
    [ObservableProperty] private bool _isBookmarkDialogOpen;
    [ObservableProperty] private string _bookmarkDialogText = "";
    [ObservableProperty] private bool _autoLevels;
    [ObservableProperty] private bool _autoCrop;
    [ObservableProperty] private bool _warmPaperFilter;
    [ObservableProperty] private bool _grayscaleCleanFilter;
    [ObservableProperty] private bool _invertColorsFilter;
    [ObservableProperty] private bool _isPreviewOriginal;
    [ObservableProperty] private Color _readerBgColor = Color.Parse("#0d0d16");
    [ObservableProperty] private bool _isEffectsOpen;
    [ObservableProperty] private bool _isMetadataOpen;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAddToLibraryButton))]
    private bool _isNotInLibrary;
    [ObservableProperty] private int _comicReaderBgIndex;
    [ObservableProperty] private Color _comicReaderBgColor = Color.Parse("#0d0d16");
    private bool _suppressEffectsSync;

    public bool IsComicReaderBgCustom => ComicReaderBgIndex == 5;
    public ComicMetadata? Metadata => _source.Metadata;
    public bool HasMetadata => _source.Metadata is not null;

    [ObservableProperty] private bool _magnifierActive;
    [ObservableProperty] private int _magnifierSize = 220;
    [ObservableProperty] private double _magnifierZoom = 2.5;

    [ObservableProperty] private bool _thumbsVisible;
    [ObservableProperty] private bool _isLoadingThumbnails;
    [ObservableProperty] private int _thumbWidth = 155;
    [ObservableProperty] private int _thumbHeight = 219;
    [ObservableProperty] private int _thumbSizeIndex = 1;
    [ObservableProperty] private double _thumbPanelWidth = 220;
    [ObservableProperty] private int _thumbColumns = 3;
    [ObservableProperty] private bool _hasMultipleChapters;
    [ObservableProperty] private int _sidePanelTabIndex;
    [ObservableProperty] private bool _isCurrentPageBookmarked;

    public bool IsSideThumbsTab => SidePanelTabIndex == 0;
    public bool IsSideBookmarksTab => SidePanelTabIndex == 1;

    private bool _suppressThumbSync;

    [ObservableProperty] private string _imageInfoText = "";
    [ObservableProperty] private string _hudMessage = "";
    [ObservableProperty] private bool _isHudVisible;
    [ObservableProperty] private bool _hasCorruptPage;
    [ObservableProperty] private string _corruptPageMessage = "";

    [ObservableProperty] private bool _nightFilter;
    [ObservableProperty] private bool _isFullscreen;
    [ObservableProperty] private bool _barsHidden;

    public bool ShowBars => !IsFullscreen && !BarsHidden;
    public bool IsWebtoonMode => ViewMode == ViewMode.Webtoon;
    public bool IsSingleMode => ViewMode == ViewMode.Single;
    public bool IsDoubleMode => ViewMode == ViewMode.Double;
    public bool IsFitWidth => FitMode == FitMode.FitWidth;
    public bool IsFitHeight => FitMode == FitMode.FitHeight;
    public bool IsFitOriginal => FitMode == FitMode.Original;
    public bool CanSwitchToDoubleOrWebtoon => !IsGuidedViewActive;
    public bool CanChangeFitOrZoom => !IsWebtoonMode && !IsGuidedViewActive;
    public bool CanZoomManually => !IsGuidedViewActive;
    public bool CanUseAutoCrop => !IsWebtoonMode;

    public ObservableCollection<ThumbnailItemViewModel> Thumbnails { get; } = [];
    public ObservableCollection<ChapterItemViewModel> Chapters { get; } = [];
    public ObservableCollection<WebtoonPageViewModel> WebtoonPages { get; } = [];
    public ObservableCollection<ComicBookmarkEntry> Bookmarks { get; } = [];

    // ═══════════════════════════════════════════════════════════════
    // LECTURA GUIADA POR VIÑETAS (GUIDED VIEW)
    // ═══════════════════════════════════════════════════════════════
    internal const int MaxPanelCacheEntries = 32;
    private readonly ComicPanelDetectorService _panelDetector = new();
    private readonly Dictionary<(int Page, bool Manga, bool AutoLevels, bool AutoCrop), (IReadOnlyList<SKRectI> Panels, LinkedListNode<(int Page, bool Manga, bool AutoLevels, bool AutoCrop)> Node)> _panelCache = [];
    private readonly LinkedList<(int Page, bool Manga, bool AutoLevels, bool AutoCrop)> _panelCacheLru = [];
    private readonly object _panelCacheLock = new();
    private IReadOnlyList<SKRectI> _currentPagePanels = [];
    private ViewMode? _savedPreGuidedViewMode;
    private FitMode? _savedPreGuidedFitMode;
    private double? _savedPreGuidedZoom;
    private bool _pendingGuidedLastPanel;
    private CancellationTokenSource? _guidedAutoTtsCts;
    private bool _guidedTtsActive;
    private IReadOnlyList<(string Text, SKRect PageRect)> _guidedSpeechQueue = [];
    private int _guidedSpeechQueueIndex;

    [ObservableProperty] private bool _isGuidedViewActive;
    [ObservableProperty] private bool _isGuidedViewOptionsOpen;
    [ObservableProperty] private bool _guidedViewAutoTts;
    [ObservableProperty] private bool _guidedViewAutoTtsTranslate;
    [ObservableProperty] private bool _guidedViewAutoAdvance;
    [ObservableProperty] private int _guidedViewTtsBlockDelayMs = 700;
    [ObservableProperty] private int _guidedViewAdvanceDelayMs = 1500;
    [ObservableProperty] private bool _guidedViewLowercaseTts = true;
    [ObservableProperty] private bool _guidedViewShowTextHighlight = true;
    [ObservableProperty] private Color _guidedViewHighlightColor = Color.FromRgb(0xB8, 0x9C, 0xF2);
    [ObservableProperty] private double _guidedViewHighlightThickness = 2.0;
    [ObservableProperty] private bool _guidedViewHighlightFillEnabled = true;
    [ObservableProperty] private Color _guidedViewHighlightFillColor = Color.FromRgb(0x9D, 0x7D, 0xD9);
    [ObservableProperty] private int _guidedViewHighlightFillOpacity = 22;
    [ObservableProperty] private SKRectI? _activeGuidedPanelRect;
    [ObservableProperty] private IReadOnlyList<SKRect>? _activeGuidedTextRects;
    [ObservableProperty] private int _currentPanelIndex;
    [ObservableProperty] private int _totalPanelsInPage;

    public string GuidedPanelLabel => TotalPanelsInPage > 0 ? $"{CurrentPanelIndex + 1} / {TotalPanelsInPage}" : "";
    public bool ShowGuidedAutoTtsTranslateOption => GuidedViewAutoTts && HasLocalTranslationModels;

    // ═══════════════════════════════════════════════════════════════
    // OCR & OCR TTS
    // ═══════════════════════════════════════════════════════════════
    [ObservableProperty] private bool _isOcrSelectionActive;
    [ObservableProperty] private bool _ocrKeepSelectionMode;
    [ObservableProperty] private bool _isOcrResultOpen;
    [ObservableProperty] private bool _isOcrConfigOnlyMode;
    [ObservableProperty] private bool _isOcrScanning;
    [ObservableProperty] private string _ocrResultText = "";
    [ObservableProperty] private string _ocrStatusMessage = "";
    [ObservableProperty] private bool _isGuidedPanelTextOpen;
    [ObservableProperty] private string _guidedPanelOcrText = "";
    [ObservableProperty] private string _guidedPanelTranslatedText = "";
    [ObservableProperty] private string _guidedPanelTextStatus = "";
    [ObservableProperty] private bool _isGuidedPanelTextLoading;
    [ObservableProperty] private int _selectedOcrEngineIndex;
    [ObservableProperty] private int _selectedOcrLanguageIndex;
    [ObservableProperty] private bool _isOcrTtsConfigOpen;
    [ObservableProperty] private bool _hasLocalTranslationModels;
    [ObservableProperty] private int _ocrTtsProfileIndex;
    [ObservableProperty] private bool _isOcrTtsPlaying;
    [ObservableProperty] private bool _isOcrTranslatedTtsPlaying;
    [ObservableProperty] private bool _ocrLocalTranslateEnabled;
    [ObservableProperty] private TranslationTargetOption? _selectedOcrTranslationTarget;
    [ObservableProperty] private NllbLanguageOption? _selectedOcrNllbSource;
    [ObservableProperty] private NllbLanguageOption? _selectedOcrNllbTarget;
    [ObservableProperty] private string _ocrTranslatedText = "";
    [ObservableProperty] private bool _isOcrTranslating;
    [ObservableProperty] private string _ocrTranslationStatus = "";
    [ObservableProperty] private int _ocrTtsLanguageFilterIndex;
    [ObservableProperty] private int _ocrTtsVoiceIndex = -1;
    [ObservableProperty] private int _ocrTtsAudioOutputIndex = -1;
    [ObservableProperty] private int _ocrTtsRate;
    [ObservableProperty] private int _ocrTtsVolume = 100;
    [ObservableProperty] private int _ocrTtsPitch;
    [ObservableProperty] private bool _canAdjustOcrTtsPitch = true;

    public bool IsOcrTtsOriginalProfile => OcrTtsProfileIndex == 0;
    public bool IsOcrTtsTranslatedProfile => OcrTtsProfileIndex == 1;
    public bool ShowOcrLocalTranslation => HasLocalTranslationModels && OcrLocalTranslateEnabled;
    public bool IsOcrTranslationNllbSelected => ShowOcrLocalTranslation && SelectedOcrTranslationTarget?.IsNllb == true;
    public bool HasOcrTranslatedText => !string.IsNullOrWhiteSpace(OcrTranslatedText);
    public bool ShowOcrTranslatedTtsButton => IsOcrTtsSupported && ShowOcrLocalTranslation;
    public bool CanManualTranslateOcr => ShowOcrLocalTranslation && HasOcrText && !IsOcrTranslating;
    public bool ShowGuidedPanelTranslation => HasLocalTranslationModels && (OcrLocalTranslateEnabled || GuidedViewAutoTtsTranslate);
    public bool HasGuidedPanelOcrText => !string.IsNullOrWhiteSpace(GuidedPanelOcrText);
    public bool HasGuidedPanelTranslatedText => !string.IsNullOrWhiteSpace(GuidedPanelTranslatedText);

    public bool HasOcrText => !string.IsNullOrWhiteSpace(OcrResultText);
    public bool IsOcrSupported => _ocr.IsSupported;
    public bool HasOcrEngineChoice => OcrEngines.Count > 1;
    public bool IsOcrTtsSupported => _ocrTts.IsSupported;
    public ObservableCollection<OcrEngineOption> OcrEngines { get; } = [];
    public ObservableCollection<OcrLanguageOption> OcrLanguages { get; } = [];
    public ObservableCollection<TtsLanguageFilterChoice> OcrTtsLanguages { get; } = [];
    public ObservableCollection<TtsVoiceChoice> OcrTtsVoices { get; } = [];
    public ObservableCollection<TtsAudioOutputChoice> OcrTtsAudioOutputs { get; } = [];
    public ObservableCollection<TranslationTargetOption> OcrTranslationTargets { get; } = [];
    public ObservableCollection<NllbLanguageOption> OcrNllbLanguages { get; } = [];
    private readonly List<TtsVoiceChoice> _ocrTtsAllVoices = [];

    public event Action? ExportRequested;
    public event Action? SettingsRequested;
    public event Action? HelpRequested;
    public event Action? FullscreenRequested;
    public event Action<string>? OpenFolderInExplorerRequested;
    public event Action? ThumbSettingsChanged;
    public event Action<int>? BoundaryReached;
    public event Action<int>? WebtoonPageJumpRequested;
    public event Action? CoverUpdated;
    public event Action? AddedToLibrary;

    public ReaderViewModel(
        IComicSource source,
        ImageProcessingService imgProc,
        LibraryRepository libraryRepo,
        ThumbnailCacheRepository thumbCacheRepo,
        AppSettings settings,
        LocalizationService loc,
        ComicImageSettings comicImage,
        int initialPage,
        Action onSessionChanged,
        LogService? logService = null,
        EbookAnnotationRepository? annotationRepo = null,
        SettingsRepository? settingsRepo = null,
        EffectPresetRepository? presetRepo = null,
        IOcrService? ocrService = null,
        ITtsService? ttsService = null,
        ITranslationService? translationService = null,
        bool isNotInLibrary = false,
        bool isFromClipboard = false)
    {
        _source = source;
        _imgProc = imgProc;
        _libraryRepo = libraryRepo;
        _thumbCacheRepo = thumbCacheRepo;
        _settings = settings;
        _loc = loc;
        _onSessionChanged = onSessionChanged;
        _logService = logService;
        _annotationRepo = annotationRepo;
        _settingsRepo = settingsRepo;
        _isNotInLibrary = isNotInLibrary;
        IsFromClipboard = isFromClipboard;
        _ocr = ocrService ?? OcrServiceFactory.Create();
        _ownsOcrService = ocrService is null;
        _ocrTts = ttsService ?? TtsServiceFactory.Create();
        _translationService = translationService;
        _ocrTts.SpeakCompleted += OnOcrTtsSpeakCompleted;

        Effects = new ComicEffectsViewModel(presetRepo, settings, loc, showReaderBg: true);
        Effects.SettingsChanged += (s, reRender) =>
        {
            SaveImageSettingsToLibrary(s);
            ApplyUpdatedComicImageSettings(s, reRender);
        };
        Effects.ResetToDefaultsRequested += ResetComicEffects;
        Effects.CloseRequested += CloseEffects;

        _cache = new PageCacheManager(source, imgProc);
        ComicTitle = isFromClipboard
            ? _loc["clipboard.tabTitle"]
            : Directory.Exists(source.FilePath)
                ? Path.GetFileName(source.FilePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                : Path.GetFileNameWithoutExtension(source.FilePath);
        ComicImage = comicImage;
        TotalPages = source.Pages.Count;
        CurrentIndex = TotalPages > 0 ? Math.Clamp(initialPage, 0, TotalPages - 1) : 0;

        SyncFromSettings();
        InitializeOcrAndTts();
        BuildChaptersAndThumbnails();
        LoadBookmarks();
    }

    public void SyncFromSettings()
    {
        if (!_hasInitializedViewMode)
        {
            ViewMode = ComicImage.ViewMode ?? _settings.ViewMode;
            _hasInitializedViewMode = true;
        }
        OnPropertyChanged(nameof(CanChangeFitOrZoom));
        FitMode = _settings.FitMode;
        Rotation = _settings.Rotation;
        MangaMode = _settings.MangaMode;
        NightFilter = _settings.NightFilter;
        ClickToTurnPage = _settings.ComicClickToTurnPage;
        MagnifierSize = _settings.MagnifierSize;
        MagnifierZoom = _settings.MagnifierZoom;

        _suppressEffectsSync = true;
        Brightness = ComicImage.Brightness;
        Contrast = ComicImage.Contrast;
        Sharp = ComicImage.Sharp;
        Gamma = Math.Clamp(ComicImage.Gamma, 30, 250);
        BlackLevel = Math.Clamp(ComicImage.BlackLevel, -20, 25);
        Exposure = Math.Clamp(ComicImage.Exposure, -30, 30);
        TempOriginal = Math.Clamp(ComicImage.TempOriginal, 2000, 12000);
        TempIntended = Math.Clamp(ComicImage.TempIntended, 2000, 12000);
        Saturation = Math.Clamp(ComicImage.Saturation, 0, 200);
        AutoLevels = ComicImage.AutoLevels;
        AutoCrop = ComicImage.AutoCrop;
        WarmPaperFilter = ComicImage.WarmPaperFilter;
        GrayscaleCleanFilter = ComicImage.GrayscaleCleanFilter;
        InvertColorsFilter = ComicImage.InvertColorsFilter;
        GuidedViewTtsBlockDelayMs = Math.Clamp(ComicImage.GuidedViewTtsBlockDelayMs, 0, 60000);
        GuidedViewAdvanceDelayMs = Math.Clamp(ComicImage.GuidedViewAdvanceDelayMs, 0, 60000);
        Rotation = ComicImage.PageRotations is not null && ComicImage.PageRotations.TryGetValue(CurrentIndex, out int pageRot)
            ? pageRot
            : ComicImage.Rotation;
        SyncEffectsBackgroundFields();
        _suppressEffectsSync = false;

        _savedWebtoonZoom = Math.Clamp(ComicImage.WebtoonZoom ?? 1.0, 0.25, 4.0);
        if (ViewMode == ViewMode.Webtoon)
        {
            _isSwitchingViewMode = true;
            try
            {
                ZoomFactor = _savedWebtoonZoom;
            }
            finally
            {
                _isSwitchingViewMode = false;
            }
        }

        ApplyReaderBackground();
        ApplyThumbSizeLayout();

        OnPropertyChanged(nameof(IsWebtoonMode));
        OnPropertyChanged(nameof(IsSingleMode));
        OnPropertyChanged(nameof(IsDoubleMode));
        OnPropertyChanged(nameof(IsFitWidth));
        OnPropertyChanged(nameof(IsFitHeight));
        OnPropertyChanged(nameof(IsFitOriginal));
        OnPropertyChanged(nameof(ShowBars));
    }

    public void ApplyReaderBackground()
    {
        string key = string.IsNullOrWhiteSpace(ComicImage.ReaderBg) || ComicImage.ReaderBg == "default"
            ? (_settings.ReaderBg ?? "default")
            : ComicImage.ReaderBg;

        string? hex = key switch
        {
            "black" => "#000000",
            "gray" => "#404040",
            "white" => "#ffffff",
            "cream" => "#f5f0e1",
            "default" => _settings.Theme == "light" ? "#d0d0d8" : "#0d0d16",
            _ when key.StartsWith('#') && (key.Length == 7 || key.Length == 9) => key,
            _ => _settings.Theme == "light" ? "#d0d0d8" : "#0d0d16"
        };

        if (Color.TryParse(hex, out var col))
            ReaderBgColor = col;
    }

    public static (int Width, int Height) GetThumbDimensions(ThumbSizePreset preset) => preset switch
    {
        ThumbSizePreset.Small => (77, 109),
        ThumbSizePreset.Large => (310, 438),
        _ => (155, 219)
    };

    public static int GetDefaultThumbColumns(ThumbSizePreset preset) => preset switch
    {
        ThumbSizePreset.Small => 5,
        ThumbSizePreset.Large => 2,
        _ => 3
    };

    public static int GetMaxThumbColumns(ThumbSizePreset preset) => preset switch
    {
        ThumbSizePreset.Small => 10,
        ThumbSizePreset.Large => 3,
        _ => 5
    };

    public static double GetThumbSlotWidth(ThumbSizePreset preset)
        => GetThumbDimensions(preset).Width + 18;

    public static double CalculateThumbPanelWidth(ThumbSizePreset preset, int columns)
    {
        int clamped = Math.Clamp(columns, 1, GetMaxThumbColumns(preset));
        return clamped * GetThumbSlotWidth(preset) + 32;
    }

    public static int CalculateColumnsForPanelWidth(ThumbSizePreset preset, double currentPanelWidth)
    {
        var (thumbW, _) = GetThumbDimensions(preset);
        double slot = thumbW + 18;
        double available = Math.Max(0, currentPanelWidth - 32);
        int fullCols = (int)Math.Floor(available / slot);
        double remainder = available - fullCols * slot;
        double missing = slot - remainder;
        int cols = missing < thumbW / 2.0 ? fullCols + 1 : fullCols;
        return Math.Clamp(cols, 1, GetMaxThumbColumns(preset));
    }

    public static int CalculateDragColumns(ThumbSizePreset preset, double desiredWidth)
    {
        double slot = GetThumbSlotWidth(preset);
        int cols = (int)Math.Round((desiredWidth - 32) / slot);
        return Math.Clamp(cols, 1, GetMaxThumbColumns(preset));
    }

    public void ApplyThumbSizeLayout(bool adaptFromCurrentWidth = false)
    {
        var (w, h) = GetThumbDimensions(_settings.ThumbSize);

        int cols;
        if (adaptFromCurrentWidth && ThumbPanelWidth > 0)
            cols = CalculateColumnsForPanelWidth(_settings.ThumbSize, ThumbPanelWidth);
        else if (ComicImage.ThumbColumns.HasValue)
            cols = Math.Clamp(ComicImage.ThumbColumns.Value, 1, GetMaxThumbColumns(_settings.ThumbSize));
        else
            cols = GetDefaultThumbColumns(_settings.ThumbSize);

        _suppressThumbSync = true;
        ThumbSizeIndex = (int)_settings.ThumbSize;
        ThumbWidth = w;
        ThumbHeight = h;
        ThumbColumns = cols;
        ThumbPanelWidth = CalculateThumbPanelWidth(_settings.ThumbSize, cols);
        _suppressThumbSync = false;

        if (adaptFromCurrentWidth)
        {
            ComicImage.ThumbColumns = cols;
            SaveImageSettingsToLibrary(ComicImage);
        }
    }

    public void SetThumbColumns(int columns, bool persist)
    {
        int clamped = Math.Clamp(columns, 1, GetMaxThumbColumns(_settings.ThumbSize));
        ThumbColumns = clamped;
        ThumbPanelWidth = CalculateThumbPanelWidth(_settings.ThumbSize, clamped);

        if (persist)
        {
            ComicImage.ThumbColumns = clamped;
            SaveImageSettingsToLibrary(ComicImage);
        }
    }

    public void PreviewThumbResize(double desiredWidth)
    {
        SetThumbColumns(CalculateDragColumns(_settings.ThumbSize, desiredWidth), persist: false);
    }

    public void CommitThumbResize(double desiredWidth, int startColumns, double delta)
    {
        int cols = CalculateDragColumns(_settings.ThumbSize, desiredWidth);
        if (cols == startColumns && Math.Abs(delta) >= 16)
            cols = startColumns + (delta > 0 ? 1 : -1);

        SetThumbColumns(cols, persist: true);
    }

    partial void OnThumbSizeIndexChanged(int value)
    {
        if (_suppressThumbSync) return;
        var preset = (ThumbSizePreset)Math.Clamp(value, 0, 2);
        _settings.ThumbSize = preset;
        ApplyThumbSizeLayout(adaptFromCurrentWidth: true);
        ThumbSettingsChanged?.Invoke();
    }

    public void RefreshThumbFolderVisibility()
        => HasMultipleChapters = _settings.ShowThumbFolders && Chapters.Count > 1;

    private void BuildChaptersAndThumbnails()
    {
        _lastActiveThumbnailIndex = -1;
        _lastActiveChapterIndex = -1;

        Chapters.Clear();
        foreach (var ch in _source.Chapters)
            Chapters.Add(new ChapterItemViewModel(ch, _loc));
        RefreshThumbFolderVisibility();

        Thumbnails.Clear();
        for (int i = 0; i < TotalPages; i++)
            Thumbnails.Add(new ThumbnailItemViewModel(i, _source, _imgProc, _thumbCacheRepo, _settings, TotalPages, _thumbLoadGate, OnThumbLoadingChanged, _lifetimeCts.Token, _logService));

        if (ViewMode == ViewMode.Webtoon)
            BuildWebtoonList();
    }

    private void OnThumbLoadingChanged(bool isStarting)
    {
        int count = isStarting
            ? Interlocked.Increment(ref _activeThumbLoads)
            : Math.Max(0, Interlocked.Decrement(ref _activeThumbLoads));
        bool loading = count > 0;
        Dispatcher.UIThread.Post(() => IsLoadingThumbnails = loading);
    }

    private void BuildWebtoonList()
    {
        if (WebtoonPages.Count == TotalPages) return;
        foreach (var p in WebtoonPages)
            p.Dispose();
        WebtoonPages.Clear();
        for (int i = 0; i < TotalPages; i++)
            WebtoonPages.Add(new WebtoonPageViewModel(i, _cache, () => ComicImage, () => IsPreviewOriginal, _lifetimeCts.Token, _logService));
    }

    private void NotifyWebtoonEffectsChanged() => WebtoonEffectsRevision++;

    private void InvalidateWebtoonPagesForReRender()
    {
        if (WebtoonPages.Count == 0) return;
        foreach (var page in WebtoonPages)
        {
            bool wasLoaded = page.HasLoadedBitmap || page.IsCorrupt;
            page.Invalidate();
            if (IsWebtoonMode && wasLoaded)
                page.EnsureLoaded();
        }
        if (IsWebtoonMode)
            EnsureWebtoonRangeLoaded(CurrentIndex);
    }

    public void EnsureWebtoonRangeLoaded(int startIndex, int ahead = 4)
    {
        if (WebtoonPages.Count == 0) return;
        int end = Math.Min(WebtoonPages.Count - 1, startIndex + ahead);
        for (int i = Math.Max(0, startIndex); i <= end; i++)
            WebtoonPages[i].EnsureLoaded();
    }

    public void UnloadWebtoonPagesOutside(int centerIndex)
    {
        if (WebtoonPages.Count == 0) return;
        const int behind = 6;
        int ahead = Math.Max(8, _settings.PrecachePages + 4);
        int minKeep = centerIndex - behind;
        int maxKeep = centerIndex + ahead;
        for (int i = 0; i < WebtoonPages.Count; i++)
        {
            if ((i < minKeep || i > maxKeep) && WebtoonPages[i].HasLoadedBitmap)
                WebtoonPages[i].Unload();
        }
    }

    public void UnloadAllWebtoonPages()
    {
        foreach (var page in WebtoonPages)
            page.Unload();
    }

    public void NotifyWebtoonCurrentPage(int index)
    {
        if (_disposed || !IsWebtoonMode || TotalPages == 0) return;
        int clamped = Math.Clamp(index, 0, TotalPages - 1);
        if (clamped == CurrentIndex) return;

        CurrentIndex = clamped;
        UpdateProgressBindings();
        UpdateHighlights();
        UpdateBookmarkState();
        _ = UpdateImageInfoAsync(clamped, -1);
        _cache.StartPrecache(
            clamped,
            _settings.PrecachePages,
            AutoLevels && !IsPreviewOriginal,
            AutoCrop && !IsPreviewOriginal);
        UnloadWebtoonPagesOutside(clamped);
        ScheduleSaveProgress();
    }

    public void SetWindowVisualState(bool isFullscreen, bool barsHidden)
    {
        IsFullscreen = isFullscreen;
        BarsHidden = false;
        OnPropertyChanged(nameof(ShowBars));
    }

    public void ToggleBarsVisibility()
    {
        BarsHidden = !BarsHidden;
        OnPropertyChanged(nameof(ShowBars));
    }

    public void ShowHud(string message, bool force = false)
    {
        if (!force && !IsFullscreen && !BarsHidden) return;
        HudMessage = message;
        IsHudVisible = true;

        CancelAndDispose(ref _hudCts);
        _hudCts = new CancellationTokenSource();
        var ct = _hudCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1400, ct).ConfigureAwait(false);
                Dispatcher.UIThread.Post(() => IsHudVisible = false);
            }
            catch (OperationCanceledException) { }
        }, ct);
    }

    public async Task RenderCurrentPageAsync()
    {
        if (_disposed || TotalPages == 0) return;

        UpdateProgressBindings();
        UpdateHighlights();
        UpdateBookmarkState();
        Rotation = ComicImage.PageRotations is not null && ComicImage.PageRotations.TryGetValue(CurrentIndex, out int pageRot)
            ? pageRot
            : ComicImage.Rotation;

        if (ViewMode == ViewMode.Webtoon)
        {
            BuildWebtoonList();
            EnsureWebtoonRangeLoaded(CurrentIndex);
            _ = UpdateImageInfoAsync(CurrentIndex, -1);
            _cache.StartPrecache(CurrentIndex, _settings.PrecachePages, AutoLevels, AutoCrop);
            return;
        }

        CancelAndDispose(ref _renderCts);
        _renderCts = new CancellationTokenSource();
        var ct = _renderCts.Token;

        int idx = CurrentIndex;
        int leftIdx = idx;
        int rightIdx = -1;

        if (ViewMode == ViewMode.Double)
        {
            if (IsPanoramic(idx))
            {
                leftIdx = idx;
                rightIdx = -1;
            }
            else
            {
                int coverShift = _settings.DoubleCoverOffset ? 1 : 0;
                int pairIdx = idx - coverShift;
                if (pairIdx < 0)
                {
                    leftIdx = idx;
                    rightIdx = -1;
                }
                else
                {
                    bool isLeft = pairIdx % 2 == 0;
                    if (MangaMode)
                    {
                        leftIdx = isLeft ? idx + 1 : idx;
                        rightIdx = isLeft ? idx : idx - 1;
                    }
                    else
                    {
                        leftIdx = isLeft ? idx : idx - 1;
                        rightIdx = isLeft ? idx + 1 : idx;
                    }

                    if (rightIdx >= 0 && rightIdx < TotalPages && IsPanoramic(rightIdx))
                        rightIdx = -1;
                }
            }

            if (rightIdx >= TotalPages || rightIdx < 0) rightIdx = -1;
            if (leftIdx >= TotalPages) leftIdx = idx;
        }

        SharedBitmap? bmpL = null;
        SharedBitmap? bmpR = null;
        HasCorruptPage = false;
        CorruptPageMessage = "";
        var corruptDetails = new List<string>();
        bool effectiveAutoLevels = AutoLevels && !IsPreviewOriginal;
        bool effectiveAutoCrop = AutoCrop && !IsPreviewOriginal;
        try
        {
            try
            {
                bmpL = await _cache.GetPageBitmapAsync(leftIdx, effectiveAutoLevels, effectiveAutoCrop, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _logService?.Error("ComicPage", $"Error decodificando página {leftIdx + 1} ({Source.Pages[leftIdx].RelativePath}) en '{ComicPath}'", ex);
            }

            if (bmpL is null && !ct.IsCancellationRequested && !_disposed)
            {
                string nameL = Source.Pages[leftIdx].RelativePath;
                corruptDetails.Add($"#{leftIdx + 1} ({nameL})");
                _logService?.Warn("ComicPage", $"Página ilegible o corrupta #{leftIdx + 1} ({nameL}) en '{ComicPath}'");
            }

            if (rightIdx >= 0)
            {
                try
                {
                    bmpR = await _cache.GetPageBitmapAsync(rightIdx, effectiveAutoLevels, effectiveAutoCrop, ct);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    _logService?.Error("ComicPage", $"Error decodificando página {rightIdx + 1} ({Source.Pages[rightIdx].RelativePath}) en '{ComicPath}'", ex);
                }

                if (bmpR is null && !ct.IsCancellationRequested && !_disposed)
                {
                    string nameR = Source.Pages[rightIdx].RelativePath;
                    corruptDetails.Add($"#{rightIdx + 1} ({nameR})");
                    _logService?.Warn("ComicPage", $"Página ilegible o corrupta #{rightIdx + 1} ({nameR}) en '{ComicPath}'");
                }
            }

            if (ct.IsCancellationRequested || _disposed)
            {
                bmpL?.Release();
                bmpR?.Release();
                return;
            }

            // Si en doble página la segunda página resultó panorámica tras cargarla, ocultarla
            if (ViewMode == ViewMode.Double && bmpR is not null && IsPanoramic(rightIdx))
            {
                bmpR.Release();
                bmpR = null;
                rightIdx = -1;
            }

            LeftBitmap = bmpL;
            RightBitmap = bmpR;

            if (IsGuidedViewActive)
            {
                bool atLast = _pendingGuidedLastPanel;
                _pendingGuidedLastPanel = false;
                RefreshGuidedPanelsForCurrentPage(atLast);
            }

            if (corruptDetails.Count > 0)
            {
                CorruptPageMessage = _loc.Translate("reader.corruptPage", ("details", string.Join(", ", corruptDetails)));
                HasCorruptPage = true;
            }

            _ = UpdateImageInfoAsync(leftIdx, rightIdx);
            _cache.StartPrecache(idx, _settings.PrecachePages, AutoLevels, AutoCrop);

            if (idx == 0 && bmpL is not null)
                TrySaveCover(bmpL);
        }
        catch (OperationCanceledException)
        {
            bmpL?.Release();
            bmpR?.Release();
        }
    }

    private bool IsPanoramic(int index)
    {
        if (!_cache.TryGetSize(index, out var sz) || sz.H <= 0) return false;
        return (double)sz.W / sz.H > PanoramicRatio;
    }

    private async Task UpdateImageInfoAsync(int leftIdx, int rightIdx)
    {
        try
        {
            var infoL = await _cache.GetPageInfoAsync(leftIdx);
            var infoR = rightIdx >= 0 ? await _cache.GetPageInfoAsync(rightIdx) : null;
            if (infoL is null || _disposed) return;

            string text;
            if (infoR is not null)
            {
                if (infoL.BitsPerPixel == infoR.BitsPerPixel && infoL.Format == infoR.Format)
                    text = $"{infoL.Width}×{infoL.Height} | {infoR.Width}×{infoR.Height} · {infoL.BitsPerPixel} bits · {infoL.Format}";
                else
                    text = $"{infoL.Width}×{infoL.Height} ({infoL.BitsPerPixel}b {infoL.Format}) | {infoR.Width}×{infoR.Height} ({infoR.BitsPerPixel}b {infoR.Format})";
            }
            else
            {
                text = $"{infoL.Width}×{infoL.Height} · {infoL.BitsPerPixel} bits · {infoL.Format}";
            }

            Dispatcher.UIThread.Post(() => ImageInfoText = text);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) when (_disposed) { }
        catch (Exception ex)
        {
            _logService?.Warn("ComicInfo", $"Error leyendo metadatos de imagen en '{ComicPath}'", ex);
        }
    }

    private void TrySaveCover(SharedBitmap shared)
    {
        if (IsNotInLibrary || _disposed) return;
        if (!shared.TryAddRef()) return;

        string comicPath = ComicPath;
        _ = Task.Run(() =>
        {
            try
            {
                var existing = _libraryRepo.GetByPath(comicPath);
                int existingWidth = existing?.CoverBytes is { Length: > 0 }
                    ? (ComicSourceHelpers.IdentifyImage(existing.CoverBytes)?.Width ?? 0)
                    : 0;
                if (existingWidth >= 500) return;

                var bmp = shared.Bitmap;
                if (bmp is null) return;
                if (existingWidth > 0 && bmp.Width <= existingWidth) return;

                var coverBytes = _imgProc.CreateCoverJpeg(bmp);
                if (existingWidth == 0)
                    _libraryRepo.UpdateCoverIfMissing(comicPath, coverBytes);
                else
                    _libraryRepo.UpdateCover(comicPath, coverBytes);
            }
            catch (Exception ex)
            {
                _logService?.Warn("ComicCover", $"Error guardando portada en '{comicPath}'", ex);
            }
            finally
            {
                shared.Release();
            }
        });
    }

    public async Task EnsureCoverIfMissingAsync()
    {
        if (_disposed || IsNotInLibrary || _source.Pages.Count == 0) return;

        try
        {
            var existing = _libraryRepo.GetByPath(ComicPath);
            if (existing?.CoverBytes is { Length: > 0 }) return;

            byte[]? raw = await _source.GetPageBytesAsync(0).ConfigureAwait(false);
            if (_disposed || raw is null || raw.Length == 0) return;

            byte[]? coverBytes = await Task.Run(() =>
            {
                using var bmp = ComicSourceHelpers.DecodeBitmap(raw);
                return bmp is null ? null : _imgProc.CreateCoverJpeg(bmp);
            }).ConfigureAwait(false);

            if (_disposed || coverBytes is null || coverBytes.Length == 0) return;
            _libraryRepo.UpdateCoverIfMissing(ComicPath, coverBytes);
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed) CoverUpdated?.Invoke();
            });
        }
        catch (Exception ex)
        {
            _logService?.Warn("ComicCover", $"Error asegurando portada en '{ComicPath}'", ex);
        }
    }

    private void UpdateProgressBindings()
    {
        PageInputText = (CurrentIndex + 1).ToString();
        ProgressPercent = TotalPages > 1 ? CurrentIndex * 100.0 / (TotalPages - 1) : 0;
    }

    private void UpdateHighlights()
    {
        if (_lastActiveThumbnailIndex != CurrentIndex)
        {
            if (_lastActiveThumbnailIndex >= 0 && _lastActiveThumbnailIndex < Thumbnails.Count)
                Thumbnails[_lastActiveThumbnailIndex].IsActive = false;

            if (CurrentIndex >= 0 && CurrentIndex < Thumbnails.Count)
            {
                Thumbnails[CurrentIndex].IsActive = true;
                _lastActiveThumbnailIndex = CurrentIndex;
            }
            else
            {
                _lastActiveThumbnailIndex = -1;
            }
        }

        int activeChapter = -1;
        if (Chapters.Count > 0)
        {
            int lo = 0, hi = Chapters.Count - 1;
            activeChapter = 0;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) / 2);
                if (Chapters[mid].FirstIndex <= CurrentIndex)
                {
                    activeChapter = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
        }

        if (_lastActiveChapterIndex != activeChapter)
        {
            if (_lastActiveChapterIndex >= 0 && _lastActiveChapterIndex < Chapters.Count)
                Chapters[_lastActiveChapterIndex].IsActive = false;

            if (activeChapter >= 0 && activeChapter < Chapters.Count)
                Chapters[activeChapter].IsActive = true;

            _lastActiveChapterIndex = activeChapter;
        }
    }

    public void UpdateEffectiveScale(double scale)
    {
        ZoomLabel = $"{Math.Round(scale * 100)}%";
    }

    // ═══════════════════════════════════════════════════════════════
    // NAVEGACIÓN Y COMANDOS
    // ═══════════════════════════════════════════════════════════════

    public void GoToPage(int index)
    {
        if (TotalPages == 0) return;
        CurrentIndex = Math.Clamp(index, 0, TotalPages - 1);
        _ = RenderCurrentPageAsync();
        ScheduleSaveProgress();
        if (ViewMode == ViewMode.Webtoon)
            WebtoonPageJumpRequested?.Invoke(CurrentIndex);
    }

    [RelayCommand]
    public void FirstPage() => GoToPage(0);

    [RelayCommand]
    public void LastPage() => GoToPage(TotalPages - 1);

    private bool IsLeftHalfOfDoublePair(int idx)
    {
        int coverShift = _settings.DoubleCoverOffset ? 1 : 0;
        int pairIdx = idx - coverShift;
        return pairIdx >= 0 && pairIdx % 2 == 0;
    }

    [RelayCommand]
    public void NextPage()
    {
        if (IsGuidedViewActive)
        {
            NextPanel();
            return;
        }
        if (ViewMode == ViewMode.Double)
        {
            bool showsTwo = RightBitmap is not null;
            bool anchoredLeft = showsTwo && IsLeftHalfOfDoublePair(CurrentIndex);
            int highestShown = anchoredLeft ? CurrentIndex + 1 : CurrentIndex;
            if (TotalPages == 0 || highestShown >= TotalPages - 1)
            {
                BoundaryReached?.Invoke(1);
                return;
            }
            int step = anchoredLeft ? 2 : 1;
            GoToPage(CurrentIndex + step);
            return;
        }
        if (TotalPages == 0 || CurrentIndex >= TotalPages - 1)
        {
            BoundaryReached?.Invoke(1);
            return;
        }
        GoToPage(CurrentIndex + 1);
    }

    [RelayCommand]
    public void PrevPage()
    {
        if (IsGuidedViewActive)
        {
            PrevPanel();
            return;
        }
        if (ViewMode == ViewMode.Double)
        {
            bool showsTwo = RightBitmap is not null;
            int currentStart = (showsTwo && !IsLeftHalfOfDoublePair(CurrentIndex)) ? CurrentIndex - 1 : CurrentIndex;
            int prevEnd = currentStart - 1;
            if (prevEnd < 0)
            {
                BoundaryReached?.Invoke(-1);
                return;
            }

            int coverShift = _settings.DoubleCoverOffset ? 1 : 0;
            int target = prevEnd;
            if (prevEnd >= coverShift && !IsPanoramic(prevEnd))
            {
                int prevPairIdx = prevEnd - coverShift;
                if (prevPairIdx % 2 == 1 && prevEnd - 1 >= coverShift && !IsPanoramic(prevEnd - 1))
                    target = prevEnd - 1;
            }
            GoToPage(target);
            return;
        }
        if (CurrentIndex <= 0)
        {
            BoundaryReached?.Invoke(-1);
            return;
        }
        GoToPage(CurrentIndex - 1);
    }

    public void JumpToPageText(string? text)
    {
        if (int.TryParse(text, out int pageNum))
            GoToPage(pageNum - 1);
    }

    public void SetProgressRatio(double ratio)
    {
        if (TotalPages <= 1) return;
        int idx = (int)Math.Round(Math.Clamp(ratio, 0, 1) * (TotalPages - 1));
        GoToPage(idx);
    }

    public string? GetChapterNameForPage(int pageIndex)
    {
        if (!HasMultipleChapters || Chapters.Count <= 1) return null;
        string? name = null;
        for (int i = 0; i < Chapters.Count; i++)
        {
            if (Chapters[i].FirstIndex <= pageIndex)
                name = Chapters[i].DisplayName;
            else
                break;
        }
        return name;
    }

    [RelayCommand]
    private void SetFitMode(string modeName)
    {
        if (IsWebtoonMode) return;
        if (Enum.TryParse<FitMode>(modeName, true, out var mode))
        {
            ZoomFactor = 1.0;
            FitMode = mode;
            _settings.FitMode = mode;
            OnPropertyChanged(nameof(IsFitWidth));
            OnPropertyChanged(nameof(IsFitHeight));
            OnPropertyChanged(nameof(IsFitOriginal));
        }
    }

    [RelayCommand]
    private void SetViewMode(string modeName)
    {
        if (Enum.TryParse<ViewMode>(modeName, true, out var mode))
        {
            var prevMode = ViewMode;
            _isSwitchingViewMode = true;
            try
            {
                if (prevMode != ViewMode.Webtoon && mode == ViewMode.Webtoon)
                {
                    _savedNonWebtoonZoom = ZoomFactor;
                    _savedNonWebtoonFitMode = FitMode;
                    _savedNonWebtoonMangaMode = MangaMode;
                    _savedNonWebtoonAutoCrop = AutoCrop;
                    _savedNonWebtoonRotation = Rotation;

                    double targetWebtoonZoom = Math.Clamp(ComicImage.WebtoonZoom ?? _savedWebtoonZoom, 0.25, 4.0);
                    _savedWebtoonZoom = targetWebtoonZoom;
                    ZoomFactor = targetWebtoonZoom;
                }
                else if (prevMode == ViewMode.Webtoon && mode != ViewMode.Webtoon)
                {
                    double currentWebtoonZoom = Math.Clamp(ZoomFactor, 0.25, 4.0);
                    _savedWebtoonZoom = currentWebtoonZoom;
                    ComicImage.WebtoonZoom = currentWebtoonZoom;

                    if (_savedNonWebtoonFitMode.HasValue)
                    {
                        FitMode = _savedNonWebtoonFitMode.Value;
                        _settings.FitMode = FitMode;
                        OnPropertyChanged(nameof(IsFitWidth));
                        OnPropertyChanged(nameof(IsFitHeight));
                        OnPropertyChanged(nameof(IsFitOriginal));
                    }

                    if (_savedNonWebtoonMangaMode.HasValue)
                    {
                        MangaMode = _savedNonWebtoonMangaMode.Value;
                        _settings.MangaMode = MangaMode;
                    }

                    if (_savedNonWebtoonAutoCrop.HasValue && AutoCrop != _savedNonWebtoonAutoCrop.Value)
                        AutoCrop = _savedNonWebtoonAutoCrop.Value;

                    if (_savedNonWebtoonRotation.HasValue)
                        Rotation = _savedNonWebtoonRotation.Value;

                    ZoomFactor = _savedNonWebtoonZoom ?? 1.0;
                }

                ViewMode = mode;
                ComicImage.ViewMode = mode;
                SaveImageSettingsToLibrary(ComicImage);
                if (mode == ViewMode.Webtoon)
                    BuildWebtoonList();
                else if (prevMode == ViewMode.Webtoon)
                    UnloadAllWebtoonPages();
                OnPropertyChanged(nameof(IsWebtoonMode));
                OnPropertyChanged(nameof(IsSingleMode));
                OnPropertyChanged(nameof(IsDoubleMode));
                _ = RenderCurrentPageAsync();
            }
            finally
            {
                _isSwitchingViewMode = false;
            }
        }
    }

    partial void OnViewModeChanged(ViewMode value)
    {
        OnPropertyChanged(nameof(IsSingleMode));
        OnPropertyChanged(nameof(IsDoubleMode));
        OnPropertyChanged(nameof(IsWebtoonMode));
        OnPropertyChanged(nameof(CanChangeFitOrZoom));
        OnPropertyChanged(nameof(CanUseAutoCrop));
    }

    partial void OnZoomFactorChanged(double value)
    {
        if (_isSwitchingViewMode || _suppressEffectsSync || !IsWebtoonMode) return;

        double clamped = Math.Clamp(value, 0.25, 4.0);
        _savedWebtoonZoom = clamped;
        ComicImage.WebtoonZoom = clamped;
        SaveImageSettingsToLibrary(ComicImage);
    }

    [RelayCommand]
    public void ToggleManga()
    {
        if (IsWebtoonMode) return;
        MangaMode = !MangaMode;
        _settings.MangaMode = MangaMode;
        if (IsGuidedViewActive)
            RefreshGuidedPanelsForCurrentPage(startAtLastPanel: false);
        else
            _ = RenderCurrentPageAsync();
        ShowHud(_loc[MangaMode ? "hud.mangaOn" : "hud.mangaOff"]);
    }

    [RelayCommand]
    public void ToggleThumbs()
    {
        ThumbsVisible = !ThumbsVisible;
        if (ThumbsVisible)
        {
            for (int i = 0; i < Math.Min(20, Thumbnails.Count); i++)
                Thumbnails[i].EnsureLoaded();
        }
        ShowHud(_loc[ThumbsVisible ? "hud.thumbsShown" : "hud.thumbsHidden"]);
    }

    [RelayCommand]
    public void ToggleAutoLevels()
    {
        AutoLevels = !AutoLevels;
        ShowHud(_loc[AutoLevels ? "hud.autoLevelsOn" : "hud.autoLevelsOff"]);
    }

    [RelayCommand]
    public void ToggleAutoCrop()
    {
        if (IsWebtoonMode) return;
        AutoCrop = !AutoCrop;
    }

    [RelayCommand]
    public void ToggleEffects()
    {
        IsEffectsOpen = !IsEffectsOpen;
        if (IsEffectsOpen)
        {
            Effects.RefreshPresets();
            Effects.LoadFrom(ComicImage);
        }
    }

    [RelayCommand]
    public void CloseEffects() => IsEffectsOpen = false;

    [RelayCommand]
    public void ToggleMetadata()
    {
        if (!HasMetadata)
        {
            ShowHud(_loc["comic.noMetadata"]);
            return;
        }
        IsEffectsOpen = false;
        IsMetadataOpen = !IsMetadataOpen;
    }

    [RelayCommand]
    public void CloseMetadata() => IsMetadataOpen = false;

    [RelayCommand]
    private void SelectSidePanelTab(string tabIdx)
    {
        if (int.TryParse(tabIdx, out int idx))
        {
            SidePanelTabIndex = Math.Clamp(idx, 0, 1);
            OnPropertyChanged(nameof(IsSideThumbsTab));
            OnPropertyChanged(nameof(IsSideBookmarksTab));
        }
    }

    private void LoadBookmarks()
    {
        Bookmarks.Clear();
        if (_annotationRepo is null) return;
        foreach (var bm in _annotationRepo.GetComicBookmarks(ComicPath))
            Bookmarks.Add(bm);
        UpdateBookmarkState();
    }

    private void UpdateBookmarkState()
        => IsCurrentPageBookmarked = Bookmarks.Any(b => b.PageIndex == CurrentIndex);

    [RelayCommand]
    private void ToggleClickToTurnPage()
    {
        ClickToTurnPage = !ClickToTurnPage;
        _settings.ComicClickToTurnPage = ClickToTurnPage;
        _settingsRepo?.Set(nameof(AppSettings.ComicClickToTurnPage), ClickToTurnPage);
    }

    [RelayCommand]
    public void ToggleBookmarkCurrentPage()
    {
        if (_annotationRepo is null || TotalPages == 0 || IsFromClipboard) return;
        var existing = Bookmarks.FirstOrDefault(b => b.PageIndex == CurrentIndex);
        if (existing is not null)
        {
            _annotationRepo.DeleteComicBookmark(existing.Id);
            Bookmarks.Remove(existing);
            IsCurrentPageBookmarked = false;
            ShowHud(_loc["epub.bookmarkRemoved"]);
            return;
        }

        BookmarkDialogText = "";
        IsEffectsOpen = false;
        IsMetadataOpen = false;
        IsBookmarkDialogOpen = true;
    }

    [RelayCommand]
    private void ConfirmBookmarkDialog()
    {
        AddBookmarkWithDescription(BookmarkDialogText);
        IsBookmarkDialogOpen = false;
        BookmarkDialogText = "";
    }

    [RelayCommand]
    private void CancelBookmarkDialog()
    {
        IsBookmarkDialogOpen = false;
        BookmarkDialogText = "";
    }

    public ComicBookmarkEntry? AddBookmarkWithDescription(string? description)
    {
        if (_annotationRepo is null || TotalPages == 0) return null;
        string title = FormatBookmarkTitle(_loc["reader.page"], CurrentIndex, description);
        var added = _annotationRepo.AddComicBookmark(ComicPath, CurrentIndex, title);
        Bookmarks.Add(added);
        IsCurrentPageBookmarked = true;
        ShowHud(_loc["epub.bookmarkAdded"]);
        return added;
    }

    public static string FormatBookmarkTitle(string pageWord, int pageIndex, string? description)
    {
        string baseTitle = $"{pageWord} {pageIndex + 1}";
        string desc = (description ?? "").Trim();
        return string.IsNullOrEmpty(desc) ? baseTitle : $"{baseTitle} {desc}";
    }

    [RelayCommand]
    private void GoToBookmark(ComicBookmarkEntry? entry)
    {
        if (entry is null) return;
        GoToPage(entry.PageIndex);
    }

    [RelayCommand]
    private void DeleteBookmark(ComicBookmarkEntry? entry)
    {
        if (entry is null || _annotationRepo is null) return;
        _annotationRepo.DeleteComicBookmark(entry.Id);
        Bookmarks.Remove(entry);
        UpdateBookmarkState();
    }

    public void SetPreviewOriginal(bool active)
    {
        if (IsPreviewOriginal == active) return;
        IsPreviewOriginal = active;
        NotifyWebtoonEffectsChanged();
        if (active)
            ShowHud(_loc["image.previewOriginal"]);

        if (AutoLevels || AutoCrop)
        {
            if (IsWebtoonMode)
            {
                foreach (var page in WebtoonPages)
                    page.ReloadIfLoaded();
            }
            else
            {
                _ = RenderCurrentPageAsync();
            }
        }
    }

    public void SetZoomFromDoubleClick(double zoom)
    {
        ZoomFactor = Math.Clamp(zoom, 0.25, 4.0);
        ShowHud(_loc.Translate("hud.zoom", ("pct", Math.Round(ZoomFactor * 100))));
    }

    [RelayCommand]
    private void ResetEffectSlider(string key)
    {
        switch (key)
        {
            case nameof(Brightness): Brightness = 100; break;
            case nameof(Contrast): Contrast = 100; break;
            case nameof(Sharp): Sharp = 0; break;
            case nameof(Gamma): Gamma = 100; break;
            case nameof(BlackLevel): BlackLevel = 0; break;
            case nameof(Exposure): Exposure = 0; break;
            case nameof(TempOriginal): TempOriginal = 6500; break;
            case nameof(TempIntended): TempIntended = 6500; break;
            case nameof(Saturation): Saturation = 100; break;
        }
    }

    [RelayCommand]
    private void ResetComicEffects()
    {
        var preservedViewMode = ComicImage.ViewMode;
        var defs = ComicImageSettings.FromDefaults(_settings);
        defs.ViewMode = preservedViewMode;
        SaveImageSettingsToLibrary(preservedViewMode.HasValue ? defs : null, immediate: true);
        ApplyUpdatedComicImageSettings(defs, reRenderPages: true);
    }

    partial void OnBrightnessChanged(int value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.Brightness = value;
        NotifyWebtoonEffectsChanged();
        SaveImageSettingsToLibrary(ComicImage);
    }

    partial void OnContrastChanged(int value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.Contrast = value;
        NotifyWebtoonEffectsChanged();
        SaveImageSettingsToLibrary(ComicImage);
    }

    partial void OnSharpChanged(int value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.Sharp = value;
        NotifyWebtoonEffectsChanged();
        SaveImageSettingsToLibrary(ComicImage);
    }

    partial void OnGammaChanged(int value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.Gamma = Math.Clamp(value, 30, 250);
        NotifyWebtoonEffectsChanged();
        SaveImageSettingsToLibrary(ComicImage);
    }

    partial void OnBlackLevelChanged(int value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.BlackLevel = Math.Clamp(value, -20, 25);
        NotifyWebtoonEffectsChanged();
        SaveImageSettingsToLibrary(ComicImage);
    }

    partial void OnExposureChanged(int value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.Exposure = Math.Clamp(value, -30, 30);
        NotifyWebtoonEffectsChanged();
        SaveImageSettingsToLibrary(ComicImage);
    }

    partial void OnTempOriginalChanged(int value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.TempOriginal = Math.Clamp(value, 2000, 12000);
        NotifyWebtoonEffectsChanged();
        SaveImageSettingsToLibrary(ComicImage);
    }

    partial void OnTempIntendedChanged(int value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.TempIntended = Math.Clamp(value, 2000, 12000);
        NotifyWebtoonEffectsChanged();
        SaveImageSettingsToLibrary(ComicImage);
    }

    partial void OnSaturationChanged(int value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.Saturation = Math.Clamp(value, 0, 200);
        NotifyWebtoonEffectsChanged();
        SaveImageSettingsToLibrary(ComicImage);
    }

    partial void OnWarmPaperFilterChanged(bool value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.WarmPaperFilter = value;
        NotifyWebtoonEffectsChanged();
        SaveImageSettingsToLibrary(ComicImage);
    }

    partial void OnGrayscaleCleanFilterChanged(bool value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.GrayscaleCleanFilter = value;
        NotifyWebtoonEffectsChanged();
        SaveImageSettingsToLibrary(ComicImage);
    }

    partial void OnInvertColorsFilterChanged(bool value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.InvertColorsFilter = value;
        NotifyWebtoonEffectsChanged();
        SaveImageSettingsToLibrary(ComicImage);
    }

    partial void OnAutoLevelsChanged(bool value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.AutoLevels = value;
        SaveImageSettingsToLibrary(ComicImage);
        _cache.InvalidateProcessedCache();
        InvalidateWebtoonPagesForReRender();
        _ = RenderCurrentPageAsync();
    }

    partial void OnAutoCropChanged(bool value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.AutoCrop = value;
        SaveImageSettingsToLibrary(ComicImage);
        _cache.InvalidateProcessedCache();
        InvalidateWebtoonPagesForReRender();
        _ = RenderCurrentPageAsync();
    }

    partial void OnComicReaderBgIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsComicReaderBgCustom));
        if (_suppressEffectsSync) return;
        if (value == 5)
        {
            string hex = $"#{ComicReaderBgColor.R:X2}{ComicReaderBgColor.G:X2}{ComicReaderBgColor.B:X2}";
            ComicImage.ReaderBg = hex;
            SaveImageSettingsToLibrary(ComicImage);
            ApplyReaderBackground();
            return;
        }
        string key = value switch
        {
            1 => "black",
            2 => "gray",
            3 => "white",
            4 => "cream",
            _ => "default"
        };
        ComicImage.ReaderBg = key;
        SaveImageSettingsToLibrary(ComicImage);
        ApplyReaderBackground();
        _suppressEffectsSync = true;
        SyncEffectsBackgroundFields();
        _suppressEffectsSync = false;
    }

    partial void OnComicReaderBgColorChanged(Color value)
    {
        if (_suppressEffectsSync) return;
        string hex = $"#{value.R:X2}{value.G:X2}{value.B:X2}";
        _suppressEffectsSync = true;
        ComicReaderBgIndex = 5;
        _suppressEffectsSync = false;
        OnPropertyChanged(nameof(IsComicReaderBgCustom));
        ComicImage.ReaderBg = hex;
        SaveImageSettingsToLibrary(ComicImage);
        ApplyReaderBackground();
    }

    private void SyncEffectsBackgroundFields()
    {
        string bg = string.IsNullOrWhiteSpace(ComicImage.ReaderBg) ? _settings.ReaderBg : ComicImage.ReaderBg;
        ComicReaderBgIndex = bg switch
        {
            "default" or null or "" => 0,
            "black" => 1,
            "gray" => 2,
            "white" => 3,
            "cream" => 4,
            _ => 5
        };
        string hex = bg switch
        {
            "black" => "#000000",
            "gray" => "#404040",
            "white" => "#FFFFFF",
            "cream" => "#F5F0E1",
            "default" or null or "" => _settings.Theme == "light" ? "#e8e8ee" : "#0d0d16",
            _ when bg.StartsWith('#') => bg,
            _ => "#0d0d16"
        };
        ComicReaderBgColor = Color.TryParse(hex, out var c) ? c : Color.Parse("#0d0d16");
        OnPropertyChanged(nameof(IsComicReaderBgCustom));
    }

    [RelayCommand]
    public void ZoomIn()
    {
        ZoomFactor = Math.Clamp(ZoomFactor * 1.15, 0.25, 4.0);
        ShowHud(_loc.Translate("hud.zoom", ("pct", Math.Round(ZoomFactor * 100))));
    }

    [RelayCommand]
    public void ZoomOut()
    {
        ZoomFactor = Math.Clamp(ZoomFactor / 1.15, 0.25, 4.0);
        ShowHud(_loc.Translate("hud.zoom", ("pct", Math.Round(ZoomFactor * 100))));
    }

    public void ResetZoom()
    {
        ZoomFactor = 1.0;
        ShowHud(_loc.Translate("hud.zoom", ("pct", 100)));
    }

    [RelayCommand]
    public void Rotate90()
    {
        if (IsWebtoonMode) return;
        Rotation = (Rotation + 90) % 360;
        ComicImage.Rotation = Rotation;
        ComicImage.PageRotations?.Remove(CurrentIndex);
        SaveImageSettingsToLibrary(ComicImage);
        ShowHud(_loc.Translate("hud.rotation", ("deg", Rotation)));
    }

    [RelayCommand]
    public void Rotate90Reverse()
    {
        if (IsWebtoonMode) return;
        Rotation = (Rotation + 270) % 360;
        ComicImage.Rotation = Rotation;
        ComicImage.PageRotations?.Remove(CurrentIndex);
        SaveImageSettingsToLibrary(ComicImage);
        ShowHud(_loc.Translate("hud.rotation", ("deg", Rotation)));
    }

    [RelayCommand]
    public void RotatePage90()
    {
        if (IsWebtoonMode) return;
        Rotation = (Rotation + 90) % 360;
        ComicImage.PageRotations ??= new Dictionary<int, int>();
        ComicImage.PageRotations[CurrentIndex] = Rotation;
        SaveImageSettingsToLibrary(ComicImage);
        ShowHud(_loc.Translate("hud.rotationPage", ("deg", Rotation)));
    }

    [RelayCommand]
    private void RequestExport() => ExportRequested?.Invoke();

    [RelayCommand]
    private void RequestSettings() => SettingsRequested?.Invoke();

    [RelayCommand]
    private void RequestHelp() => HelpRequested?.Invoke();

    [RelayCommand]
    private void RequestFullscreen() => FullscreenRequested?.Invoke();

    [RelayCommand]
    private void OpenFolderInExplorer() => OpenFolderInExplorerRequested?.Invoke(ComicPath);

    public void CycleViewMode()
    {
        var next = ViewMode switch
        {
            ViewMode.Single => ViewMode.Double,
            ViewMode.Double => ViewMode.Webtoon,
            _ => ViewMode.Single
        };
        SetViewMode(next.ToString());
        string hudKey = next switch
        {
            ViewMode.Single => "hud.viewSingle",
            ViewMode.Double => "hud.viewDouble",
            _ => "hud.viewWebtoon"
        };
        ShowHud(_loc[hudKey]);
    }

    public void CycleFitMode()
    {
        if (IsWebtoonMode) return;
        var next = FitMode switch
        {
            FitMode.FitWidth => FitMode.FitHeight,
            FitMode.FitHeight => FitMode.Original,
            _ => FitMode.FitWidth
        };
        SetFitMode(next.ToString());
        string hudKey = next switch
        {
            FitMode.FitWidth => "hud.fitWidth",
            FitMode.FitHeight => "hud.fitHeight",
            _ => "hud.fitOriginal"
        };
        ShowHud(_loc[hudKey]);
    }

    public void ApplyUpdatedComicImageSettings(ComicImageSettings updated, bool reRenderPages)
    {
        ComicImage = updated;
        OnPropertyChanged(nameof(ComicImage));
        NotifyWebtoonEffectsChanged();
        _suppressEffectsSync = true;
        Brightness = updated.Brightness;
        Contrast = updated.Contrast;
        Sharp = updated.Sharp;
        Gamma = Math.Clamp(updated.Gamma, 30, 250);
        BlackLevel = Math.Clamp(updated.BlackLevel, -20, 25);
        Exposure = Math.Clamp(updated.Exposure, -30, 30);
        TempOriginal = Math.Clamp(updated.TempOriginal, 2000, 12000);
        TempIntended = Math.Clamp(updated.TempIntended, 2000, 12000);
        Saturation = Math.Clamp(updated.Saturation, 0, 200);
        AutoLevels = updated.AutoLevels;
        AutoCrop = updated.AutoCrop;
        WarmPaperFilter = updated.WarmPaperFilter;
        GrayscaleCleanFilter = updated.GrayscaleCleanFilter;
        InvertColorsFilter = updated.InvertColorsFilter;
        GuidedViewTtsBlockDelayMs = Math.Clamp(updated.GuidedViewTtsBlockDelayMs, 0, 60000);
        GuidedViewAdvanceDelayMs = Math.Clamp(updated.GuidedViewAdvanceDelayMs, 0, 60000);
        Rotation = updated.PageRotations is not null && updated.PageRotations.TryGetValue(CurrentIndex, out int pageRot)
            ? pageRot
            : updated.Rotation;
        SyncEffectsBackgroundFields();
        _suppressEffectsSync = false;
        Effects.LoadFrom(updated);
        ApplyReaderBackground();

        if (reRenderPages)
        {
            _cache.InvalidateProcessedCache();
            InvalidateWebtoonPagesForReRender();
            _ = RenderCurrentPageAsync();
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // OCR & TTS PARA CÓMICS
    // ═══════════════════════════════════════════════════════════════

    private void InitializeOcrAndTts()
    {
        _suppressOcrSave = true;
        OcrKeepSelectionMode = _settings.OcrKeepSelectionMode;
        GuidedViewAutoTts = _settings.GuidedViewAutoTts;
        GuidedViewAutoTtsTranslate = _settings.GuidedViewAutoTtsTranslate;
        GuidedViewAutoAdvance = _settings.GuidedViewAutoAdvance;
        GuidedViewLowercaseTts = _settings.GuidedViewLowercaseTts;
        GuidedViewShowTextHighlight = _settings.GuidedViewShowTextHighlight;
        GuidedViewHighlightColor = Color.TryParse(_settings.GuidedViewHighlightColor, out var hc)
            ? hc : Color.FromRgb(0xB8, 0x9C, 0xF2);
        GuidedViewHighlightThickness = Math.Clamp(_settings.GuidedViewHighlightThickness, 1.0, 8.0);
        GuidedViewHighlightFillEnabled = _settings.GuidedViewHighlightFillEnabled;
        GuidedViewHighlightFillColor = Color.TryParse(_settings.GuidedViewHighlightFillColor, out var fc)
            ? fc : Color.FromRgb(0x9D, 0x7D, 0xD9);
        GuidedViewHighlightFillOpacity = Math.Clamp(_settings.GuidedViewHighlightFillOpacity, 0, 90);

        OcrNllbLanguages.Clear();
        foreach (var lang in TranslationModelCatalog.NllbLanguages)
            OcrNllbLanguages.Add(lang);
        SelectedOcrNllbSource = OcrNllbLanguages.FirstOrDefault(l =>
            string.Equals(l.ShortCode, _settings.OcrLocalTranslateNllbSource, StringComparison.OrdinalIgnoreCase))
            ?? OcrNllbLanguages.FirstOrDefault(l => l.ShortCode == "en")
            ?? OcrNllbLanguages.FirstOrDefault();
        SelectedOcrNllbTarget = OcrNllbLanguages.FirstOrDefault(l =>
            string.Equals(l.ShortCode, _settings.OcrLocalTranslateNllbTarget, StringComparison.OrdinalIgnoreCase))
            ?? OcrNllbLanguages.FirstOrDefault(l => l.ShortCode == "es")
            ?? OcrNllbLanguages.FirstOrDefault();
        OcrLocalTranslateEnabled = _settings.OcrLocalTranslateEnabled;

        RefreshOcrEngineOptions();
        RefreshLocalTranslationModels();

        _ocrTtsAllVoices.Clear();
        if (_ocrTts.IsSupported)
            _ocrTtsAllVoices.AddRange(_ocrTts.GetVoices());

        RebuildOcrTtsLanguages();
        RebuildOcrTtsAudioOutputs(_settings.OcrTtsAudioOutputId);
        LoadActiveOcrTtsProfileToUi();
        _suppressOcrSave = false;
    }

    public void RefreshLocalTranslationModels()
    {
        var inv = TranslationModelDiscovery.DiscoverModels();
        HasLocalTranslationModels = inv.HasAnyModel;
        if (!HasLocalTranslationModels && OcrTtsProfileIndex != 0)
            OcrTtsProfileIndex = 0;

        bool prev = _suppressOcrSave;
        _suppressOcrSave = true;
        try
        {
            string? currentId = SelectedOcrTranslationTarget?.Id ?? _settings.OcrLocalTranslateModelId;
            OcrTranslationTargets.Clear();

            foreach (var model in inv.Models)
            {
                if (model.Descriptor.Kind == TranslationModelKind.OpusMt)
                    OcrTranslationTargets.Add(new TranslationTargetOption(model.Descriptor.Id, model.Descriptor.DisplayName, directModel: model));
            }

            foreach (var bridge in inv.BridgePairs)
            {
                string label = $"{bridge.SourceLang.ToUpperInvariant()} → {bridge.TargetLang.ToUpperInvariant()} ({_loc["epub.translateLocalBridgeSuffix"]})";
                OcrTranslationTargets.Add(new TranslationTargetOption($"bridge:{bridge.SourceLang}-{bridge.TargetLang}", label, bridgePair: bridge));
            }

            if (inv.NllbModel is { } nllb)
                OcrTranslationTargets.Add(new TranslationTargetOption(nllb.Descriptor.Id, nllb.Descriptor.DisplayName, directModel: nllb));

            SelectedOcrTranslationTarget = !string.IsNullOrWhiteSpace(currentId)
                ? (OcrTranslationTargets.FirstOrDefault(t => string.Equals(t.Id, currentId, StringComparison.OrdinalIgnoreCase))
                   ?? OcrTranslationTargets.FirstOrDefault())
                : OcrTranslationTargets.FirstOrDefault();
        }
        finally
        {
            _suppressOcrSave = prev;
        }

        OnPropertyChanged(nameof(ShowOcrLocalTranslation));
        OnPropertyChanged(nameof(IsOcrTranslationNllbSelected));
        OnPropertyChanged(nameof(ShowOcrTranslatedTtsButton));
        OnPropertyChanged(nameof(CanManualTranslateOcr));
        OnPropertyChanged(nameof(ShowGuidedAutoTtsTranslateOption));
        OnPropertyChanged(nameof(ShowGuidedPanelTranslation));
    }

    [RelayCommand]
    private void SelectOcrTtsProfile(string? profileIdx)
    {
        if (!ShowOcrLocalTranslation)
        {
            OcrTtsProfileIndex = 0;
            return;
        }
        if (int.TryParse(profileIdx, out int idx))
            OcrTtsProfileIndex = Math.Clamp(idx, 0, 1);
    }

    partial void OnOcrTtsProfileIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsOcrTtsOriginalProfile));
        OnPropertyChanged(nameof(IsOcrTtsTranslatedProfile));
        LoadActiveOcrTtsProfileToUi();
    }

    private void LoadActiveOcrTtsProfileToUi()
    {
        bool prev = _suppressOcrSave;
        _suppressOcrSave = true;
        try
        {
            bool translated = IsOcrTtsTranslatedProfile;
            string langFilter = translated ? _settings.OcrTranslatedTtsLanguageFilter : _settings.OcrTtsLanguageFilter;
            string voiceName = translated ? _settings.OcrTranslatedTtsVoiceName : _settings.OcrTtsVoiceName;
            string audioId = translated
                ? (string.IsNullOrWhiteSpace(_settings.OcrTranslatedTtsAudioOutputId)
                    ? _settings.OcrTtsAudioOutputId
                    : _settings.OcrTranslatedTtsAudioOutputId)
                : _settings.OcrTtsAudioOutputId;
            int rate = translated ? _settings.OcrTranslatedTtsRate : _settings.OcrTtsRate;
            int volume = translated ? _settings.OcrTranslatedTtsVolume : _settings.OcrTtsVolume;
            int pitch = translated ? _settings.OcrTranslatedTtsPitch : _settings.OcrTtsPitch;

            OcrTtsRate = Math.Clamp(rate, -10, 10);
            OcrTtsVolume = Math.Clamp(volume, 0, 100);
            OcrTtsPitch = Math.Clamp(pitch, -50, 50);

            if (OcrTtsLanguages.Count > 0)
            {
                int lIdx = OcrTtsLanguages.ToList().FindIndex(l =>
                    string.Equals(l.Code, langFilter, StringComparison.OrdinalIgnoreCase));
                OcrTtsLanguageFilterIndex = lIdx >= 0 ? lIdx : 0;
            }

            RebuildFilteredOcrTtsVoices(voiceName);

            if (OcrTtsAudioOutputs.Count > 0)
            {
                int aIdx = !string.IsNullOrWhiteSpace(audioId)
                    ? OcrTtsAudioOutputs.ToList().FindIndex(a => string.Equals(a.Id, audioId, StringComparison.OrdinalIgnoreCase))
                    : -1;
                OcrTtsAudioOutputIndex = aIdx >= 0 ? aIdx : 0;
            }
            else
            {
                OcrTtsAudioOutputIndex = -1;
            }
        }
        finally
        {
            _suppressOcrSave = prev;
        }
    }

    private void RebuildOcrTtsLanguages()
    {
        int prevIdx = OcrTtsLanguageFilterIndex;
        string? prevCode = prevIdx >= 0 && prevIdx < OcrTtsLanguages.Count ? OcrTtsLanguages[prevIdx].Code : null;

        OcrTtsLanguages.Clear();
        OcrTtsLanguages.Add(new TtsLanguageFilterChoice("", _loc["epub.ttsAllLanguages"]));

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var langs = new List<TtsLanguageFilterChoice>();
        foreach (var v in _ocrTtsAllVoices)
        {
            if (string.IsNullOrWhiteSpace(v.LanguageCode)) continue;
            if (seen.Add(v.LanguageCode))
            {
                string label = string.IsNullOrWhiteSpace(v.LanguageName) ? v.LanguageCode : v.LanguageName;
                langs.Add(new TtsLanguageFilterChoice(v.LanguageCode, label));
            }
        }
        langs.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase));
        foreach (var l in langs)
            OcrTtsLanguages.Add(l);

        if (prevCode is not null)
        {
            int idx = OcrTtsLanguages.ToList().FindIndex(l => string.Equals(l.Code, prevCode, StringComparison.OrdinalIgnoreCase));
            OcrTtsLanguageFilterIndex = idx >= 0 ? idx : 0;
        }
    }

    private void RebuildFilteredOcrTtsVoices(string? preferredId)
    {
        string filterCode = OcrTtsLanguageFilterIndex >= 0 && OcrTtsLanguageFilterIndex < OcrTtsLanguages.Count
            ? OcrTtsLanguages[OcrTtsLanguageFilterIndex].Code
            : "";

        bool prevSuppress = _suppressOcrSave;
        _suppressOcrSave = true;
        try
        {
            OcrTtsVoices.Clear();
            foreach (var v in _ocrTtsAllVoices)
            {
                if (string.IsNullOrEmpty(filterCode) ||
                    string.Equals(v.LanguageCode, filterCode, StringComparison.OrdinalIgnoreCase))
                {
                    OcrTtsVoices.Add(v);
                }
            }

            if (OcrTtsVoices.Count > 0)
            {
                int idx = !string.IsNullOrWhiteSpace(preferredId)
                    ? OcrTtsVoices.ToList().FindIndex(v => string.Equals(v.Id, preferredId, StringComparison.OrdinalIgnoreCase))
                    : -1;
                OcrTtsVoiceIndex = idx >= 0 ? idx : 0;
            }
            else
            {
                OcrTtsVoiceIndex = -1;
            }
            UpdateOcrTtsPitchSupport();
        }
        finally
        {
            _suppressOcrSave = prevSuppress;
        }
    }

    private void RebuildOcrTtsAudioOutputs(string? preferredId)
    {
        OcrTtsAudioOutputs.Clear();
        if (_ocrTts.IsSupported)
        {
            foreach (var a in _ocrTts.GetAudioOutputs())
                OcrTtsAudioOutputs.Add(a);
        }

        if (OcrTtsAudioOutputs.Count > 0)
        {
            int idx = !string.IsNullOrWhiteSpace(preferredId)
                ? OcrTtsAudioOutputs.ToList().FindIndex(a => string.Equals(a.Id, preferredId, StringComparison.OrdinalIgnoreCase))
                : -1;
            OcrTtsAudioOutputIndex = idx >= 0 ? idx : 0;
        }
        else
        {
            OcrTtsAudioOutputIndex = -1;
        }
    }

    private void UpdateOcrTtsPitchSupport()
    {
        var selected = OcrTtsVoiceIndex >= 0 && OcrTtsVoiceIndex < OcrTtsVoices.Count
            ? OcrTtsVoices[OcrTtsVoiceIndex]
            : null;
        CanAdjustOcrTtsPitch = selected is null || _ocrTts.SupportsPitch(selected.Id);
    }

    private void SaveOcrSettings(bool immediate = false)
    {
        if (_suppressOcrSave) return;
        _settings.OcrKeepSelectionMode = OcrKeepSelectionMode;
        if (SelectedOcrLanguageIndex >= 0 && SelectedOcrLanguageIndex < OcrLanguages.Count)
            _settings.OcrLanguageTag = OcrLanguages[SelectedOcrLanguageIndex].Tag;

        string langFilter = OcrTtsLanguageFilterIndex >= 0 && OcrTtsLanguageFilterIndex < OcrTtsLanguages.Count
            ? OcrTtsLanguages[OcrTtsLanguageFilterIndex].Code
            : "";
        string voiceName = OcrTtsVoiceIndex >= 0 && OcrTtsVoiceIndex < OcrTtsVoices.Count
            ? OcrTtsVoices[OcrTtsVoiceIndex].Id
            : "";
        string audioId = OcrTtsAudioOutputIndex >= 0 && OcrTtsAudioOutputIndex < OcrTtsAudioOutputs.Count
            ? OcrTtsAudioOutputs[OcrTtsAudioOutputIndex].Id
            : "";

        if (IsOcrTtsTranslatedProfile)
        {
            if (OcrTtsLanguageFilterIndex >= 0 && OcrTtsLanguageFilterIndex < OcrTtsLanguages.Count)
                _settings.OcrTranslatedTtsLanguageFilter = langFilter;
            if (OcrTtsVoiceIndex >= 0 && OcrTtsVoiceIndex < OcrTtsVoices.Count)
                _settings.OcrTranslatedTtsVoiceName = voiceName;
            if (OcrTtsAudioOutputIndex >= 0 && OcrTtsAudioOutputIndex < OcrTtsAudioOutputs.Count)
                _settings.OcrTranslatedTtsAudioOutputId = audioId;
            _settings.OcrTranslatedTtsRate = OcrTtsRate;
            _settings.OcrTranslatedTtsVolume = OcrTtsVolume;
            _settings.OcrTranslatedTtsPitch = OcrTtsPitch;
        }
        else
        {
            if (OcrTtsLanguageFilterIndex >= 0 && OcrTtsLanguageFilterIndex < OcrTtsLanguages.Count)
                _settings.OcrTtsLanguageFilter = langFilter;
            if (OcrTtsVoiceIndex >= 0 && OcrTtsVoiceIndex < OcrTtsVoices.Count)
                _settings.OcrTtsVoiceName = voiceName;
            if (OcrTtsAudioOutputIndex >= 0 && OcrTtsAudioOutputIndex < OcrTtsAudioOutputs.Count)
                _settings.OcrTtsAudioOutputId = audioId;
            _settings.OcrTtsRate = OcrTtsRate;
            _settings.OcrTtsVolume = OcrTtsVolume;
            _settings.OcrTtsPitch = OcrTtsPitch;
        }
        _settings.OcrLocalTranslateEnabled = OcrLocalTranslateEnabled;
        if (SelectedOcrTranslationTarget is not null)
            _settings.OcrLocalTranslateModelId = SelectedOcrTranslationTarget.Id;
        if (SelectedOcrNllbSource is not null)
            _settings.OcrLocalTranslateNllbSource = SelectedOcrNllbSource.ShortCode;
        if (SelectedOcrNllbTarget is not null)
            _settings.OcrLocalTranslateNllbTarget = SelectedOcrNllbTarget.ShortCode;
        _settings.GuidedViewAutoTts = GuidedViewAutoTts;
        _settings.GuidedViewAutoTtsTranslate = GuidedViewAutoTtsTranslate;
        _settings.GuidedViewAutoAdvance = GuidedViewAutoAdvance;
        _settings.GuidedViewTtsBlockDelayMs = GuidedViewTtsBlockDelayMs;
        _settings.GuidedViewAdvanceDelayMs = GuidedViewAdvanceDelayMs;
        _settings.GuidedViewLowercaseTts = GuidedViewLowercaseTts;
        _settings.GuidedViewShowTextHighlight = GuidedViewShowTextHighlight;
        _settings.GuidedViewHighlightColor = $"#{GuidedViewHighlightColor.R:X2}{GuidedViewHighlightColor.G:X2}{GuidedViewHighlightColor.B:X2}";
        _settings.GuidedViewHighlightThickness = Math.Round(GuidedViewHighlightThickness, 1);
        _settings.GuidedViewHighlightFillEnabled = GuidedViewHighlightFillEnabled;
        _settings.GuidedViewHighlightFillColor = $"#{GuidedViewHighlightFillColor.R:X2}{GuidedViewHighlightFillColor.G:X2}{GuidedViewHighlightFillColor.B:X2}";
        _settings.GuidedViewHighlightFillOpacity = GuidedViewHighlightFillOpacity;

        if (_settingsRepo is null) return;

        if (immediate || OcrSettingsSaveDebounceMs <= 0)
        {
            CancelAndDispose(ref _ocrSettingsSaveDebounceCts);
            lock (_pendingOcrSettingsLock)
                _hasPendingOcrSettingsSave = false;
            _settingsRepo.SaveAll(_settings);
            return;
        }

        lock (_pendingOcrSettingsLock)
            _hasPendingOcrSettingsSave = true;

        CancelAndDispose(ref _ocrSettingsSaveDebounceCts);
        var cts = new CancellationTokenSource();
        _ocrSettingsSaveDebounceCts = cts;
        var ct = cts.Token;
        int delayMs = OcrSettingsSaveDebounceMs;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
                FlushPendingOcrSettingsSave();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logService?.Warn("OcrSettings", "Error guardando ajustes de OCR/TTS", ex);
            }
        }, ct);
    }

    internal void FlushPendingOcrSettingsSave()
    {
        bool shouldSave;
        lock (_pendingOcrSettingsLock)
        {
            shouldSave = _hasPendingOcrSettingsSave;
            _hasPendingOcrSettingsSave = false;
        }
        if (shouldSave && _settingsRepo is not null)
            _settingsRepo.SaveAll(_settings);
    }

    partial void OnIsGuidedViewActiveChanged(bool value)
    {
        OnPropertyChanged(nameof(CanSwitchToDoubleOrWebtoon));
        OnPropertyChanged(nameof(CanChangeFitOrZoom));
        OnPropertyChanged(nameof(CanZoomManually));
    }

    partial void OnCurrentPanelIndexChanged(int value) => OnPropertyChanged(nameof(GuidedPanelLabel));
    partial void OnTotalPanelsInPageChanged(int value) => OnPropertyChanged(nameof(GuidedPanelLabel));

    partial void OnGuidedViewAutoTtsChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowGuidedAutoTtsTranslateOption));
        SaveOcrSettings();
        if (!value)
        {
            CancelGuidedAutoTts();
        }
        else if (IsGuidedViewActive && ActiveGuidedPanelRect is SKRectI panel)
        {
            _ = RunGuidedPanelAutoTtsAsync(panel);
        }
    }

    partial void OnGuidedViewAutoTtsTranslateChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowGuidedPanelTranslation));
        SaveOcrSettings();
        if (IsGuidedViewActive && GuidedViewAutoTts && ActiveGuidedPanelRect is SKRectI panel && !_suppressOcrSave)
            _ = RunGuidedPanelAutoTtsAsync(panel);
        else if (IsGuidedViewActive && IsGuidedPanelTextOpen && ActiveGuidedPanelRect is SKRectI p2 && !_suppressOcrSave)
            _ = RefreshGuidedPanelTextAsync(p2);
    }

    partial void OnGuidedPanelOcrTextChanged(string value) => OnPropertyChanged(nameof(HasGuidedPanelOcrText));
    partial void OnGuidedPanelTranslatedTextChanged(string value) => OnPropertyChanged(nameof(HasGuidedPanelTranslatedText));

    partial void OnGuidedViewAutoAdvanceChanged(bool value) => SaveOcrSettings();
    partial void OnGuidedViewTtsBlockDelayMsChanged(int value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.GuidedViewTtsBlockDelayMs = value;
        SaveImageSettingsToLibrary(ComicImage);
        SaveOcrSettings();
    }

    partial void OnGuidedViewAdvanceDelayMsChanged(int value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.GuidedViewAdvanceDelayMs = value;
        SaveImageSettingsToLibrary(ComicImage);
        SaveOcrSettings();
    }
    partial void OnGuidedViewLowercaseTtsChanged(bool value) => SaveOcrSettings();
    partial void OnGuidedViewShowTextHighlightChanged(bool value) => SaveOcrSettings();
    partial void OnGuidedViewHighlightColorChanged(Color value) => SaveOcrSettings();
    partial void OnGuidedViewHighlightThicknessChanged(double value) => SaveOcrSettings();
    partial void OnGuidedViewHighlightFillEnabledChanged(bool value) => SaveOcrSettings();
    partial void OnGuidedViewHighlightFillColorChanged(Color value) => SaveOcrSettings();
    partial void OnGuidedViewHighlightFillOpacityChanged(int value) => SaveOcrSettings();

    [RelayCommand]
    public void ToggleGuidedView()
    {
        if (!IsGuidedViewActive)
        {
            _savedPreGuidedViewMode = ViewMode;
            _savedPreGuidedFitMode = FitMode;
            _savedPreGuidedZoom = ZoomFactor;

            MagnifierActive = false;
            IsOcrSelectionActive = false;
            IsGuidedViewActive = true;
            _pendingGuidedLastPanel = false;

            if (ViewMode != ViewMode.Single)
            {
                ViewMode = ViewMode.Single;
                OnPropertyChanged(nameof(IsSingleMode));
                OnPropertyChanged(nameof(IsDoubleMode));
                OnPropertyChanged(nameof(IsWebtoonMode));
                OnPropertyChanged(nameof(CanUseAutoCrop));
                _ = RenderCurrentPageAsync();
            }
            else if (LeftBitmap is not null)
            {
                RefreshGuidedPanelsForCurrentPage(startAtLastPanel: false);
            }
            else
            {
                _ = RenderCurrentPageAsync();
            }

            ShowHud(_loc["guided.hudOn"], force: true);
        }
        else
        {
            CancelGuidedAutoTts();
            CancelAndDispose(ref _guidedPanelTextCts);
            IsGuidedPanelTextOpen = false;
            IsGuidedViewActive = false;
            IsGuidedViewOptionsOpen = false;
            ActiveGuidedPanelRect = null;
            _currentPagePanels = [];
            CurrentPanelIndex = 0;
            TotalPanelsInPage = 0;

            if (_savedPreGuidedViewMode.HasValue)
            {
                ViewMode = _savedPreGuidedViewMode.Value;
                OnPropertyChanged(nameof(IsSingleMode));
                OnPropertyChanged(nameof(IsDoubleMode));
                OnPropertyChanged(nameof(IsWebtoonMode));
                OnPropertyChanged(nameof(CanUseAutoCrop));
                OnPropertyChanged(nameof(CanChangeFitOrZoom));
            }
            if (_savedPreGuidedFitMode.HasValue)
            {
                FitMode = _savedPreGuidedFitMode.Value;
                OnPropertyChanged(nameof(IsFitWidth));
                OnPropertyChanged(nameof(IsFitHeight));
                OnPropertyChanged(nameof(IsFitOriginal));
            }
            if (_savedPreGuidedZoom.HasValue)
                ZoomFactor = _savedPreGuidedZoom.Value;

            _savedPreGuidedViewMode = null;
            _savedPreGuidedFitMode = null;
            _savedPreGuidedZoom = null;

            OnPropertyChanged(nameof(CanChangeFitOrZoom));
            _ = RenderCurrentPageAsync();
            ShowHud(_loc["guided.hudOff"], force: true);
        }
    }

    [RelayCommand]
    public void ToggleGuidedViewOptions()
    {
        IsGuidedViewOptionsOpen = !IsGuidedViewOptionsOpen;
    }

    [RelayCommand]
    public void NextPanel()
    {
        if (!IsGuidedViewActive)
        {
            NextPage();
            return;
        }

        if (_currentPagePanels.Count > 0 && CurrentPanelIndex + 1 < _currentPagePanels.Count)
        {
            SelectGuidedPanel(CurrentPanelIndex + 1);
            return;
        }

        if (CurrentIndex + 1 < TotalPages)
        {
            _pendingGuidedLastPanel = false;
            GoToPage(CurrentIndex + 1);
            return;
        }

        BoundaryReached?.Invoke(1);
    }

    [RelayCommand]
    public void PrevPanel()
    {
        if (!IsGuidedViewActive)
        {
            PrevPage();
            return;
        }

        if (_currentPagePanels.Count > 0 && CurrentPanelIndex > 0)
        {
            SelectGuidedPanel(CurrentPanelIndex - 1);
            return;
        }

        if (CurrentIndex > 0)
        {
            _pendingGuidedLastPanel = true;
            GoToPage(CurrentIndex - 1);
            return;
        }

        BoundaryReached?.Invoke(-1);
    }

    internal int PanelCacheCount
    {
        get { lock (_panelCacheLock) return _panelCache.Count; }
    }

    internal bool TryGetCachedPanels(
        (int Page, bool Manga, bool AutoLevels, bool AutoCrop) key,
        out IReadOnlyList<SKRectI> panels)
    {
        lock (_panelCacheLock)
        {
            if (_panelCache.TryGetValue(key, out var entry))
            {
                _panelCacheLru.Remove(entry.Node);
                _panelCacheLru.AddFirst(entry.Node);
                panels = entry.Panels;
                return true;
            }
        }
        panels = [];
        return false;
    }

    internal void CachePanels(
        (int Page, bool Manga, bool AutoLevels, bool AutoCrop) key,
        IReadOnlyList<SKRectI> panels)
    {
        lock (_panelCacheLock)
        {
            if (_panelCache.TryGetValue(key, out var existing))
            {
                _panelCacheLru.Remove(existing.Node);
                _panelCacheLru.AddFirst(existing.Node);
                _panelCache[key] = (panels, existing.Node);
                return;
            }

            while (_panelCache.Count >= MaxPanelCacheEntries && _panelCacheLru.Last is { } oldest)
            {
                _panelCacheLru.RemoveLast();
                _panelCache.Remove(oldest.Value);
            }

            var node = _panelCacheLru.AddFirst(key);
            _panelCache[key] = (panels, node);
        }
    }

    private void ApplyDetectedPanels(IReadOnlyList<SKRectI> panels, bool startAtLastPanel)
    {
        _currentPagePanels = panels;
        TotalPanelsInPage = panels.Count;
        if (panels.Count == 0)
        {
            CurrentPanelIndex = 0;
            ActiveGuidedPanelRect = null;
            return;
        }

        int idx = startAtLastPanel ? panels.Count - 1 : 0;
        SelectGuidedPanel(idx);
    }

    private void RefreshGuidedPanelsForCurrentPage(bool startAtLastPanel)
    {
        CancelAndDispose(ref _panelDetectCts);

        if (!IsGuidedViewActive || LeftBitmap?.Bitmap is null)
        {
            _currentPagePanels = [];
            TotalPanelsInPage = 0;
            CurrentPanelIndex = 0;
            ActiveGuidedPanelRect = null;
            return;
        }

        var key = (CurrentIndex, MangaMode, AutoLevels, AutoCrop);
        if (TryGetCachedPanels(key, out var panels))
        {
            ApplyDetectedPanels(panels, startAtLastPanel);
            return;
        }

        var sharedBmp = LeftBitmap;
        if (sharedBmp is null || !sharedBmp.TryAddRef()) return;

        var cts = new CancellationTokenSource();
        _panelDetectCts = cts;
        var ct = cts.Token;
        bool manga = MangaMode;
        int expectedPage = CurrentIndex;

        _ = Task.Run(() =>
        {
            try
            {
                if (ct.IsCancellationRequested || _disposed) return;
                var bmp = sharedBmp.Bitmap;
                if (bmp is null) return;

                var detected = _panelDetector.DetectPanels(bmp, manga);
                if (ct.IsCancellationRequested || _disposed) return;

                CachePanels(key, detected);

                Dispatcher.UIThread.Post(() =>
                {
                    if (ct.IsCancellationRequested || _disposed || !IsGuidedViewActive || CurrentIndex != expectedPage)
                        return;
                    ApplyDetectedPanels(detected, startAtLastPanel);
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logService?.Warn("GuidedPanels", $"Error detectando viñetas en página {expectedPage + 1}", ex);
            }
            finally
            {
                sharedBmp.Release();
            }
        }, ct);
    }

    private void SelectGuidedPanel(int index)
    {
        if (_currentPagePanels.Count == 0) return;
        int clamped = Math.Clamp(index, 0, _currentPagePanels.Count - 1);
        CurrentPanelIndex = clamped;
        var panel = _currentPagePanels[clamped];
        ActiveGuidedPanelRect = panel;

        if (GuidedViewAutoTts)
            _ = RunGuidedPanelAutoTtsAsync(panel);
        else if (IsGuidedPanelTextOpen)
            _ = RefreshGuidedPanelTextAsync(panel);
    }

    [RelayCommand]
    public void OpenOcrConfigFromGuided()
    {
        RefreshLocalTranslationModels();
        IsOcrConfigOnlyMode = true;
        OcrStatusMessage = "";
        IsOcrTtsConfigOpen = true;
        IsOcrResultOpen = true;
    }

    [RelayCommand]
    public void CloseGuidedPanelText()
    {
        CancelAndDispose(ref _guidedPanelTextCts);
        IsGuidedPanelTextLoading = false;
        IsGuidedPanelTextOpen = false;
    }

    [RelayCommand]
    public async Task ShowCurrentPanelOcrAsync()
    {
        if (LeftBitmap?.Bitmap is null) return;
        var panel = ActiveGuidedPanelRect ?? new SKRectI(0, 0, LeftBitmap.Bitmap.Width, LeftBitmap.Bitmap.Height);

        if (!IsGuidedViewActive)
        {
            var crop = CropPanelBitmapWithEffects(LeftBitmap.Bitmap, panel);
            if (crop is not null)
                await ProcessOcrCropAsync(crop);
            return;
        }

        IsGuidedPanelTextOpen = true;
        if (!GuidedViewAutoTts || string.IsNullOrWhiteSpace(GuidedPanelOcrText))
            await RefreshGuidedPanelTextAsync(panel);
    }

    private async Task RefreshGuidedPanelTextAsync(SKRectI panel)
    {
        if (LeftBitmap?.Bitmap is null || !_ocr.IsSupported) return;

        CancelAndDispose(ref _guidedPanelTextCts);
        var cts = new CancellationTokenSource();
        _guidedPanelTextCts = cts;
        var ct = cts.Token;

        using var crop = CropPanelBitmapWithEffects(LeftBitmap.Bitmap, panel);
        if (crop is null) return;

        string? langTag = SelectedOcrLanguageIndex >= 0 && SelectedOcrLanguageIndex < OcrLanguages.Count
            ? OcrLanguages[SelectedOcrLanguageIndex].Tag
            : null;

        IsGuidedPanelTextLoading = true;
        GuidedPanelTextStatus = _loc["ocr.scanning"];
        GuidedPanelOcrText = "";
        GuidedPanelTranslatedText = "";

        try
        {
            var res = await _ocr.RecognizeAsync(crop, langTag, ct);
            if (ct.IsCancellationRequested || _disposed || !IsGuidedViewActive)
                return;

            IReadOnlyList<string> blocks;
            if (res.Success && !string.IsNullOrWhiteSpace(res.Text))
            {
                if (res.Lines is { Count: > 0 })
                {
                    var initialBlocks = BuildGuidedSpeechBlocksWithCropRects(
                        res.Lines, panel, crop.Width, crop.Height, Rotation, MangaMode);
                    var refined = await RefineSpeechBlocksAsync(_ocr, crop, initialBlocks, langTag, ct);
                    blocks = refined.Select(b => OcrTextPostProcessor.FormatScannedBubbleText(b.Text))
                        .Where(s => !string.IsNullOrWhiteSpace(s))
                        .ToList();
                }
                else
                {
                    string single = OcrTextPostProcessor.FormatScannedBubbleText(res.Text);
                    blocks = string.IsNullOrWhiteSpace(single) ? [] : [single];
                }
            }
            else
            {
                blocks = [];
            }

            if (ct.IsCancellationRequested) return;

            GuidedPanelOcrText = string.Join(Environment.NewLine + Environment.NewLine, blocks);
            if (blocks.Count == 0)
            {
                GuidedPanelTextStatus = _loc["ocr.noTextFound"];
                return;
            }

            if (ShowGuidedPanelTranslation && _translationService is not null && SelectedOcrTranslationTarget is not null)
            {
                GuidedPanelTextStatus = _loc["translation.translating"];
                var translatedBlocks = new List<string>(blocks.Count);
                foreach (var blk in blocks)
                {
                    ct.ThrowIfCancellationRequested();
                    var req = new TranslationRequest(
                        Text: blk,
                        DirectModel: SelectedOcrTranslationTarget.DirectModel,
                        BridgePair: SelectedOcrTranslationTarget.BridgePair,
                        NllbSourceCode: SelectedOcrTranslationTarget.IsNllb ? SelectedOcrNllbSource?.NllbCode : null,
                        NllbTargetCode: SelectedOcrTranslationTarget.IsNllb ? SelectedOcrNllbTarget?.NllbCode : null);
                    string tr = await _translationService.TranslateAsync(req, progress: null, ct);
                    if (!string.IsNullOrWhiteSpace(tr))
                        translatedBlocks.Add(tr);
                }
                if (!ct.IsCancellationRequested)
                    GuidedPanelTranslatedText = string.Join(Environment.NewLine + Environment.NewLine, translatedBlocks);
            }

            if (!ct.IsCancellationRequested)
                GuidedPanelTextStatus = "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logService?.Warn("GuidedTts", $"Error refrescando texto de viñeta en '{ComicPath}'", ex);
            if (!ct.IsCancellationRequested)
                GuidedPanelTextStatus = _loc.Translate("translation.error", ("msg", ex.Message));
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                IsGuidedPanelTextLoading = false;
        }
    }

    public static async Task<string> RecognizePanelWithBubbleRefinementAsync(
        IOcrService ocr,
        SKBitmap panelCrop,
        SKRectI panel,
        int rotationDeg,
        bool mangaMode,
        string? langTag,
        CancellationToken ct = default)
    {
        var res = await ocr.RecognizeAsync(panelCrop, langTag, ct);
        if (!res.Success || string.IsNullOrWhiteSpace(res.Text))
            return "";

        if (res.Lines is not { Count: > 0 })
            return OcrTextPostProcessor.CleanLine(res.Text);

        var initialBlocks = BuildGuidedSpeechBlocksWithCropRects(
            res.Lines, panel, panelCrop.Width, panelCrop.Height, rotationDeg, mangaMode);
        var refined = await RefineSpeechBlocksAsync(ocr, panelCrop, initialBlocks, langTag, ct);
        if (refined.Count == 0)
            return res.Text.Trim();

        return string.Join(Environment.NewLine + Environment.NewLine, refined.Select(b => b.Text));
    }

    private SKBitmap? CropPanelBitmapWithEffects(SKBitmap src, SKRectI panel)
    {
        int left = Math.Clamp(panel.Left, 0, Math.Max(0, src.Width - 1));
        int top = Math.Clamp(panel.Top, 0, Math.Max(0, src.Height - 1));
        int right = Math.Clamp(panel.Right, left + 1, src.Width);
        int bottom = Math.Clamp(panel.Bottom, top + 1, src.Height);
        int w = right - left;
        int h = bottom - top;
        if (w <= 0 || h <= 0) return null;

        int rot = ((Rotation % 360) + 360) % 360;
        int outW = (rot == 90 || rot == 270) ? h : w;
        int outH = (rot == 90 || rot == 270) ? w : h;

        var result = new SKBitmap(new SKImageInfo(outW, outH, SKColorType.Bgra8888, SKAlphaType.Premul));
        try
        {
            using var canvas = new SKCanvas(result);
            canvas.Clear(SKColors.White);

            using var paintScope = Controls.ComicCanvasControl.CreateFilteredPaintScope(
                previewOriginal: false, Brightness, Contrast, Sharp, Gamma,
                BlackLevel, Exposure, TempOriginal, TempIntended, Saturation,
                GrayscaleCleanFilter, WarmPaperFilter, InvertColorsFilter);
            canvas.Translate(outW / 2f, outH / 2f);
            if (rot != 0) canvas.RotateDegrees(rot);
            using var img = SKImage.FromBitmap(src);
            if (img is not null)
            {
                canvas.DrawImage(
                    img,
                    new SKRect(left, top, right, bottom),
                    new SKRect(-w / 2f, -h / 2f, w / 2f, h / 2f),
                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None),
                    paintScope.Paint);
            }
            canvas.Flush();
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private void CancelGuidedAutoTts()
    {
        CancelAndDispose(ref _guidedAutoTtsCts);
        _guidedSpeechQueue = [];
        _guidedSpeechQueueIndex = 0;
        if (_guidedTtsActive)
        {
            _guidedTtsActive = false;
            _ocrTts.Stop();
            IsOcrTtsPlaying = false;
        }
        ActiveGuidedTextRects = null;
    }

    private async Task RunGuidedPanelAutoTtsAsync(SKRectI panel)
    {
        if (LeftBitmap?.Bitmap is null || !_ocr.IsSupported) return;

        CancelGuidedAutoTts();
        var cts = new CancellationTokenSource();
        _guidedAutoTtsCts = cts;
        var ct = cts.Token;

        using var crop = CropPanelBitmapWithEffects(LeftBitmap.Bitmap, panel);
        if (crop is null) return;

        string? langTag = SelectedOcrLanguageIndex >= 0 && SelectedOcrLanguageIndex < OcrLanguages.Count
            ? OcrLanguages[SelectedOcrLanguageIndex].Tag
            : null;

        try
        {
            if (IsGuidedPanelTextOpen)
            {
                IsGuidedPanelTextLoading = true;
                GuidedPanelTextStatus = _loc["ocr.scanning"];
                GuidedPanelOcrText = "";
                GuidedPanelTranslatedText = "";
            }

            var res = await _ocr.RecognizeAsync(crop, langTag, ct);
            if (ct.IsCancellationRequested || _disposed || !IsGuidedViewActive || !GuidedViewAutoTts)
                return;

            if (res.Success && !string.IsNullOrWhiteSpace(res.Text) && _ocrTts.IsSupported)
            {
                if (res.Lines is { Count: > 0 })
                {
                    var initialBlocks = BuildGuidedSpeechBlocksWithCropRects(
                        res.Lines, panel, crop.Width, crop.Height, Rotation, MangaMode);
                    _guidedSpeechQueue = await RefineSpeechBlocksAsync(_ocr, crop, initialBlocks, langTag, ct);
                }
                else
                {
                    _guidedSpeechQueue = [(OcrTextPostProcessor.CleanLine(res.Text), SKRect.Empty)];
                }

                if (IsGuidedPanelTextOpen && !ct.IsCancellationRequested)
                {
                    GuidedPanelOcrText = string.Join(
                        Environment.NewLine + Environment.NewLine,
                        _guidedSpeechQueue.Select(b => OcrTextPostProcessor.FormatScannedBubbleText(b.Text))
                            .Where(s => !string.IsNullOrWhiteSpace(s)));
                }

                bool shouldTranslate = (GuidedViewAutoTtsTranslate || (IsGuidedPanelTextOpen && ShowGuidedPanelTranslation))
                    && !ct.IsCancellationRequested
                    && _guidedSpeechQueue.Count > 0
                    && HasLocalTranslationModels
                    && _translationService is not null
                    && SelectedOcrTranslationTarget is not null;

                if (shouldTranslate)
                {
                    if (IsGuidedPanelTextOpen)
                        GuidedPanelTextStatus = _loc["translation.translating"];

                    var translatedQueue = new List<(string Text, SKRect PageRect)>(_guidedSpeechQueue.Count);
                    var translatedDisplay = new List<string>(_guidedSpeechQueue.Count);
                    foreach (var block in _guidedSpeechQueue)
                    {
                        ct.ThrowIfCancellationRequested();
                        string sourceText = OcrTextPostProcessor.FormatScannedBubbleText(block.Text);
                        if (string.IsNullOrWhiteSpace(sourceText))
                        {
                            translatedQueue.Add((block.Text, block.PageRect));
                            continue;
                        }

                        var req = new TranslationRequest(
                            Text: sourceText,
                            DirectModel: SelectedOcrTranslationTarget!.DirectModel,
                            BridgePair: SelectedOcrTranslationTarget.BridgePair,
                            NllbSourceCode: SelectedOcrTranslationTarget.IsNllb ? SelectedOcrNllbSource?.NllbCode : null,
                            NllbTargetCode: SelectedOcrTranslationTarget.IsNllb ? SelectedOcrNllbTarget?.NllbCode : null);

                        string translated = await _translationService!.TranslateAsync(req, progress: null, ct);
                        translatedQueue.Add((string.IsNullOrWhiteSpace(translated) ? block.Text : translated, block.PageRect));
                        if (!string.IsNullOrWhiteSpace(translated))
                            translatedDisplay.Add(translated);
                    }

                    if (!ct.IsCancellationRequested)
                    {
                        if (IsGuidedPanelTextOpen)
                            GuidedPanelTranslatedText = string.Join(Environment.NewLine + Environment.NewLine, translatedDisplay);

                        if (GuidedViewAutoTtsTranslate)
                        {
                            _guidedSpeechQueue = translatedQueue;
                        }
                    }
                }

                if (IsGuidedPanelTextOpen && !ct.IsCancellationRequested)
                    GuidedPanelTextStatus = "";

                if (!ct.IsCancellationRequested && _guidedSpeechQueue.Count > 0)
                    StartGuidedSpeechBlock(0);
            }
            else if (IsGuidedPanelTextOpen && !ct.IsCancellationRequested)
            {
                GuidedPanelTextStatus = _loc["ocr.noTextFound"];
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logService?.Warn("GuidedTts", $"Error en OCR/TTS guiado en '{ComicPath}'", ex);
            if (!ct.IsCancellationRequested && IsGuidedPanelTextOpen)
                GuidedPanelTextStatus = ex.Message;
        }
        finally
        {
            if (!ct.IsCancellationRequested && IsGuidedPanelTextOpen)
                IsGuidedPanelTextLoading = false;
        }
    }

    private static async Task<IReadOnlyList<(string Text, SKRect PageRect)>> RefineSpeechBlocksAsync(
        IOcrService ocr,
        SKBitmap panelCrop,
        IReadOnlyList<(string Text, SKRect PageRect, SKRect CropRect)> initialBlocks,
        string? langTag,
        CancellationToken ct)
    {
        if (initialBlocks.Count == 0) return [];

        var refined = new List<(string Text, SKRect PageRect)>(initialBlocks.Count);
        foreach (var block in initialBlocks)
        {
            ct.ThrowIfCancellationRequested();

            if (block.CropRect.IsEmpty || block.CropRect.Width < 12 || block.CropRect.Height < 10)
            {
                if (!string.IsNullOrWhiteSpace(block.Text))
                    refined.Add((block.Text, block.PageRect));
                continue;
            }

            string finalText = block.Text;
            using var cleanBubble = OcrTextPostProcessor.ExtractCleanBubbleBitmap(panelCrop, block.CropRect);
            if (cleanBubble is not null)
            {
                var secondPass = await ocr.RecognizeAsync(cleanBubble, langTag, ct);
                if (ct.IsCancellationRequested)
                    return [];

                if (secondPass.Success && !string.IsNullOrWhiteSpace(secondPass.Text))
                {
                    if (secondPass.Lines is { Count: > 0 })
                    {
                        var linesList = secondPass.Lines.Select(l => l.Text).ToList();
                        int minRecY = (int)Math.Floor(secondPass.Lines.Where(l => l.Rect is not null).Select(l => l.Rect!.Y).DefaultIfEmpty(0).Min());
                        int maxRecY = (int)Math.Ceiling(secondPass.Lines.Where(l => l.Rect is not null).Select(l => l.Rect!.Y + l.Rect!.Height).DefaultIfEmpty(cleanBubble.Height).Max());

                        using var topStrip = OcrTextPostProcessor.ExtractMissedInkStrip(cleanBubble, 0, minRecY - 2);
                        if (topStrip is not null)
                        {
                            var topRes = await ocr.RecognizeAsync(topStrip, langTag, ct);
                            if (ct.IsCancellationRequested) return [];
                            if (topRes.Success && !string.IsNullOrWhiteSpace(topRes.Text))
                            {
                                string topClean = OcrTextPostProcessor.CleanLine(topRes.Text);
                                if (!string.IsNullOrEmpty(topClean))
                                    linesList.Insert(0, topClean);
                            }
                        }

                        using var bottomStrip = OcrTextPostProcessor.ExtractMissedInkStrip(cleanBubble, maxRecY + 2, cleanBubble.Height);
                        if (bottomStrip is not null)
                        {
                            var botRes = await ocr.RecognizeAsync(bottomStrip, langTag, ct);
                            if (ct.IsCancellationRequested) return [];
                            if (botRes.Success && !string.IsNullOrWhiteSpace(botRes.Text))
                            {
                                string botClean = OcrTextPostProcessor.CleanLine(botRes.Text);
                                if (!string.IsNullOrEmpty(botClean))
                                    linesList.Add(botClean);
                            }
                        }

                        string pass2Text = OcrTextPostProcessor.JoinBlockLinesForSpeech(linesList);
                        if (!string.IsNullOrWhiteSpace(pass2Text))
                            finalText = pass2Text;
                    }
                    else
                    {
                        string pass2Text = OcrTextPostProcessor.CleanLine(secondPass.Text);
                        if (!string.IsNullOrWhiteSpace(pass2Text))
                            finalText = pass2Text;
                    }
                }
            }
            else
            {
                const int marginX = 16;
                int marginY = Math.Max(28, (int)Math.Ceiling(Math.Min(block.CropRect.Height, 120) * 0.35));
                int left = Math.Max(0, (int)Math.Floor(block.CropRect.Left) - marginX);
                int top = Math.Max(0, (int)Math.Floor(block.CropRect.Top) - marginY);
                int right = Math.Min(panelCrop.Width, (int)Math.Ceiling(block.CropRect.Right) + marginX);
                int bottom = Math.Min(panelCrop.Height, (int)Math.Ceiling(block.CropRect.Bottom) + marginY);
                int bw = right - left;
                int bh = bottom - top;

                if (bw >= 12 && bh >= 10)
                {
                    using var bubbleBmp = new SKBitmap(new SKImageInfo(bw, bh, SKColorType.Bgra8888, SKAlphaType.Premul));
                    using (var c = new SKCanvas(bubbleBmp))
                    {
                        c.Clear(SKColors.White);
                        using var img = SKImage.FromBitmap(panelCrop);
                        if (img is not null)
                            c.DrawImage(img, new SKRect(left, top, right, bottom), new SKRect(0, 0, bw, bh));
                        c.Flush();
                    }

                    var secondPass = await ocr.RecognizeAsync(bubbleBmp, langTag, ct);
                    if (ct.IsCancellationRequested)
                        return [];

                    if (secondPass.Success && !string.IsNullOrWhiteSpace(secondPass.Text))
                    {
                        string pass2Text = secondPass.Lines is { Count: > 0 }
                            ? OcrTextPostProcessor.JoinBlockLinesForSpeech(secondPass.Lines.Select(l => l.Text).ToList())
                            : OcrTextPostProcessor.CleanLine(secondPass.Text);
                        if (!string.IsNullOrWhiteSpace(pass2Text))
                            finalText = pass2Text;
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(finalText))
                refined.Add((finalText, block.PageRect));
        }

        return refined;
    }

    private void StartGuidedSpeechBlock(int blockIndex)
    {
        if (blockIndex < 0 || blockIndex >= _guidedSpeechQueue.Count) return;

        var (voiceId, audioId, rate, volume, pitch) = GetOriginalOcrTtsParams();

        _guidedSpeechQueueIndex = blockIndex;
        _guidedTtsActive = true;
        IsOcrTtsPlaying = true;
        var block = _guidedSpeechQueue[blockIndex];
        ActiveGuidedTextRects = !block.PageRect.IsEmpty ? [block.PageRect] : null;
        _ocrTts.Speak(PrepareTextForOcrTts(block.Text), voiceId, rate, volume, pitch, audioId);
    }

    private (string? VoiceId, string? AudioId, int Rate, int Volume, int Pitch) GetOriginalOcrTtsParams()
    {
        if (IsOcrTtsOriginalProfile)
        {
            string? uiVoice = OcrTtsVoiceIndex >= 0 && OcrTtsVoiceIndex < OcrTtsVoices.Count
                ? OcrTtsVoices[OcrTtsVoiceIndex].Id
                : null;
            string? uiAudio = OcrTtsAudioOutputIndex >= 0 && OcrTtsAudioOutputIndex < OcrTtsAudioOutputs.Count
                ? OcrTtsAudioOutputs[OcrTtsAudioOutputIndex].Id
                : null;
            return (uiVoice, uiAudio, OcrTtsRate, OcrTtsVolume, OcrTtsPitch);
        }

        string? voiceId = !string.IsNullOrWhiteSpace(_settings.OcrTtsVoiceName)
            ? (_ocrTtsAllVoices.FirstOrDefault(v => string.Equals(v.Id, _settings.OcrTtsVoiceName, StringComparison.OrdinalIgnoreCase))?.Id
               ?? _ocrTtsAllVoices.FirstOrDefault()?.Id)
            : _ocrTtsAllVoices.FirstOrDefault()?.Id;
        string? audioId = !string.IsNullOrWhiteSpace(_settings.OcrTtsAudioOutputId)
            ? (OcrTtsAudioOutputs.FirstOrDefault(a => string.Equals(a.Id, _settings.OcrTtsAudioOutputId, StringComparison.OrdinalIgnoreCase))?.Id
               ?? OcrTtsAudioOutputs.FirstOrDefault()?.Id)
            : OcrTtsAudioOutputs.FirstOrDefault()?.Id;
        return (voiceId, audioId, Math.Clamp(_settings.OcrTtsRate, -10, 10), Math.Clamp(_settings.OcrTtsVolume, 0, 100), Math.Clamp(_settings.OcrTtsPitch, -50, 50));
    }

    public string PrepareTextForOcrTts(string text)
    {
        string trimmed = text.Trim();
        return GuidedViewLowercaseTts ? trimmed.ToLower(CultureInfo.CurrentCulture) : trimmed;
    }

    public static IReadOnlyList<(string Text, SKRect PageRect)> BuildGuidedSpeechBlocks(
        IReadOnlyList<OcrTextLine> lines,
        SKRectI panel,
        int cropW,
        int cropH,
        int rotationDeg,
        bool mangaMode)
        => BuildGuidedSpeechBlocksWithCropRects(lines, panel, cropW, cropH, rotationDeg, mangaMode)
            .Select(b => (b.Text, b.PageRect))
            .ToList();

    public static IReadOnlyList<(string Text, SKRect PageRect, SKRect CropRect)> BuildGuidedSpeechBlocksWithCropRects(
        IReadOnlyList<OcrTextLine> lines,
        SKRectI panel,
        int cropW,
        int cropH,
        int rotationDeg,
        bool mangaMode)
    {
        if (lines.Count == 0) return [];

        int rot = ((rotationDeg % 360) + 360) % 360;
        float panelCx = panel.Left + panel.Width / 2f;
        float panelCy = panel.Top + panel.Height / 2f;
        float cropCx = cropW / 2f;
        float cropCy = cropH / 2f;

        var mappedLines = new List<(string Text, SKRect Rect, SKRect CropRect)>(lines.Count);
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text)) continue;
            if (line.Rect is null)
            {
                mappedLines.Add((line.Text.Trim(), SKRect.Empty, SKRect.Empty));
                continue;
            }

            var r = line.Rect;
            float dx = (float)(r.X + r.Width / 2.0) - cropCx;
            float dy = (float)(r.Y + r.Height / 2.0) - cropCy;
            float rw = (float)r.Width;
            float rh = (float)r.Height;

            switch (rot)
            {
                case 90:
                    (dx, dy) = (dy, -dx);
                    (rw, rh) = (rh, rw);
                    break;
                case 180:
                    (dx, dy) = (-dx, -dy);
                    break;
                case 270:
                    (dx, dy) = (-dy, dx);
                    (rw, rh) = (rh, rw);
                    break;
            }

            float cx = panelCx + dx;
            float cy = panelCy + dy;
            var pageRect = new SKRect(cx - rw / 2f, cy - rh / 2f, cx + rw / 2f, cy + rh / 2f);
            var cropRect = new SKRect((float)r.X, (float)r.Y, (float)(r.X + r.Width), (float)(r.Y + r.Height));
            mappedLines.Add((line.Text.Trim(), pageRect, cropRect));
        }

        if (mappedLines.Count == 0) return [];

        // Group nearby lines into speech-bubble blocks using upright crop coordinates
        var blocks = new List<(List<string> Texts, SKRect PageRect, SKRect CropRect)>();
        foreach (var item in mappedLines)
        {
            if (item.CropRect.IsEmpty)
            {
                blocks.Add(([item.Text], SKRect.Empty, SKRect.Empty));
                continue;
            }

            bool merged = false;
            for (int i = 0; i < blocks.Count; i++)
            {
                var b = blocks[i];
                if (b.CropRect.IsEmpty) continue;

                float maxLineH = Math.Max(b.CropRect.Height, item.CropRect.Height);
                float vGap = Math.Max(0, item.CropRect.Top - b.CropRect.Bottom);
                float hOverlap = Math.Min(b.CropRect.Right, item.CropRect.Right) - Math.Max(b.CropRect.Left, item.CropRect.Left);
                float minW = Math.Min(b.CropRect.Width, item.CropRect.Width);
                bool jumpedUp = (item.CropRect.Top + item.CropRect.Height * 0.5f) < b.CropRect.Top;

                if (!jumpedUp && vGap <= maxLineH * 0.9f && hOverlap >= -maxLineH * 0.6f && (hOverlap > 0 || minW < maxLineH * 2))
                {
                    b.Texts.Add(item.Text);
                    blocks[i] = (b.Texts, SKRect.Union(b.PageRect, item.Rect), SKRect.Union(b.CropRect, item.CropRect));
                    merged = true;
                    break;
                }
            }

            if (!merged)
                blocks.Add(([item.Text], item.Rect, item.CropRect));
        }

        // Order blocks in reading order (vertical bands; R->L in manga, L->R in comic)
        var byTop = blocks.OrderBy(b => b.CropRect.Top).ThenBy(b => b.CropRect.Left).ToList();
        var rows = new List<List<(List<string> Texts, SKRect PageRect, SKRect CropRect)>>();
        foreach (var b in byTop)
        {
            List<(List<string> Texts, SKRect PageRect, SKRect CropRect)>? targetRow = null;
            foreach (var row in rows)
            {
                float rowTop = row.Min(x => x.CropRect.Top);
                float rowBottom = row.Max(x => x.CropRect.Bottom);
                float overlap = Math.Min(rowBottom, b.CropRect.Bottom) - Math.Max(rowTop, b.CropRect.Top);
                float minH = Math.Min(rowBottom - rowTop, b.CropRect.Height);
                if (minH > 0 && overlap >= minH * 0.35f)
                {
                    targetRow = row;
                    break;
                }
            }
            if (targetRow is not null) targetRow.Add(b);
            else rows.Add([b]);
        }

        var ordered = new List<(string Text, SKRect PageRect, SKRect CropRect)>(blocks.Count);
        foreach (var row in rows)
        {
            var sortedRow = mangaMode
                ? row.OrderByDescending(b => b.CropRect.Right).ThenBy(b => b.CropRect.Top)
                : row.OrderBy(b => b.CropRect.Left).ThenBy(b => b.CropRect.Top);
            foreach (var b in sortedRow)
            {
                string blockText = OcrTextPostProcessor.JoinBlockLinesForSpeech(b.Texts);
                if (!string.IsNullOrWhiteSpace(blockText))
                    ordered.Add((blockText, b.PageRect, b.CropRect));
            }
        }

        return ordered;
    }

    public static IReadOnlyList<SKRect> MapCropRegionsToPage(
        IReadOnlyList<OcrTextRegion> regions,
        SKRectI panel,
        int cropW,
        int cropH,
        int rotationDeg)
    {
        if (regions.Count == 0) return [];

        int rot = ((rotationDeg % 360) + 360) % 360;
        float panelCx = panel.Left + panel.Width / 2f;
        float panelCy = panel.Top + panel.Height / 2f;
        float cropCx = cropW / 2f;
        float cropCy = cropH / 2f;

        var mapped = new List<SKRect>(regions.Count);
        foreach (var r in regions)
        {
            float dx = (float)(r.X + r.Width / 2.0) - cropCx;
            float dy = (float)(r.Y + r.Height / 2.0) - cropCy;
            float rw = (float)r.Width;
            float rh = (float)r.Height;

            // Inverse rotation from upright crop back to page bitmap coordinates
            switch (rot)
            {
                case 90:
                    (dx, dy) = (dy, -dx);
                    (rw, rh) = (rh, rw);
                    break;
                case 180:
                    (dx, dy) = (-dx, -dy);
                    break;
                case 270:
                    (dx, dy) = (-dy, dx);
                    (rw, rh) = (rh, rw);
                    break;
            }

            float cx = panelCx + dx;
            float cy = panelCy + dy;
            mapped.Add(new SKRect(cx - rw / 2f, cy - rh / 2f, cx + rw / 2f, cy + rh / 2f));
        }

        // Merge nearby lines belonging to the same speech bubble
        return MergeNearbyTextRects(mapped);
    }

    private static List<SKRect> MergeNearbyTextRects(List<SKRect> rects)
    {
        if (rects.Count <= 1) return rects;
        var sorted = rects.OrderBy(r => r.Top).ThenBy(r => r.Left).ToList();
        var merged = new List<SKRect>();

        foreach (var r in sorted)
        {
            bool combined = false;
            for (int i = 0; i < merged.Count; i++)
            {
                var m = merged[i];
                float maxLineH = Math.Max(m.Height, r.Height);
                float vGap = Math.Max(0, r.Top - m.Bottom);
                float hOverlap = Math.Min(m.Right, r.Right) - Math.Max(m.Left, r.Left);
                float minW = Math.Min(m.Width, r.Width);
                if (vGap <= maxLineH * 0.9f && hOverlap >= -maxLineH * 0.6f && (hOverlap > 0 || minW < maxLineH * 2))
                {
                    merged[i] = SKRect.Union(m, r);
                    combined = true;
                    break;
                }
            }
            if (!combined)
                merged.Add(r);
        }

        return merged;
    }

    partial void OnIsOcrSelectionActiveChanged(bool value)
    {
        if (value)
            MagnifierActive = false;
    }

    partial void OnOcrKeepSelectionModeChanged(bool value) => SaveOcrSettings();

    partial void OnOcrResultTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasOcrText));
        OnPropertyChanged(nameof(CanManualTranslateOcr));
    }

    public void RefreshOcrEngineOptions()
    {
        RefreshLocalTranslationModels();
        bool prevSuppress = _suppressOcrSave;
        _suppressOcrSave = true;
        try
        {
            OcrEngines.Clear();
            if (_ocr is HybridOcrService hybrid)
            {
                hybrid.ActiveEngine = _settings.OcrEngine;
                foreach (var eng in hybrid.GetAvailableEngines(_loc["ocr.engineWindows"], _loc["ocr.engineOnnx"]))
                    OcrEngines.Add(eng);

                int engIdx = OcrEngines.ToList().FindIndex(e =>
                    string.Equals(e.Id, hybrid.ActiveEngine, StringComparison.OrdinalIgnoreCase));
                SelectedOcrEngineIndex = engIdx >= 0 ? engIdx : 0;
            }
            else if (_ocr.IsSupported)
            {
                OcrEngines.Add(new OcrEngineOption(OcrServiceFactory.EngineWindows, _loc["ocr.engineWindows"]));
                SelectedOcrEngineIndex = 0;
            }

            OnPropertyChanged(nameof(HasOcrEngineChoice));
            OnPropertyChanged(nameof(IsOcrSupported));
            LoadOcrLanguages();
        }
        finally
        {
            _suppressOcrSave = prevSuppress;
        }
    }

    private void LoadOcrLanguages()
    {
        OcrLanguages.Clear();
        if (_ocr.IsSupported)
        {
            foreach (var lang in _ocr.GetAvailableLanguages(_loc["ocr.systemLanguage"]))
                OcrLanguages.Add(lang);
        }
        if (OcrLanguages.Count == 0)
            OcrLanguages.Add(new OcrLanguageOption(OcrLanguageOption.SystemLanguageTag, _loc["ocr.systemLanguage"]));

        int langIdx = OcrLanguages.ToList().FindIndex(l =>
            string.Equals(l.Tag, _settings.OcrLanguageTag, StringComparison.OrdinalIgnoreCase));
        SelectedOcrLanguageIndex = langIdx >= 0 ? langIdx : 0;
    }

    partial void OnSelectedOcrEngineIndexChanged(int value)
    {
        if (_suppressOcrSave || value < 0 || value >= OcrEngines.Count) return;

        var chosen = OcrEngines[value];
        _settings.OcrEngine = chosen.Id;
        if (_ocr is HybridOcrService hybrid)
            hybrid.ActiveEngine = chosen.Id;

        bool prevSuppress = _suppressOcrSave;
        _suppressOcrSave = true;
        LoadOcrLanguages();
        _suppressOcrSave = prevSuppress;

        _settingsRepo?.Set(nameof(AppSettings.OcrEngine), chosen.Id);
        if (IsOcrResultOpen && _lastOcrCrop is not null)
            _ = RunOcrOnCurrentCropAsync();
    }

    partial void OnSelectedOcrLanguageIndexChanged(int value)
    {
        SaveOcrSettings();
        if (IsOcrResultOpen && _lastOcrCrop is not null && !_suppressOcrSave)
            _ = RunOcrOnCurrentCropAsync();
    }

    partial void OnOcrTtsLanguageFilterIndexChanged(int value)
    {
        if (value < 0 || value >= OcrTtsLanguages.Count) return;
        string? currentId = OcrTtsVoiceIndex >= 0 && OcrTtsVoiceIndex < OcrTtsVoices.Count
            ? OcrTtsVoices[OcrTtsVoiceIndex].Id
            : (IsOcrTtsTranslatedProfile ? _settings.OcrTranslatedTtsVoiceName : _settings.OcrTtsVoiceName);
        RebuildFilteredOcrTtsVoices(currentId);
        SaveOcrSettings();
    }

    partial void OnOcrTtsVoiceIndexChanged(int value)
    {
        UpdateOcrTtsPitchSupport();
        SaveOcrSettings();
    }

    partial void OnOcrTtsAudioOutputIndexChanged(int value) => SaveOcrSettings();
    partial void OnOcrTtsRateChanged(int value) => SaveOcrSettings();
    partial void OnOcrTtsVolumeChanged(int value) => SaveOcrSettings();
    partial void OnOcrTtsPitchChanged(int value) => SaveOcrSettings();

    [RelayCommand]
    public void ToggleOcrSelection()
    {
        if (!_ocr.IsSupported)
        {
            IsOcrSelectionActive = false;
            IsOcrConfigOnlyMode = false;
            OcrResultText = "";
            OcrStatusMessage = _loc["ocr.unsupported"];
            IsOcrResultOpen = true;
            return;
        }
        IsOcrSelectionActive = !IsOcrSelectionActive;
    }

    [RelayCommand]
    public void CancelOcrSelection()
    {
        IsOcrSelectionActive = false;
    }

    public void ReportOcrError(Exception ex)
    {
        _logService?.Warn("OCR", $"Error procesando recorte OCR en '{ComicPath}'", ex);
        OcrStatusMessage = ex.Message;
        ShowHud(ex.Message, force: true);
    }

    public async Task ProcessOcrCropAsync(SKBitmap crop)
    {
        CancelAndDispose(ref _ocrCts);
        CancelAndDispose(ref _ocrTranslateCts);
        CancelAndDispose(ref _guidedPanelTextCts);

        SKBitmap? oldCrop;
        lock (_ocrCropLock)
        {
            oldCrop = _lastOcrCrop;
            _lastOcrCrop = crop;
        }
        oldCrop?.Dispose();

        IsOcrConfigOnlyMode = false;

        if (!OcrKeepSelectionMode)
            IsOcrSelectionActive = false;

        StopOcrTts();
        IsOcrResultOpen = true;
        await RunOcrOnCurrentCropAsync();
    }

    public async Task RunOcrOnCurrentCropAsync()
    {
        if (!_ocr.IsSupported)
        {
            OcrResultText = "";
            OcrStatusMessage = _loc["ocr.unsupported"];
            return;
        }

        SKBitmap? workCrop;
        lock (_ocrCropLock)
        {
            workCrop = _lastOcrCrop?.Copy();
        }
        if (workCrop is null) return;
        using var cropOwner = workCrop;

        CancelAndDispose(ref _ocrCts);
        CancelAndDispose(ref _ocrTranslateCts);
        CancelAndDispose(ref _guidedPanelTextCts);
        _ocrCts = new CancellationTokenSource();
        var ct = _ocrCts.Token;

        string? langTag = SelectedOcrLanguageIndex >= 0 && SelectedOcrLanguageIndex < OcrLanguages.Count
            ? OcrLanguages[SelectedOcrLanguageIndex].Tag
            : null;

        IsOcrScanning = true;
        OcrStatusMessage = _loc["ocr.scanning"];
        OcrResultText = "";
        OcrTranslatedText = "";
        OcrTranslationStatus = "";

        try
        {
            var res = await _ocr.RecognizeAsync(workCrop, langTag, ct);
            if (ct.IsCancellationRequested) return;

            if (res.Success && !string.IsNullOrWhiteSpace(res.Text))
            {
                OcrResultText = OcrTextPostProcessor.FormatScannedBubbleText(res.Text);
                OcrStatusMessage = "";
                if (ShowOcrLocalTranslation)
                    _ = RunOcrLocalTranslationAsync();
            }
            else
            {
                OcrResultText = "";
                OcrStatusMessage = string.IsNullOrWhiteSpace(res.ErrorMessage)
                    ? _loc["ocr.noTextFound"]
                    : res.ErrorMessage!;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logService?.Warn("OCR", $"Error ejecutando OCR en '{ComicPath}'", ex);
            if (!ct.IsCancellationRequested)
                OcrStatusMessage = ex.Message;
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                IsOcrScanning = false;
        }
    }

    partial void OnOcrLocalTranslateEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowOcrLocalTranslation));
        OnPropertyChanged(nameof(IsOcrTranslationNllbSelected));
        OnPropertyChanged(nameof(ShowOcrTranslatedTtsButton));
        OnPropertyChanged(nameof(CanManualTranslateOcr));
        OnPropertyChanged(nameof(ShowGuidedPanelTranslation));
        SaveOcrSettings();
        if (_suppressOcrSave) return;

        if (value)
        {
            _ = RestartAndTranslateOcrAsync();
            if (IsGuidedViewActive && IsGuidedPanelTextOpen && ActiveGuidedPanelRect is SKRectI p)
                _ = RefreshGuidedPanelTextAsync(p);
        }
        else
        {
            CancelAndDispose(ref _ocrTranslateCts);
            if (OcrTtsProfileIndex != 0)
                OcrTtsProfileIndex = 0;
            OcrTranslationStatus = "";
            IsOcrTranslating = false;
            OnPropertyChanged(nameof(CanManualTranslateOcr));
            if (IsGuidedPanelTextOpen)
                GuidedPanelTranslatedText = "";
        }
    }

    partial void OnSelectedOcrTranslationTargetChanged(TranslationTargetOption? value)
    {
        OnPropertyChanged(nameof(IsOcrTranslationNllbSelected));
        SaveOcrSettings();
        if (_suppressOcrSave) return;

        _ = RestartAndTranslateOcrAsync();
        if (IsGuidedViewActive && IsGuidedPanelTextOpen && ShowGuidedPanelTranslation && ActiveGuidedPanelRect is SKRectI p)
            _ = RefreshGuidedPanelTextAsync(p);
    }

    [RelayCommand]
    public async Task TranslateOcrTextNowAsync()
    {
        await RunOcrLocalTranslationAsync();
    }

    private async Task RestartAndTranslateOcrAsync()
    {
        CancelAndDispose(ref _ocrTranslateCts);
        if (_translationService is not null)
        {
            IsOcrTranslating = true;
            OnPropertyChanged(nameof(CanManualTranslateOcr));
            OcrTranslationStatus = _loc["translation.translating"];
            try
            {
                await Task.Run(() => _translationService.UnloadCurrentModel());
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _logService?.Warn("Translation", $"Error reiniciando el modelo de traducción en '{ComicPath}'", ex);
                OcrTranslationStatus = _loc.Translate("translation.error", ("msg", ex.Message));
                IsOcrTranslating = false;
                OnPropertyChanged(nameof(CanManualTranslateOcr));
                return;
            }
            finally
            {
                if (!ShowOcrLocalTranslation || !HasOcrText)
                {
                    IsOcrTranslating = false;
                    OnPropertyChanged(nameof(CanManualTranslateOcr));
                    OcrTranslationStatus = "";
                }
            }
        }

        if (ShowOcrLocalTranslation && HasOcrText)
            await RunOcrLocalTranslationAsync();
    }

    partial void OnSelectedOcrNllbSourceChanged(NllbLanguageOption? value)
    {
        SaveOcrSettings();
        if (IsOcrTranslationNllbSelected && HasOcrText && !_suppressOcrSave)
            _ = RunOcrLocalTranslationAsync();
    }

    partial void OnSelectedOcrNllbTargetChanged(NllbLanguageOption? value)
    {
        SaveOcrSettings();
        if (IsOcrTranslationNllbSelected && HasOcrText && !_suppressOcrSave)
            _ = RunOcrLocalTranslationAsync();
    }

    partial void OnOcrTranslatedTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasOcrTranslatedText));
    }

    [RelayCommand]
    private void SwapOcrNllbLanguages()
    {
        var tmp = SelectedOcrNllbSource;
        SelectedOcrNllbSource = SelectedOcrNllbTarget;
        SelectedOcrNllbTarget = tmp;
    }

    private async Task RunOcrLocalTranslationAsync()
    {
        if (_translationService is null || SelectedOcrTranslationTarget is null || string.IsNullOrWhiteSpace(OcrResultText))
            return;

        CancelAndDispose(ref _ocrTranslateCts);
        _ocrTranslateCts = new CancellationTokenSource();
        var ct = _ocrTranslateCts.Token;

        IsOcrTranslating = true;
        OnPropertyChanged(nameof(CanManualTranslateOcr));
        OcrTranslationStatus = _loc["translation.translating"];

        try
        {
            var req = new TranslationRequest(
                Text: OcrResultText.Trim(),
                DirectModel: SelectedOcrTranslationTarget.DirectModel,
                BridgePair: SelectedOcrTranslationTarget.BridgePair,
                NllbSourceCode: SelectedOcrTranslationTarget.IsNllb ? SelectedOcrNllbSource?.NllbCode : null,
                NllbTargetCode: SelectedOcrTranslationTarget.IsNllb ? SelectedOcrNllbTarget?.NllbCode : null);

            var progress = new Progress<TranslationProgress>(p =>
            {
                if (!ct.IsCancellationRequested && !string.IsNullOrEmpty(p.PartialText))
                    Dispatcher.UIThread.Post(() => OcrTranslatedText = p.PartialText);
            });

            string translated = await _translationService.TranslateAsync(req, progress, ct);
            if (!ct.IsCancellationRequested)
            {
                OcrTranslatedText = translated;
                OcrTranslationStatus = "";
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logService?.Warn("Translation", $"Error traduciendo texto OCR en '{ComicPath}'", ex);
            if (!ct.IsCancellationRequested)
                OcrTranslationStatus = _loc.Translate("translation.error", ("msg", ex.Message));
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                IsOcrTranslating = false;
                OnPropertyChanged(nameof(CanManualTranslateOcr));
            }
        }
    }

    [RelayCommand]
    public void CloseOcrResult()
    {
        CancelAndDispose(ref _ocrCts);
        CancelAndDispose(ref _ocrTranslateCts);
        StopOcrTts();
        IsOcrTtsConfigOpen = false;
        IsOcrResultOpen = false;
    }

    [RelayCommand]
    public void ToggleOcrTtsConfig()
    {
        if (!IsOcrTtsConfigOpen)
            RefreshLocalTranslationModels();
        IsOcrTtsConfigOpen = !IsOcrTtsConfigOpen;
    }

    [RelayCommand]
    public void RefreshOcrTtsVoices()
    {
        _ocrTts.RefreshVoices();
        string? currentId = OcrTtsVoiceIndex >= 0 && OcrTtsVoiceIndex < OcrTtsVoices.Count
            ? OcrTtsVoices[OcrTtsVoiceIndex].Id
            : (IsOcrTtsTranslatedProfile ? _settings.OcrTranslatedTtsVoiceName : _settings.OcrTtsVoiceName);
        _ocrTtsAllVoices.Clear();
        if (_ocrTts.IsSupported)
            _ocrTtsAllVoices.AddRange(_ocrTts.GetVoices());
        RebuildOcrTtsLanguages();
        RebuildFilteredOcrTtsVoices(currentId);
    }

    [RelayCommand]
    public void ResetOcrTtsParam(string? param)
    {
        switch (param)
        {
            case "Rate": OcrTtsRate = 0; break;
            case "Volume": OcrTtsVolume = 100; break;
            case "Pitch": OcrTtsPitch = 0; break;
        }
    }

    [RelayCommand]
    public void ToggleOcrTtsPlay()
    {
        if (IsOcrTtsPlaying)
        {
            StopOcrTts();
            return;
        }
        if (IsOcrTranslatedTtsPlaying)
            StopOcrTts();

        if (!_ocrTts.IsSupported || string.IsNullOrWhiteSpace(OcrResultText))
            return;

        var (voiceId, audioId, rate, volume, pitch) = GetOriginalOcrTtsParams();

        IsOcrTtsPlaying = true;
        _ocrTts.Speak(OcrResultText.Trim(), voiceId, rate, volume, pitch, audioId);
    }

    [RelayCommand]
    public void ToggleOcrTranslatedTtsPlay()
    {
        if (IsOcrTranslatedTtsPlaying)
        {
            StopOcrTts();
            return;
        }
        if (IsOcrTtsPlaying)
            StopOcrTts();

        if (!_ocrTts.IsSupported || string.IsNullOrWhiteSpace(OcrTranslatedText))
            return;

        var (voiceId, audioId, rate, volume, pitch) = GetTranslatedOcrTtsParams();

        IsOcrTranslatedTtsPlaying = true;
        _ocrTts.Speak(OcrTranslatedText.Trim(), voiceId, rate, volume, pitch, audioId);
    }

    private (string? VoiceId, string? AudioId, int Rate, int Volume, int Pitch) GetTranslatedOcrTtsParams()
    {
        if (IsOcrTtsTranslatedProfile)
        {
            string? uiVoice = OcrTtsVoiceIndex >= 0 && OcrTtsVoiceIndex < OcrTtsVoices.Count
                ? OcrTtsVoices[OcrTtsVoiceIndex].Id
                : null;
            string? uiAudio = OcrTtsAudioOutputIndex >= 0 && OcrTtsAudioOutputIndex < OcrTtsAudioOutputs.Count
                ? OcrTtsAudioOutputs[OcrTtsAudioOutputIndex].Id
                : null;
            return (uiVoice, uiAudio, OcrTtsRate, OcrTtsVolume, OcrTtsPitch);
        }

        string? voiceId = !string.IsNullOrWhiteSpace(_settings.OcrTranslatedTtsVoiceName)
            ? (_ocrTtsAllVoices.FirstOrDefault(v => string.Equals(v.Id, _settings.OcrTranslatedTtsVoiceName, StringComparison.OrdinalIgnoreCase))?.Id
               ?? _ocrTtsAllVoices.FirstOrDefault()?.Id)
            : _ocrTtsAllVoices.FirstOrDefault()?.Id;
        string? rawAudio = string.IsNullOrWhiteSpace(_settings.OcrTranslatedTtsAudioOutputId)
            ? _settings.OcrTtsAudioOutputId
            : _settings.OcrTranslatedTtsAudioOutputId;
        string? audioId = !string.IsNullOrWhiteSpace(rawAudio)
            ? (OcrTtsAudioOutputs.FirstOrDefault(a => string.Equals(a.Id, rawAudio, StringComparison.OrdinalIgnoreCase))?.Id
               ?? OcrTtsAudioOutputs.FirstOrDefault()?.Id)
            : OcrTtsAudioOutputs.FirstOrDefault()?.Id;
        return (voiceId, audioId, Math.Clamp(_settings.OcrTranslatedTtsRate, -10, 10), Math.Clamp(_settings.OcrTranslatedTtsVolume, 0, 100), Math.Clamp(_settings.OcrTranslatedTtsPitch, -50, 50));
    }

    public void StopOcrTts()
    {
        _ocrTts.Stop();
        IsOcrTtsPlaying = false;
        IsOcrTranslatedTtsPlaying = false;
    }

    private void OnOcrTtsSpeakCompleted(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(async () =>
        {
            if (_disposed) return;
            try
            {
                IsOcrTtsPlaying = false;
                IsOcrTranslatedTtsPlaying = false;
                if (_guidedTtsActive)
                {
                    if (IsGuidedViewActive && GuidedViewAutoTts &&
                        _guidedSpeechQueueIndex + 1 < _guidedSpeechQueue.Count && !_disposed)
                    {
                        var blockCt = _guidedAutoTtsCts?.Token ?? CancellationToken.None;
                        int nextIndex = _guidedSpeechQueueIndex + 1;
                        try
                        {
                            await Task.Delay(GuidedViewTtsBlockDelayMs, blockCt);
                        }
                        catch (OperationCanceledException) { return; }
                        if (!blockCt.IsCancellationRequested && _guidedTtsActive && IsGuidedViewActive &&
                            GuidedViewAutoTts && nextIndex < _guidedSpeechQueue.Count && !_disposed)
                            StartGuidedSpeechBlock(nextIndex);
                        return;
                    }

                    _guidedTtsActive = false;
                    _guidedSpeechQueue = [];
                    _guidedSpeechQueueIndex = 0;
                    ActiveGuidedTextRects = null;
                    if (IsGuidedViewActive && GuidedViewAutoTts && GuidedViewAutoAdvance && !_disposed)
                    {
                        var ct = _guidedAutoTtsCts?.Token ?? CancellationToken.None;
                        try
                        {
                            await Task.Delay(GuidedViewAdvanceDelayMs, ct);
                            if (!ct.IsCancellationRequested && IsGuidedViewActive && GuidedViewAutoTts && GuidedViewAutoAdvance)
                                NextPanel();
                        }
                        catch (OperationCanceledException) { }
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException) when (_disposed)
            {
            }
            catch (Exception ex)
            {
                _logService?.Warn("OcrTts", "Error in OnOcrTtsSpeakCompleted", ex);
                _guidedTtsActive = false;
                _guidedSpeechQueue = [];
                _guidedSpeechQueueIndex = 0;
                ActiveGuidedTextRects = null;
                IsOcrTtsPlaying = false;
                IsOcrTranslatedTtsPlaying = false;
            }
        });
    }

    public void OpenOcrTranslation(string provider)
    {
        if (string.IsNullOrWhiteSpace(OcrResultText)) return;
        string url = Views.EpubReaderView.BuildTranslationUrl(provider, OcrResultText, _loc.CurrentLanguage);
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logService?.Warn("Translation", $"Error abriendo proveedor de traducción '{provider}'", ex);
        }
    }

    public Task<SharedBitmap?> GetWebtoonPageBitmapAsync(int pageIndex)
        => _cache.GetPageBitmapAsync(pageIndex, AutoLevels && !IsPreviewOriginal, AutoCrop && !IsPreviewOriginal);

    public async Task<SKBitmap?> GetCurrentPageBitmapForActionAsync(bool withFilters)
    {
        if (_disposed || TotalPages == 0 || CurrentIndex < 0 || CurrentIndex >= TotalPages)
            return null;

        if (!withFilters)
            return await _source.DecodePageAsync(CurrentIndex);

        SharedBitmap? heldRef = LeftBitmap is { } lb && lb.TryAddRef() ? lb : null;
        SKBitmap? decoded = null;
        try
        {
            SKBitmap? src = heldRef?.Bitmap;
            if (src is null || src.IsNull || src.Handle == IntPtr.Zero)
            {
                decoded = await _source.DecodePageAsync(CurrentIndex).ConfigureAwait(false);
                src = decoded;
            }
            if (src is null || src.IsNull || src.Handle == IntPtr.Zero)
                return null;

            var capturedSrc = src;
            return await Task.Run(() =>
                CropPanelBitmapWithEffects(capturedSrc, new SKRectI(0, 0, capturedSrc.Width, capturedSrc.Height)))
                .ConfigureAwait(false);
        }
        finally
        {
            decoded?.Dispose();
            heldRef?.Release();
        }
    }

    private void ScheduleSaveProgress()
    {
        CancelAndDispose(ref _saveDebounceCts);
        _saveDebounceCts = new CancellationTokenSource();
        var ct = _saveDebounceCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(500, ct).ConfigureAwait(false);
                SaveProgressNow();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logService?.Warn("ComicProgress", $"Error guardando progreso de '{ComicPath}'", ex);
            }
        }, ct);
    }

    private void SaveImageSettingsToLibrary(ComicImageSettings? settings, bool immediate = false)
    {
        if (IsNotInLibrary) return;

        if (immediate)
        {
            CancelAndDispose(ref _effectsSaveDebounceCts);
            lock (_pendingImageSettingsLock)
            {
                _hasPendingImageSettingsSave = false;
                _pendingImageSettings = null;
            }
            _libraryRepo.SaveImageSettings(ComicPath, settings);
            return;
        }

        var snapshot = settings?.Clone();
        lock (_pendingImageSettingsLock)
        {
            _hasPendingImageSettingsSave = true;
            _pendingImageSettings = snapshot;
        }

        CancelAndDispose(ref _effectsSaveDebounceCts);
        var cts = new CancellationTokenSource();
        _effectsSaveDebounceCts = cts;
        var ct = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(400, ct).ConfigureAwait(false);
                FlushPendingImageSettingsSave();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logService?.Warn("ComicSettings", $"Error guardando ajustes de imagen en '{ComicPath}'", ex);
            }
        }, ct);
    }

    internal void FlushPendingImageSettingsSave()
    {
        ComicImageSettings? toSave;
        lock (_pendingImageSettingsLock)
        {
            if (!_hasPendingImageSettingsSave) return;
            toSave = _pendingImageSettings;
            _hasPendingImageSettingsSave = false;
            _pendingImageSettings = null;
        }

        if (!IsNotInLibrary)
            _libraryRepo.SaveImageSettings(ComicPath, toSave);
    }

    [RelayCommand]
    private void AddToLibrary()
    {
        if (!IsNotInLibrary || IsFromClipboard) return;
        _libraryRepo.TouchOpened(ComicPath, TotalPages, ComicImage, _source.Metadata);
        _libraryRepo.UpdateProgress(ComicPath, CurrentIndex, TotalPages);
        IsNotInLibrary = false;
        if (ComicImage is not null)
            SaveImageSettingsToLibrary(ComicImage, immediate: true);
        AddedToLibrary?.Invoke();
        _ = EnsureCoverIfMissingAsync();
        ShowHud(_loc["library.addedToLibrary"], force: true);
    }

    public void SaveProgressNow()
    {
        if (_disposed || TotalPages == 0) return;
        if (!IsNotInLibrary)
            _libraryRepo.UpdateProgress(ComicPath, CurrentIndex, TotalPages);
        FlushPendingImageSettingsSave();
        FlushPendingOcrSettingsSave();
        _onSessionChanged();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _lifetimeCts.Cancel(); } catch (ObjectDisposedException) { }
        CancelAndDispose(ref _renderCts);
        CancelAndDispose(ref _saveDebounceCts);
        CancelAndDispose(ref _effectsSaveDebounceCts);
        FlushPendingImageSettingsSave();
        CancelAndDispose(ref _ocrSettingsSaveDebounceCts);
        FlushPendingOcrSettingsSave();
        CancelAndDispose(ref _hudCts);
        CancelAndDispose(ref _ocrCts);
        CancelAndDispose(ref _ocrTranslateCts);
        CancelAndDispose(ref _guidedPanelTextCts);
        CancelAndDispose(ref _panelDetectCts);
        CancelAndDispose(ref _guidedAutoTtsCts);

        SKBitmap? oldCrop;
        lock (_ocrCropLock)
        {
            oldCrop = _lastOcrCrop;
            _lastOcrCrop = null;
        }
        oldCrop?.Dispose();

        _ocrTts.SpeakCompleted -= OnOcrTtsSpeakCompleted;
        _ocrTts.Stop();
        _ocrTts.Dispose();
        if (_ownsOcrService)
            (_ocr as IDisposable)?.Dispose();

        LeftBitmap = null;
        RightBitmap = null;
        var oldThumbs = Thumbnails.ToList();
        Thumbnails.Clear();
        foreach (var thumb in oldThumbs)
            thumb.Dispose();

        foreach (var page in WebtoonPages)
            page.Dispose();
        WebtoonPages.Clear();
        _cache.Dispose();
        _source.Dispose();
        _thumbLoadGate.Dispose();
        _lifetimeCts.Dispose();
    }
}
