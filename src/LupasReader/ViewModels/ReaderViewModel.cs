using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Sources;
using SkiaSharp;

namespace LupasReader.ViewModels;

public sealed partial class ThumbnailItemViewModel : ViewModelBase
{
    private readonly IComicSource _source;
    private readonly ImageProcessingService _imgProc;
    private readonly ThumbnailCacheRepository _thumbCache;
    private readonly AppSettings _settings;
    private readonly int _totalPages;
    private readonly SemaphoreSlim _gate;
    private readonly Action<bool> _onLoadingChanged;
    private bool _loading;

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
        Action<bool> onLoadingChanged)
    {
        Index = index;
        _source = source;
        _imgProc = imgProc;
        _thumbCache = thumbCache;
        _settings = settings;
        _totalPages = totalPages;
        _gate = gate;
        _onLoadingChanged = onLoadingChanged;
    }

    public void EnsureLoaded()
    {
        if (ThumbnailBitmap is not null || _loading) return;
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
                        Dispatcher.UIThread.Post(() => ThumbnailBitmap = cachedBmp);
                        return;
                    }
                }

                await _gate.WaitAsync().ConfigureAwait(false);
                acquired = true;
                using var bmp = await _source.DecodePageAsync(Index).ConfigureAwait(false);
                if (bmp is null)
                {
                    Dispatcher.UIThread.Post(() => IsCorrupt = true);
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
                Dispatcher.UIThread.Post(() => ThumbnailBitmap = avBmp);
            }
            catch
            {
                Dispatcher.UIThread.Post(() => IsCorrupt = true);
            }
            finally
            {
                if (acquired) _gate.Release();
                _loading = false;
                _onLoadingChanged(false);
            }
        });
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

public sealed partial class WebtoonPageViewModel : ViewModelBase
{
    private readonly PageCacheManager _cache;
    private readonly ComicImageSettings _filters;
    private bool _loading;

    public int Index { get; }

    [ObservableProperty] private Bitmap? _pageBitmap;

    public WebtoonPageViewModel(int index, PageCacheManager cache, ComicImageSettings filters)
    {
        Index = index;
        _cache = cache;
        _filters = filters;
    }

    public void EnsureLoaded()
    {
        if (PageBitmap is not null || _loading) return;
        _loading = true;

        _ = Task.Run(async () =>
        {
            SharedBitmap? shared = null;
            try
            {
                shared = await _cache.GetPageBitmapAsync(Index, _filters.AutoLevels, _filters.AutoCrop).ConfigureAwait(false);
                var skBmp = shared?.Bitmap;
                if (skBmp is null) return;
                using var img = SKImage.FromBitmap(skBmp);
                using var data = img.Encode(SKEncodedImageFormat.Png, 100);
                using var ms = new MemoryStream(data.ToArray());
                var avBmp = new Bitmap(ms);
                Dispatcher.UIThread.Post(() => PageBitmap = avBmp);
            }
            catch { }
            finally
            {
                shared?.Release();
                _loading = false;
            }
        });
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
    private readonly EbookAnnotationRepository? _annotationRepo;
    private readonly SettingsRepository? _settingsRepo;
    public ComicEffectsViewModel Effects { get; }

    private CancellationTokenSource? _renderCts;
    private CancellationTokenSource? _saveDebounceCts;
    private CancellationTokenSource? _hudCts;
    private readonly SemaphoreSlim _thumbLoadGate = new(3, 3);
    private int _activeThumbLoads;
    private bool _disposed;

    public IComicSource Source => _source;
    public LocalizationService Loc => _loc;
    public string ComicPath => _source.FilePath;
    public string ComicTitle { get; }
    public ComicImageSettings ComicImage { get; private set; }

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
    private double _savedWebtoonZoom = 1.0;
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

    public ObservableCollection<ThumbnailItemViewModel> Thumbnails { get; } = [];
    public ObservableCollection<ChapterItemViewModel> Chapters { get; } = [];
    public ObservableCollection<WebtoonPageViewModel> WebtoonPages { get; } = [];
    public ObservableCollection<ComicBookmarkEntry> Bookmarks { get; } = [];

    public event Action? ExportRequested;
    public event Action? SettingsRequested;
    public event Action? HelpRequested;
    public event Action? FullscreenRequested;
    public event Action? ThumbSettingsChanged;
    public event Action<int>? BoundaryReached;
    public event Action<int>? WebtoonPageJumpRequested;
    public event Action? CoverUpdated;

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
        EffectPresetRepository? presetRepo = null)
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

