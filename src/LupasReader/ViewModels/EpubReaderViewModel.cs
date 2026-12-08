using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;

namespace LupasReader.ViewModels;

public sealed partial class EpubReaderViewModel : ViewModelBase, IDisposable
{
    private readonly EpubBook _book;
    private readonly LibraryRepository _libraryRepo;
    private readonly SettingsRepository _settingsRepo;
    private readonly AppSettings _settings;
    private readonly LocalizationService _loc;
    private readonly Action _onSessionChanged;

    private CancellationTokenSource? _hudCts;
    private CancellationTokenSource? _saveDebounceCts;
    private IReadOnlyList<EpubContentBlock> _chapterBlocks = [];
    private IReadOnlyList<IReadOnlyList<EpubContentBlock>> _paginatedPages = [[]];
    private double _viewportWidth = 820;
    private double _viewportHeight = 680;
    private bool _disposed;
    private bool _suppressOptionSave;

    public EpubBook Book => _book;
    public LocalizationService Loc => _loc;
    public string BookPath => _book.FilePath;
    public string BookTitle => _book.Title;

    public ObservableCollection<EpubTocItem> TocItems { get; } = [];
    public ObservableCollection<EpubFontChoice> AvailableFonts { get; } = [];

    [ObservableProperty] private int _currentChapterIndex;
    [ObservableProperty] private int _totalChapters;
    [ObservableProperty] private string _currentChapterTitle = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private double _progressPercent;

    [ObservableProperty] private EpubReadingMode _readingMode;
    [ObservableProperty] private int _readingModeIndex; // 0=Scroll, 1=Paginated
    [ObservableProperty] private int _currentPageInChapter;
    [ObservableProperty] private int _totalPagesInChapter = 1;

    [ObservableProperty] private bool _isTocVisible;
    [ObservableProperty] private double _tocWidth = 280;
    [ObservableProperty] private bool _isOptionsOpen;

    [ObservableProperty] private int _themeIndex; // 0=Dark, 1=Light, 2=Sepia, 3=Custom
    [ObservableProperty] private int _fontChoiceIndex;
    [ObservableProperty] private bool _justifyText;
    [ObservableProperty] private Color _customBgColor = Color.Parse("#FAF9F5");
    [ObservableProperty] private Color _customFgColor = Color.Parse("#1F1F24");
    [ObservableProperty] private double _fontSize = 18;
    [ObservableProperty] private double _lineHeight = 1.6;
    [ObservableProperty] private double _maxReadingWidth = 740;
    [ObservableProperty] private double _marginTop = 28;
    [ObservableProperty] private double _marginBottom = 28;
    [ObservableProperty] private double _marginLeft = 36;
    [ObservableProperty] private double _marginRight = 36;
    [ObservableProperty] private double _maxAvailableColumnWidth = 1200;

    public Thickness PagePadding => new(MarginLeft, MarginTop, MarginRight, MarginBottom);
    public double EffectiveColumnWidth => Math.Clamp(MaxReadingWidth, 480, Math.Max(480, MaxAvailableColumnWidth));
    public bool IsFullPageFirstImage => CurrentChapterIndex == 0 && CurrentPageInChapter == 0 && VisibleBlocks.Count == 1 && VisibleBlocks[0].Kind == EpubBlockKind.Image;
    public double UsableViewportHeight => Math.Max(140, _viewportHeight - MarginTop - MarginBottom);
    public double UsableViewportWidth => Math.Max(200, _viewportWidth - MarginLeft - MarginRight - (IsScrollMode ? 18 : 0));
    public double ActivePanelWidth => IsFullPageFirstImage ? UsableViewportWidth : EffectiveColumnWidth;

    [ObservableProperty] private IBrush _pageBgBrush = new SolidColorBrush(Color.Parse("#12121a"));
    [ObservableProperty] private IBrush _pageTextBrush = new SolidColorBrush(Color.Parse("#e6e6f0"));
    [ObservableProperty] private IBrush _pageMutedBrush = new SolidColorBrush(Color.Parse("#9898b8"));
    [ObservableProperty] private IBrush _pageQuoteBgBrush = new SolidColorBrush(Color.Parse("#1c1c2c"));
    [ObservableProperty] private FontFamily _readerFontFamily = new("Georgia, Times New Roman, serif");