        Effects = new ComicEffectsViewModel(presetRepo, settings, loc, showReaderBg: true);
        Effects.SettingsChanged += (s, reRender) =>
        {
            _libraryRepo.SaveImageSettings(ComicPath, s);
            ApplyUpdatedComicImageSettings(s, reRender);
        };
        Effects.ResetToDefaultsRequested += ResetComicEffects;
        Effects.CloseRequested += CloseEffects;

        _cache = new PageCacheManager(source, imgProc);
        ComicTitle = Directory.Exists(source.FilePath)
            ? Path.GetFileName(source.FilePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            : Path.GetFileNameWithoutExtension(source.FilePath);
        ComicImage = comicImage;
        TotalPages = source.Pages.Count;
        CurrentIndex = TotalPages > 0 ? Math.Clamp(initialPage, 0, TotalPages - 1) : 0;

        SyncFromSettings();
        BuildChaptersAndThumbnails();
        LoadBookmarks();
    }

    public void SyncFromSettings()
    {
        ViewMode = _settings.ViewMode;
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
        Rotation = ComicImage.PageRotations is not null && ComicImage.PageRotations.TryGetValue(CurrentIndex, out int pageRot)
            ? pageRot
            : ComicImage.Rotation;
        SyncEffectsBackgroundFields();
        _suppressEffectsSync = false;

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
            _libraryRepo.SaveImageSettings(ComicPath, ComicImage);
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
            _libraryRepo.SaveImageSettings(ComicPath, ComicImage);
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
        Chapters.Clear();
        foreach (var ch in _source.Chapters)
            Chapters.Add(new ChapterItemViewModel(ch, _loc));
        RefreshThumbFolderVisibility();

        Thumbnails.Clear();
        for (int i = 0; i < TotalPages; i++)
            Thumbnails.Add(new ThumbnailItemViewModel(i, _source, _imgProc, _thumbCacheRepo, _settings, TotalPages, _thumbLoadGate, OnThumbLoadingChanged));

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
        WebtoonPages.Clear();
        for (int i = 0; i < TotalPages; i++)
            WebtoonPages.Add(new WebtoonPageViewModel(i, _cache, ComicImage));
    }

    public void EnsureWebtoonRangeLoaded(int startIndex, int ahead = 4)
    {
        if (WebtoonPages.Count == 0) return;
        int end = Math.Min(WebtoonPages.Count - 1, startIndex + ahead);
        for (int i = Math.Max(0, startIndex); i <= end; i++)
            WebtoonPages[i].EnsureLoaded();
    }

    public void SetWindowVisualState(bool isFullscreen, bool barsHidden)
    {
        IsFullscreen = isFullscreen;
        BarsHidden = barsHidden;
        OnPropertyChanged(nameof(ShowBars));
    }