    [ObservableProperty] private string _hudMessage = "";
    [ObservableProperty] private bool _isHudVisible;
    [ObservableProperty] private bool _isFullscreen;
    [ObservableProperty] private bool _barsHidden;

    public bool IsScrollMode => ReadingMode == EpubReadingMode.Scroll;
    public bool IsPaginatedMode => ReadingMode == EpubReadingMode.Paginated;
    public bool IsCustomTheme => ThemeIndex == 3;
    public bool ShowBars => !IsFullscreen && !BarsHidden;

    public IReadOnlyList<EpubContentBlock> VisibleBlocks { get; private set; } = [];
    public Func<IReadOnlyList<EpubContentBlock>, double>? PageHeightMeasurer { get; set; }

    public event Action? ContentUpdated;
    public event Action? SettingsRequested;
    public event Action? HelpRequested;
    public event Action? FullscreenRequested;

    public EpubReaderViewModel(
        EpubBook book,
        LibraryRepository libraryRepo,
        SettingsRepository settingsRepo,
        AppSettings settings,
        LocalizationService loc,
        int initialChapterIndex,
        Action onSessionChanged)
    {
        _book = book;
        _libraryRepo = libraryRepo;
        _settingsRepo = settingsRepo;
        _settings = settings;
        _loc = loc;
        _onSessionChanged = onSessionChanged;

        foreach (var item in book.Toc)
            TocItems.Add(item);
        foreach (var font in EpubFontService.LoadFonts())
            AvailableFonts.Add(font);

        TotalChapters = book.Chapters.Count;
        CurrentChapterIndex = TotalChapters > 0 ? Math.Clamp(initialChapterIndex, 0, TotalChapters - 1) : 0;

        _suppressOptionSave = true;
        ReadingMode = _settings.EpubReadingMode;
        ReadingModeIndex = (int)ReadingMode;
        ThemeIndex = (int)_settings.EpubTheme;
        FontChoiceIndex = EpubFontService.FindFontIndex(_settings.EpubFontKey, AvailableFonts, _settings.EpubFontFamily);
        JustifyText = _settings.EpubJustify;
        CustomBgColor = Color.TryParse(_settings.EpubCustomBg, out var cbg) ? cbg : Color.Parse("#FAF9F5");
        CustomFgColor = Color.TryParse(_settings.EpubCustomFg, out var cfg) ? cfg : Color.Parse("#1F1F24");
        FontSize = Math.Clamp(_settings.EpubFontSize, 12, 36);
        LineHeight = Math.Clamp(_settings.EpubLineHeight, 1.2, 2.4);
        MaxReadingWidth = Math.Clamp(_settings.EpubMaxWidth, 480, 4000);
        MarginTop = Math.Clamp(_settings.EpubMarginTop, 0, 140);
        MarginBottom = Math.Clamp(_settings.EpubMarginBottom, 0, 140);
        MarginLeft = Math.Clamp(_settings.EpubMarginLeft, 0, 180);
        MarginRight = Math.Clamp(_settings.EpubMarginRight, 0, 180);
        TocWidth = Math.Clamp(_settings.EpubTocWidth, 180, 500);
        _suppressOptionSave = false;

        ApplyThemeBrushes();
        ApplyFontFamily();
        LoadChapter(CurrentChapterIndex, goToLastPage: false);

        _loc.PropertyChanged += (_, _) => UpdateStatus();
    }

    public void SetWindowVisualState(bool isFullscreen, bool barsHidden)
    {
        IsFullscreen = isFullscreen;
        BarsHidden = barsHidden;
        OnPropertyChanged(nameof(ShowBars));
    }

    public void UpdateViewportSize(double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        bool changed = Math.Abs(_viewportWidth - width) > 4 || Math.Abs(_viewportHeight - height) > 4;
        _viewportWidth = width;
        _viewportHeight = height;
        UpdateAvailableColumnWidth();
        NotifyLayoutMetricsChanged();
        if (changed && IsPaginatedMode)
            RebuildPagination(keepRatio: true);
    }

    private void NotifyLayoutMetricsChanged()
    {
        OnPropertyChanged(nameof(IsFullPageFirstImage));
        OnPropertyChanged(nameof(UsableViewportHeight));
        OnPropertyChanged(nameof(UsableViewportWidth));
        OnPropertyChanged(nameof(ActivePanelWidth));
    }

    private void UpdateAvailableColumnWidth()
    {
        double scrollbarReserve = IsScrollMode ? 18 : 0;
        double nextMax = Math.Max(480, Math.Floor(_viewportWidth - MarginLeft - MarginRight - scrollbarReserve));
        if (Math.Abs(MaxAvailableColumnWidth - nextMax) > 1)
            MaxAvailableColumnWidth = nextMax;
        OnPropertyChanged(nameof(EffectiveColumnWidth));
        OnPropertyChanged(nameof(ActivePanelWidth));
    }

    public void GoToChapter(int index, bool goToLastPage = false)
    {
        if (TotalChapters == 0) return;
        int clamped = Math.Clamp(index, 0, TotalChapters - 1);
        LoadChapter(clamped, goToLastPage);
        ScheduleSaveProgress();
    }

    public void GoToTocItem(EpubTocItem? item)
    {
        if (item is null || item.ChapterIndex < 0) return;
        GoToChapter(item.ChapterIndex);
    }

    private void LoadChapter(int index, bool goToLastPage)
    {
        if (TotalChapters == 0)
        {
            _chapterBlocks = [];
            VisibleBlocks = [];
            ContentUpdated?.Invoke();
            return;
        }

        CurrentChapterIndex = Math.Clamp(index, 0, TotalChapters - 1);
        var ch = _book.Chapters[CurrentChapterIndex];
        CurrentChapterTitle = ch.Title;
        UpdateTocHighlights(TocItems, CurrentChapterIndex);

        _chapterBlocks = _book.ReadChapterBlocks(CurrentChapterIndex);

        if (IsPaginatedMode)
        {
            RebuildPagination(keepRatio: false);
            CurrentPageInChapter = goToLastPage ? Math.Max(0, TotalPagesInChapter - 1) : 0;
            VisibleBlocks = _paginatedPages[CurrentPageInChapter];
        }
        else
        {
            CurrentPageInChapter = 0;
            TotalPagesInChapter = 1;
            VisibleBlocks = _chapterBlocks;
        }

        UpdateStatus();
        NotifyLayoutMetricsChanged();
        ContentUpdated?.Invoke();
    }

    private void RebuildPagination(bool keepRatio)
    {
        double oldRatio = TotalPagesInChapter > 1
            ? CurrentPageInChapter / (double)(TotalPagesInChapter - 1)
            : 0;

        double usableHeight = Math.Max(140, _viewportHeight - MarginTop - MarginBottom);
        double colWidth = EffectiveColumnWidth;
        _paginatedPages = EpubHtmlParser.PaginateBlocks(
            _chapterBlocks,
            usableHeight,
            colWidth,
            FontSize,
            LineHeight,
            PageHeightMeasurer);

        TotalPagesInChapter = Math.Max(1, _paginatedPages.Count);
        CurrentPageInChapter = keepRatio
            ? Math.Clamp((int)Math.Round(oldRatio * (TotalPagesInChapter - 1)), 0, TotalPagesInChapter - 1)
            : Math.Clamp(CurrentPageInChapter, 0, TotalPagesInChapter - 1);

        VisibleBlocks = _paginatedPages[CurrentPageInChapter];
        UpdateStatus();
        NotifyLayoutMetricsChanged();
        ContentUpdated?.Invoke();
    }

    private static void UpdateTocHighlights(IEnumerable<EpubTocItem> items, int activeChapter)
    {
        foreach (var item in items)
        {
            item.IsActive = item.ChapterIndex == activeChapter;
            if (item.Children.Count > 0)
                UpdateTocHighlights(item.Children, activeChapter);
        }
    }

    private void UpdateStatus()
    {
        if (TotalChapters == 0)
        {
            StatusText = "";
            ProgressPercent = 0;
            return;
        }

        double progress;
        if (IsPaginatedMode)
        {
            double frac = (CurrentChapterIndex + (CurrentPageInChapter + 1.0) / TotalPagesInChapter) / TotalChapters;
            progress = Math.Clamp(frac * 100.0, 0, 100);
            StatusText = $"{_loc["epub.chapter"]} {CurrentChapterIndex + 1}/{TotalChapters} · {_loc["epub.page"]} {CurrentPageInChapter + 1}/{TotalPagesInChapter} ({Math.Round(progress)}%)";
        }
        else
        {
            progress = TotalChapters > 1 ? CurrentChapterIndex * 100.0 / (TotalChapters - 1) : 100;
            StatusText = $"{_loc["epub.chapter"]} {CurrentChapterIndex + 1}/{TotalChapters} ({Math.Round(progress)}%)";
        }

        ProgressPercent = progress;
    }