    public void ShowHud(string message, bool force = false)
    {
        if (!force && !IsFullscreen && !BarsHidden) return;
        HudMessage = message;
        IsHudVisible = true;

        _hudCts?.Cancel();
        _hudCts?.Dispose();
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

        _renderCts?.Cancel();
        _renderCts?.Dispose();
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
        try
        {
            try
            {
                bmpL = await _cache.GetPageBitmapAsync(leftIdx, AutoLevels, AutoCrop, ct);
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
                    bmpR = await _cache.GetPageBitmapAsync(rightIdx, AutoLevels, AutoCrop, ct);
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
        var infoL = await _cache.GetPageInfoAsync(leftIdx);
        var infoR = rightIdx >= 0 ? await _cache.GetPageInfoAsync(rightIdx) : null;
        if (infoL is null) return;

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

    private void TrySaveCover(SharedBitmap shared)
    {
        var existing = _libraryRepo.GetByPath(ComicPath);
        int existingWidth = existing?.CoverBytes is { Length: > 0 }
            ? (ComicSourceHelpers.IdentifyImage(existing.CoverBytes)?.Width ?? 0)
            : 0;
        if (existingWidth >= 500) return;

        if (!shared.TryAddRef()) return;

        _ = Task.Run(() =>
        {
            try
            {
                var bmp = shared.Bitmap;
                if (bmp is null) return;
                if (existingWidth > 0 && bmp.Width <= existingWidth) return;

                var coverBytes = _imgProc.CreateCoverJpeg(bmp);
                if (existingWidth == 0)
                    _libraryRepo.UpdateCoverIfMissing(ComicPath, coverBytes);
                else
                    _libraryRepo.UpdateCover(ComicPath, coverBytes);
            }
            catch { }
            finally
            {
                shared.Release();
            }
        });
    }

    public async Task EnsureCoverIfMissingAsync()
    {
        if (_disposed || _source.Pages.Count == 0) return;
        var existing = _libraryRepo.GetByPath(ComicPath);
        if (existing?.CoverBytes is { Length: > 0 }) return;

        try
        {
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
        catch { }
    }

    private void UpdateProgressBindings()
    {
        PageInputText = (CurrentIndex + 1).ToString();
        ProgressPercent = TotalPages > 1 ? CurrentIndex * 100.0 / (TotalPages - 1) : 0;
    }

    private void UpdateHighlights()
    {
        for (int i = 0; i < Thumbnails.Count; i++)
            Thumbnails[i].IsActive = i == CurrentIndex;

        int activeChapter = 0;
        for (int i = 0; i < Chapters.Count; i++)
        {
            if (Chapters[i].FirstIndex <= CurrentIndex)
                activeChapter = i;
        }
        for (int i = 0; i < Chapters.Count; i++)
            Chapters[i].IsActive = i == activeChapter;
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

    [RelayCommand]
    public void NextPage()
    {
        bool atEnd = TotalPages == 0 || CurrentIndex >= TotalPages - 1 ||
                     (ViewMode == ViewMode.Double && RightBitmap is not null && CurrentIndex + 1 >= TotalPages - 1);
        if (atEnd)
        {
            BoundaryReached?.Invoke(1);
            return;
        }
        int step = ViewMode == ViewMode.Double && !IsPanoramic(CurrentIndex) ? 2 : 1;
        GoToPage(CurrentIndex + step);
    }

    [RelayCommand]
    public void PrevPage()
    {
        if (CurrentIndex <= 0)
        {
            BoundaryReached?.Invoke(-1);
            return;
        }
        int step = ViewMode == ViewMode.Double && !IsPanoramic(CurrentIndex) ? 2 : 1;
        GoToPage(CurrentIndex - step);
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
            if (prevMode != ViewMode.Webtoon && mode == ViewMode.Webtoon)
            {
                _savedNonWebtoonZoom = ZoomFactor;
                ZoomFactor = _savedWebtoonZoom;
            }
            else if (prevMode == ViewMode.Webtoon && mode != ViewMode.Webtoon)
            {
                _savedWebtoonZoom = ZoomFactor;
                ZoomFactor = _savedNonWebtoonZoom ?? 1.0;
            }

            ViewMode = mode;
            _settings.ViewMode = mode;
            if (mode == ViewMode.Webtoon) BuildWebtoonList();
            OnPropertyChanged(nameof(IsWebtoonMode));
            OnPropertyChanged(nameof(IsSingleMode));
            OnPropertyChanged(nameof(IsDoubleMode));
            _ = RenderCurrentPageAsync();
        }
    }

    [RelayCommand]
    public void ToggleManga()
    {
        MangaMode = !MangaMode;
        _settings.MangaMode = MangaMode;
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
        if (_annotationRepo is null || TotalPages == 0) return;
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
        if (active)
            ShowHud(_loc["image.previewOriginal"]);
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
        var defs = ComicImageSettings.FromDefaults(_settings);
        _libraryRepo.SaveImageSettings(ComicPath, null);
        ApplyUpdatedComicImageSettings(defs, reRenderPages: true);
    }

    partial void OnBrightnessChanged(int value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.Brightness = value;
        _libraryRepo.SaveImageSettings(ComicPath, ComicImage);
    }

    partial void OnContrastChanged(int value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.Contrast = value;
        _libraryRepo.SaveImageSettings(ComicPath, ComicImage);
    }

    partial void OnSharpChanged(int value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.Sharp = value;
        _libraryRepo.SaveImageSettings(ComicPath, ComicImage);
    }

    partial void OnGammaChanged(int value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.Gamma = Math.Clamp(value, 30, 250);
        _libraryRepo.SaveImageSettings(ComicPath, ComicImage);
    }

    partial void OnBlackLevelChanged(int value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.BlackLevel = Math.Clamp(value, -20, 25);
        _libraryRepo.SaveImageSettings(ComicPath, ComicImage);
    }

    partial void OnExposureChanged(int value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.Exposure = Math.Clamp(value, -30, 30);
        _libraryRepo.SaveImageSettings(ComicPath, ComicImage);
    }

    partial void OnTempOriginalChanged(int value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.TempOriginal = Math.Clamp(value, 2000, 12000);
        _libraryRepo.SaveImageSettings(ComicPath, ComicImage);
    }

    partial void OnTempIntendedChanged(int value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.TempIntended = Math.Clamp(value, 2000, 12000);
        _libraryRepo.SaveImageSettings(ComicPath, ComicImage);
    }

    partial void OnSaturationChanged(int value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.Saturation = Math.Clamp(value, 0, 200);
        _libraryRepo.SaveImageSettings(ComicPath, ComicImage);
    }

    partial void OnWarmPaperFilterChanged(bool value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.WarmPaperFilter = value;
        _libraryRepo.SaveImageSettings(ComicPath, ComicImage);
    }

    partial void OnGrayscaleCleanFilterChanged(bool value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.GrayscaleCleanFilter = value;
        _libraryRepo.SaveImageSettings(ComicPath, ComicImage);
    }

    partial void OnInvertColorsFilterChanged(bool value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.InvertColorsFilter = value;
        _libraryRepo.SaveImageSettings(ComicPath, ComicImage);
    }

    partial void OnAutoLevelsChanged(bool value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.AutoLevels = value;
        _libraryRepo.SaveImageSettings(ComicPath, ComicImage);
        _cache.InvalidateProcessedCache();
        _ = RenderCurrentPageAsync();
    }

    partial void OnAutoCropChanged(bool value)
    {
        if (_suppressEffectsSync) return;
        ComicImage.AutoCrop = value;
        _libraryRepo.SaveImageSettings(ComicPath, ComicImage);
        _cache.InvalidateProcessedCache();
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
            _libraryRepo.SaveImageSettings(ComicPath, ComicImage);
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
        _libraryRepo.SaveImageSettings(ComicPath, ComicImage);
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
        _libraryRepo.SaveImageSettings(ComicPath, ComicImage);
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
        Rotation = (Rotation + 90) % 360;
        ComicImage.Rotation = Rotation;
        ComicImage.PageRotations?.Remove(CurrentIndex);
        _libraryRepo.SaveImageSettings(ComicPath, ComicImage);
        ShowHud(_loc.Translate("hud.rotation", ("deg", Rotation)));
    }

    [RelayCommand]
    public void RotatePage90()
    {
        Rotation = (Rotation + 90) % 360;
        ComicImage.PageRotations ??= new Dictionary<int, int>();
        ComicImage.PageRotations[CurrentIndex] = Rotation;
        _libraryRepo.SaveImageSettings(ComicPath, ComicImage);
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
            _ = RenderCurrentPageAsync();
        }
    }

    private void ScheduleSaveProgress()
    {
        _saveDebounceCts?.Cancel();
        _saveDebounceCts?.Dispose();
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
        }, ct);
    }

    public void SaveProgressNow()
    {
        if (_disposed || TotalPages == 0) return;
        _libraryRepo.UpdateProgress(ComicPath, CurrentIndex, TotalPages);
        _onSessionChanged();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _renderCts?.Cancel();
        _renderCts?.Dispose();
        _saveDebounceCts?.Cancel();
        _saveDebounceCts?.Dispose();
        _hudCts?.Cancel();
        _hudCts?.Dispose();

        LeftBitmap = null;
        RightBitmap = null;
        _cache.Dispose();
        _source.Dispose();
        _thumbLoadGate.Dispose();
    }
}