    [RelayCommand]
    public void NextStep()
    {
        if (TotalChapters == 0) return;
        if (IsPaginatedMode && CurrentPageInChapter + 1 < TotalPagesInChapter)
        {
            CurrentPageInChapter++;
            VisibleBlocks = _paginatedPages[CurrentPageInChapter];
            UpdateStatus();
            NotifyLayoutMetricsChanged();
            ContentUpdated?.Invoke();
            return;
        }

        if (CurrentChapterIndex + 1 < TotalChapters)
            GoToChapter(CurrentChapterIndex + 1, goToLastPage: false);
    }

    [RelayCommand]
    public void PrevStep()
    {
        if (TotalChapters == 0) return;
        if (IsPaginatedMode && CurrentPageInChapter > 0)
        {
            CurrentPageInChapter--;
            VisibleBlocks = _paginatedPages[CurrentPageInChapter];
            UpdateStatus();
            NotifyLayoutMetricsChanged();
            ContentUpdated?.Invoke();
            return;
        }

        if (CurrentChapterIndex > 0)
            GoToChapter(CurrentChapterIndex - 1, goToLastPage: IsPaginatedMode);
    }

    [RelayCommand]
    public void FirstChapter() => GoToChapter(0);

    [RelayCommand]
    public void LastChapter() => GoToChapter(TotalChapters - 1, goToLastPage: IsPaginatedMode);

    [RelayCommand]
    public void ToggleToc() => IsTocVisible = !IsTocVisible;

    [RelayCommand]
    public void ToggleOptions() => IsOptionsOpen = !IsOptionsOpen;

    [RelayCommand]
    public void ToggleJustify() => JustifyText = !JustifyText;

    [RelayCommand]
    public void DecreaseColumnWidth() => MaxReadingWidth = Math.Max(480, EffectiveColumnWidth - 40);

    [RelayCommand]
    public void IncreaseColumnWidth() => MaxReadingWidth = Math.Min(MaxAvailableColumnWidth, EffectiveColumnWidth + 40);

    [RelayCommand]
    public void IncreaseFont() => FontSize = Math.Min(36, FontSize + 1);

    [RelayCommand]
    public void DecreaseFont() => FontSize = Math.Max(12, FontSize - 1);

    [RelayCommand]
    private void RequestSettings() => SettingsRequested?.Invoke();

    [RelayCommand]
    private void RequestHelp() => HelpRequested?.Invoke();

    [RelayCommand]
    private void RequestFullscreen() => FullscreenRequested?.Invoke();

    public void SetProgressRatio(double ratio)
    {
        if (TotalChapters <= 0) return;
        double clamped = Math.Clamp(ratio, 0, 1);
        int ch = Math.Clamp((int)Math.Round(clamped * Math.Max(0, TotalChapters - 1)), 0, TotalChapters - 1);
        GoToChapter(ch);
    }

    public void SetTocWidth(double width, bool persist)
    {
        double clamped = Math.Clamp(width, 180, 500);
        TocWidth = clamped;
        _settings.EpubTocWidth = clamped;
        if (persist)
            _settingsRepo.Set(nameof(AppSettings.EpubTocWidth), clamped);
    }

    partial void OnReadingModeIndexChanged(int value)
    {
        var mode = value == 1 ? EpubReadingMode.Paginated : EpubReadingMode.Scroll;
        ReadingMode = mode;
        OnPropertyChanged(nameof(IsScrollMode));
        OnPropertyChanged(nameof(IsPaginatedMode));
        UpdateAvailableColumnWidth();

        if (!_suppressOptionSave)
        {
            _settings.EpubReadingMode = mode;
            _settingsRepo.Set(nameof(AppSettings.EpubReadingMode), mode);
        }

        if (IsPaginatedMode)
            RebuildPagination(keepRatio: false);
        else
        {
            VisibleBlocks = _chapterBlocks;
            UpdateStatus();
            NotifyLayoutMetricsChanged();
            ContentUpdated?.Invoke();
        }
    }

    partial void OnThemeIndexChanged(int value)
    {
        var theme = (EpubTheme)Math.Clamp(value, 0, 3);
        OnPropertyChanged(nameof(IsCustomTheme));
        if (!_suppressOptionSave)
        {
            _settings.EpubTheme = theme;
            _settingsRepo.Set(nameof(AppSettings.EpubTheme), theme);
        }
        ApplyThemeBrushes();
        ContentUpdated?.Invoke();
    }

    partial void OnFontChoiceIndexChanged(int value)
    {
        if (value < 0 || value >= AvailableFonts.Count) return;
        var choice = AvailableFonts[value];
        if (!_suppressOptionSave)
        {
            _settings.EpubFontKey = choice.Key;
            _settingsRepo.Set(nameof(AppSettings.EpubFontKey), choice.Key);
        }
        ApplyFontFamily();
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnJustifyTextChanged(bool value)
    {
        if (!_suppressOptionSave)
        {
            _settings.EpubJustify = value;
            _settingsRepo.Set(nameof(AppSettings.EpubJustify), value);
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnCustomBgColorChanged(Color value)
    {
        string hex = $"#{value.R:X2}{value.G:X2}{value.B:X2}";
        if (!_suppressOptionSave)
        {
            _settings.EpubCustomBg = hex;
            _settingsRepo.Set(nameof(AppSettings.EpubCustomBg), hex);
        }
        if (ThemeIndex == 3)
        {
            ApplyThemeBrushes();
            ContentUpdated?.Invoke();
        }
    }

    partial void OnCustomFgColorChanged(Color value)
    {
        string hex = $"#{value.R:X2}{value.G:X2}{value.B:X2}";
        if (!_suppressOptionSave)
        {
            _settings.EpubCustomFg = hex;
            _settingsRepo.Set(nameof(AppSettings.EpubCustomFg), hex);
        }
        if (ThemeIndex == 3)
        {
            ApplyThemeBrushes();
            ContentUpdated?.Invoke();
        }
    }

    partial void OnFontSizeChanged(double value)
    {
        double clamped = Math.Round(Math.Clamp(value, 12, 36), 0);
        if (!_suppressOptionSave)
        {
            _settings.EpubFontSize = clamped;
            _settingsRepo.Set(nameof(AppSettings.EpubFontSize), clamped);
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnLineHeightChanged(double value)
    {
        double clamped = Math.Round(Math.Clamp(value, 1.2, 2.4), 2);
        if (!_suppressOptionSave)
        {
            _settings.EpubLineHeight = clamped;
            _settingsRepo.Set(nameof(AppSettings.EpubLineHeight), clamped);
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnMaxReadingWidthChanged(double value)
    {
        double clamped = Math.Round(Math.Clamp(value, 480, 4000), 0);
        OnPropertyChanged(nameof(EffectiveColumnWidth));
        if (!_suppressOptionSave)
        {
            _settings.EpubMaxWidth = clamped;
            _settingsRepo.Set(nameof(AppSettings.EpubMaxWidth), clamped);
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnMarginTopChanged(double value)
    {
        double clamped = Math.Round(Math.Clamp(value, 0, 140), 0);
        OnPropertyChanged(nameof(PagePadding));
        NotifyLayoutMetricsChanged();
        if (!_suppressOptionSave)
        {
            _settings.EpubMarginTop = clamped;
            _settingsRepo.Set(nameof(AppSettings.EpubMarginTop), clamped);
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
    }

    partial void OnMarginBottomChanged(double value)
    {
        double clamped = Math.Round(Math.Clamp(value, 0, 140), 0);
        OnPropertyChanged(nameof(PagePadding));
        NotifyLayoutMetricsChanged();
        if (!_suppressOptionSave)
        {
            _settings.EpubMarginBottom = clamped;
            _settingsRepo.Set(nameof(AppSettings.EpubMarginBottom), clamped);
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
    }

    partial void OnMarginLeftChanged(double value)
    {
        double clamped = Math.Round(Math.Clamp(value, 0, 180), 0);
        OnPropertyChanged(nameof(PagePadding));
        UpdateAvailableColumnWidth();
        NotifyLayoutMetricsChanged();
        if (!_suppressOptionSave)
        {
            _settings.EpubMarginLeft = clamped;
            _settingsRepo.Set(nameof(AppSettings.EpubMarginLeft), clamped);
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
    }

    partial void OnMarginRightChanged(double value)
    {
        double clamped = Math.Round(Math.Clamp(value, 0, 180), 0);
        OnPropertyChanged(nameof(PagePadding));
        UpdateAvailableColumnWidth();
        NotifyLayoutMetricsChanged();
        if (!_suppressOptionSave)
        {
            _settings.EpubMarginRight = clamped;
            _settingsRepo.Set(nameof(AppSettings.EpubMarginRight), clamped);
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
    }

    private void ApplyThemeBrushes()
    {
        switch ((EpubTheme)Math.Clamp(ThemeIndex, 0, 3))
        {
            case EpubTheme.Light:
                PageBgBrush = new SolidColorBrush(Color.Parse("#FAF9F5"));
                PageTextBrush = new SolidColorBrush(Color.Parse("#1F1F24"));
                PageMutedBrush = new SolidColorBrush(Color.Parse("#606070"));
                PageQuoteBgBrush = new SolidColorBrush(Color.Parse("#EFECE4"));
                break;
            case EpubTheme.Sepia:
                PageBgBrush = new SolidColorBrush(Color.Parse("#F4ECD8"));
                PageTextBrush = new SolidColorBrush(Color.Parse("#3B2F23"));
                PageMutedBrush = new SolidColorBrush(Color.Parse("#7A6752"));
                PageQuoteBgBrush = new SolidColorBrush(Color.Parse("#EADEC3"));
                break;
            case EpubTheme.Custom:
                PageBgBrush = new SolidColorBrush(CustomBgColor);
                PageTextBrush = new SolidColorBrush(CustomFgColor);
                PageMutedBrush = new SolidColorBrush(BlendColor(CustomFgColor, CustomBgColor, 0.55));
                PageQuoteBgBrush = new SolidColorBrush(BlendColor(CustomFgColor, CustomBgColor, 0.08));
                break;
            default:
                PageBgBrush = new SolidColorBrush(Color.Parse("#12121A"));
                PageTextBrush = new SolidColorBrush(Color.Parse("#E6E6F0"));
                PageMutedBrush = new SolidColorBrush(Color.Parse("#9494B0"));
                PageQuoteBgBrush = new SolidColorBrush(Color.Parse("#1B1B2B"));
                break;
        }
    }

    private static Color BlendColor(Color fg, Color bg, double fgWeight)
    {
        byte Mix(byte a, byte b) => (byte)Math.Clamp(Math.Round(a * fgWeight + b * (1.0 - fgWeight)), 0, 255);
        return Color.FromArgb(255, Mix(fg.R, bg.R), Mix(fg.G, bg.G), Mix(fg.B, bg.B));
    }

    private void ApplyFontFamily()
    {
        if (FontChoiceIndex >= 0 && FontChoiceIndex < AvailableFonts.Count)
            ReaderFontFamily = AvailableFonts[FontChoiceIndex].FontFamily;
        else
            ReaderFontFamily = EpubFontService.ResolveFontFamily(_settings.EpubFontKey, AvailableFonts, _settings.EpubFontFamily);
    }

    public void ShowHud(string message, bool force = false)
    {
        if (!force && !IsFullscreen && !BarsHidden) return;
        Dispatcher.UIThread.Post(() =>
        {
            HudMessage = message;
            IsHudVisible = true;
            _hudCts?.Cancel();
            _hudCts?.Dispose();
            _hudCts = new CancellationTokenSource();
            var ct = _hudCts.Token;
            _ = Task.Delay(1600, ct).ContinueWith(_ =>
            {
                if (!ct.IsCancellationRequested)
                    Dispatcher.UIThread.Post(() => IsHudVisible = false);
            }, TaskScheduler.Default);
        });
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
        if (_disposed || TotalChapters == 0) return;
        _libraryRepo.UpdateProgress(BookPath, CurrentChapterIndex, TotalChapters);
        _onSessionChanged();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _hudCts?.Cancel();
        _hudCts?.Dispose();
        _saveDebounceCts?.Cancel();
        _saveDebounceCts?.Dispose();
        _book.Dispose();
    }
}
