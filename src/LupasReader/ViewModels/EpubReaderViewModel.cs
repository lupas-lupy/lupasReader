using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;

namespace LupasReader.ViewModels;

public sealed record EpubSearchMatch(
    int ChapterIndex,
    int BlockIndex,
    int StartChar,
    int Length,
    string Preview,
    string ChapterTitle);

public sealed record TtsLanguageFilterChoice(string Code, string DisplayName);

public sealed record TtsSleepTimerChoice(int Minutes, string DisplayName);

public sealed partial class EpubReaderViewModel : ViewModelBase, IDisposable
{
    private readonly EpubBook _book;
    private readonly LibraryRepository _libraryRepo;
    private readonly SettingsRepository _settingsRepo;
    private readonly EbookAnnotationRepository? _annotationRepo;
    private readonly ITtsService? _tts;
    private readonly DictionaryService? _dictionary;
    private readonly AppSettings _settings;
    private readonly EbookReaderSettings _ebookSettings;
    private readonly LocalizationService _loc;
    private readonly Action _onSessionChanged;
    private readonly LogService? _logService;

    private CancellationTokenSource? _hudCts;
    private CancellationTokenSource? _saveDebounceCts;
    private CancellationTokenSource? _searchCts;
    private Task _pendingSearchTask = Task.CompletedTask;
    private const int MaxSearchMatches = 2000;
    private IReadOnlyList<EpubContentBlock> _chapterBlocks = [];
    private IReadOnlyList<IReadOnlyList<EpubContentBlock>> _paginatedPages = [[]];
    private double _viewportWidth = 820;
    private double _viewportHeight = 680;
    private bool _hasMeasuredViewport;
    private bool _disposed;
    private bool _suppressOptionSave;
    private bool _isUpdatingColumnLimit;

    public EpubBook Book => _book;
    public LocalizationService Loc => _loc;
    internal LogService? Log => _logService;
    internal Task WaitForPendingSearchAsync() => _pendingSearchTask;
    public string BookPath => _book.FilePath;
    public string BookTitle => _book.Title;

    public ObservableCollection<EpubTocItem> TocItems { get; } = [];
    public ObservableCollection<EpubFontChoice> AvailableFonts { get; } = [];
    public ObservableCollection<EbookBookmarkEntry> Bookmarks { get; } = [];
    public ObservableCollection<EbookHighlightEntry> Highlights { get; } = [];
    public ObservableCollection<EpubSearchMatch> SearchMatches { get; } = [];
    public ObservableCollection<DictionaryLookupResult> DictionaryResults { get; } = [];
    private readonly List<TtsVoiceChoice> _ttsAllVoices = [];
    public ObservableCollection<TtsVoiceChoice> TtsVoices { get; } = [];
    public ObservableCollection<TtsLanguageFilterChoice> TtsLanguages { get; } = [];
    public ObservableCollection<TtsAudioOutputChoice> TtsAudioOutputs { get; } = [];
    public ObservableCollection<TtsSleepTimerChoice> TtsSleepTimers { get; } = [];

    [ObservableProperty] private int _sidePanelTabIndex; // 0=TOC, 1=Bookmarks & Notes
    public bool IsSideTocTab => SidePanelTabIndex == 0;
    public bool IsSideAnnotationsTab => SidePanelTabIndex == 1;

    [ObservableProperty] private bool _isCurrentPageBookmarked;
    [ObservableProperty] private bool _isSearchOpen;
    [ObservableProperty] private string _searchQuery = "";
    [ObservableProperty] private bool _searchCaseSensitive; // false por defecto (no case sensitive)
    [ObservableProperty] private int _currentSearchMatchIndex = -1;
    public string SearchCounterText => SearchMatches.Count == 0
        ? "0 / 0"
        : $"{CurrentSearchMatchIndex + 1} / {SearchMatches.Count}";
    public EpubSearchMatch? ActiveSearchMatch =>
        CurrentSearchMatchIndex >= 0 && CurrentSearchMatchIndex < SearchMatches.Count
            ? SearchMatches[CurrentSearchMatchIndex]
            : null;

    public ComicMetadata Metadata => _book.Metadata;
    public bool HasMetadata => _book.Metadata.HasMeaningfulInfo(Path.GetFileNameWithoutExtension(_book.FilePath));
    [ObservableProperty] private bool _isMetadataOpen;
    [ObservableProperty] private bool _isDictionaryOpen;
    [ObservableProperty] private string _dictionaryQuery = "";
    [ObservableProperty] private bool _isDictionarySearching;
    public bool HasDictionaries => (_dictionary?.DictionaryCount ?? 0) > 0;
    public bool HasDictionaryNoResults => HasDictionaries && !IsDictionarySearching && !string.IsNullOrWhiteSpace(DictionaryQuery) && DictionaryResults.Count == 0;

    public bool IsTtsSupported => _tts?.IsSupported == true;
    [ObservableProperty] private bool _isTtsBarOpen;
    [ObservableProperty] private bool _isTtsSettingsOpen;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTtsActivelySpeaking))]
    private bool _isTtsPlaying;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTtsActivelySpeaking))]
    private bool _isTtsPaused;
    public bool IsTtsActivelySpeaking => IsTtsPlaying && !IsTtsPaused;
    [ObservableProperty] private bool _isTtsLoadingVoice;
    [ObservableProperty] private bool _canAdjustTtsPitch = true;
    [ObservableProperty] private bool _showEspeakMissingWarning;
    [ObservableProperty] private int _ttsVoiceIndex;
    [ObservableProperty] private int _ttsLanguageFilterIndex;
    [ObservableProperty] private int _ttsAudioOutputIndex;
    [ObservableProperty] private int _ttsRate;
    [ObservableProperty] private int _ttsVolume = 100;
    [ObservableProperty] private int _ttsPitch;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TtsParagraphPauseLabel))]
    private int _ttsParagraphPauseMs;
    public string TtsParagraphPauseLabel => $"{TtsParagraphPauseMs} ms";
    [ObservableProperty] private bool _ttsAutoAdvanceChapter = true;
    [ObservableProperty] private bool _ttsHighlightParagraph = true;
    [ObservableProperty] private bool _ttsAutoScroll = true;
    [ObservableProperty] private int _ttsTrackingModeIndex = 2;
    [ObservableProperty] private bool _ttsDimReadText = true;
    public ObservableCollection<string> TtsTrackingModes { get; } = [];
    /// <summary>
    /// Start of the word currently being spoken, as a char offset into the concatenated inline
    /// text of <see cref="TtsActiveBlock"/> (-1 when unknown).
    /// </summary>
    public int TtsWordStart { get; private set; } = -1;
    public int TtsWordLength { get; private set; }
    /// <summary>True when the line/word tracker should be drawn for the active block.</summary>
    public bool IsTtsTrackingActive =>
        TtsTrackingModeIndex > 0 && IsTtsPlaying && TtsWordStart >= 0 &&
        TtsActiveBlock is { Kind: not EpubBlockKind.Table };
    /// <summary>Raised on the UI thread when the spoken word changes (no page rebuild needed).</summary>
    public event Action? TtsSpeechPositionChanged;
    private int _ttsSpokenBaseOffset;
    private int _ttsSpokenLength;
    private int _ttsSpeakSerial;
    [ObservableProperty] private int _ttsSleepTimerIndex;
    [ObservableProperty] private int _ttsActiveBlockIndex = -1;
    public EpubContentBlock? TtsActiveBlock { get; private set; }
    private int _ttsReadingChapterIndex = -1;
    private IReadOnlyList<IReadOnlyList<EpubContentBlock>> _ttsReadingPages = [];
    private int _ttsReadingPageIndex;
    private int _ttsReadingBlockIndex = -1;
    private bool _ttsAdvancePending;
    private CancellationTokenSource? _ttsPauseDelayCts;
    private DispatcherTimer? _ttsSleepTimer;

    [ObservableProperty] private bool _clickToTurnPage = true;
    [ObservableProperty] private bool _showHighlights = true;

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
    [ObservableProperty] private bool _boldText;
    public FontWeight BaseTextWeight => BoldText ? FontWeight.SemiBold : FontWeight.Normal;
    public FontWeight Heading3Weight => BoldText ? FontWeight.Bold : FontWeight.SemiBold;
    public FontWeight TableHeaderWeight => BoldText ? FontWeight.Bold : FontWeight.SemiBold;
    [ObservableProperty] private Color _customBgColor = Color.Parse("#FAF9F5");
    [ObservableProperty] private Color _customFgColor = Color.Parse("#1F1F24");
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FontSizeLabel))]
    private double _fontSize = 18;
    public string FontSizeLabel => $"{FontSize:0}";
    [ObservableProperty] private double _lineHeight = 1.6;
    [ObservableProperty] private double _paragraphSpacing = 6;
    [ObservableProperty] private double _firstLineIndent = 0;
    [ObservableProperty] private bool _hyphenation = true;
    [ObservableProperty] private bool _respectPublisherCss = false;
    [ObservableProperty] private bool _avoidWidowsOrphans = true;

    public string EffectiveLanguage => !string.IsNullOrWhiteSpace(_book.Language)
        ? _book.Language!
        : _loc.CurrentLanguage;

    public bool IsMarkdownFile
    {
        get
        {
            var ext = Path.GetExtension(_book.FilePath);
            return ext.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
                   ext.Equals(".markdown", StringComparison.OrdinalIgnoreCase);
        }
    }

    public bool IsEpubFile => Path.GetExtension(_book.FilePath).Equals(".epub", StringComparison.OrdinalIgnoreCase);

    public bool ShowAdvancedTypography => !IsMarkdownFile;
    public bool ShowPublisherCssOption => IsEpubFile;

    public double EffectiveParagraphSpacing => IsMarkdownFile ? 6 : ParagraphSpacing;
    public double EffectiveFirstLineIndent => IsMarkdownFile ? 0 : FirstLineIndent;
    public bool EffectiveHyphenation => !IsMarkdownFile && Hyphenation;
    public bool EffectiveRespectPublisherCss => IsEpubFile && RespectPublisherCss;
    public bool EffectiveAvoidWidowsOrphans => !IsMarkdownFile && AvoidWidowsOrphans;

    public Color PageBackgroundColor => (PageBgBrush as ISolidColorBrush)?.Color ?? Color.Parse("#12121A");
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

    [ObservableProperty] private IBrush _pageBgBrush = new ImmutableSolidColorBrush(Color.Parse("#12121a"));
    [ObservableProperty] private IBrush _pageTextBrush = new ImmutableSolidColorBrush(Color.Parse("#e6e6f0"));
    [ObservableProperty] private IBrush _pageMutedBrush = new ImmutableSolidColorBrush(Color.Parse("#9898b8"));
    [ObservableProperty] private IBrush _pageQuoteBgBrush = new ImmutableSolidColorBrush(Color.Parse("#1c1c2c"));
    [ObservableProperty] private FontFamily _readerFontFamily = new("Georgia, Times New Roman, serif");

    [ObservableProperty] private string _hudMessage = "";
    [ObservableProperty] private bool _isHudVisible;
    [ObservableProperty] private bool _isFullscreen;
    [ObservableProperty] private bool _barsHidden;
    [ObservableProperty] private bool _isNotInLibrary;

    public bool IsScrollMode => ReadingMode == EpubReadingMode.Scroll;
    public bool IsPaginatedMode => ReadingMode == EpubReadingMode.Paginated;
    public bool IsCustomTheme => ThemeIndex == 3;
    public bool ShowBars => !IsFullscreen && !BarsHidden;

    public IReadOnlyList<EpubContentBlock> VisibleBlocks { get; private set; } = [];
    public Func<IReadOnlyList<EpubContentBlock>, double>? PageHeightMeasurer { get; set; }

    public event Action? ContentUpdated;
    public event Action<int, string?, int>? ScrollToBlockRequested;
    public event Action<double>? ScrollRestoreRequested;
    public event Action? SettingsRequested;
    public event Action? HelpRequested;
    public event Action? FullscreenRequested;
    public event Action<string>? OpenFolderInExplorerRequested;
    public event Action? AddedToLibrary;

    // Historial de saltos internos ("← Volver")
    public sealed record EpubJumpLocation(int ChapterIndex, int PageInChapter, double ScrollOffsetY, string ChapterTitle);
    private readonly Stack<EpubJumpLocation> _jumpHistory = new();
    public bool CanJumpBack => _jumpHistory.Count > 0;
    public string JumpBackTooltip
    {
        get
        {
            if (_jumpHistory.Count == 0) return _loc["epub.jumpBack"];
            var top = _jumpHistory.Peek();
            string label = string.IsNullOrWhiteSpace(top.ChapterTitle)
                ? $"{top.ChapterIndex + 1}"
                : top.ChapterTitle;
            return _loc.Translate("epub.jumpBackTo", ("target", label));
        }
    }

    // Popover de nota al pie
    [ObservableProperty] private bool _isFootnotePopupOpen;
    [ObservableProperty] private string _footnoteTitle = "";
    [ObservableProperty] private string _footnoteBody = "";
    [ObservableProperty] private bool _canJumpToFootnoteTarget;
    private int _footnoteTargetChapter = -1;
    private string? _footnoteTargetFragment;
    public Func<double>? ReadCurrentScrollOffset { get; set; }

    public void PushJumpLocation(double currentScrollOffsetY)
    {
        _jumpHistory.Push(new EpubJumpLocation(CurrentChapterIndex, CurrentPageInChapter, currentScrollOffsetY, CurrentChapterTitle));
        OnPropertyChanged(nameof(CanJumpBack));
        OnPropertyChanged(nameof(JumpBackTooltip));
    }

    [RelayCommand]
    public void JumpBack()
    {
        if (_jumpHistory.Count == 0) return;
        CloseFootnotePopup();
        var target = _jumpHistory.Pop();
        OnPropertyChanged(nameof(CanJumpBack));
        OnPropertyChanged(nameof(JumpBackTooltip));

        if (target.ChapterIndex != CurrentChapterIndex)
            LoadChapter(target.ChapterIndex, goToLastPage: false);

        if (IsPaginatedMode)
        {
            CurrentPageInChapter = Math.Clamp(target.PageInChapter, 0, Math.Max(0, TotalPagesInChapter - 1));
            if (CurrentPageInChapter < _paginatedPages.Count)
                VisibleBlocks = _paginatedPages[CurrentPageInChapter];
            UpdateStatus();
            ContentUpdated?.Invoke();
        }
        else
        {
            ScrollRestoreRequested?.Invoke(Math.Max(0, target.ScrollOffsetY));
        }
    }

    public void OpenFootnotePopup(string title, string body, int targetChapter, string? targetFragment)
    {
        FootnoteTitle = string.IsNullOrWhiteSpace(title) ? _loc["epub.footnoteTitle"] : title;
        FootnoteBody = body;
        _footnoteTargetChapter = targetChapter;
        _footnoteTargetFragment = targetFragment;
        CanJumpToFootnoteTarget = targetChapter >= 0 && targetChapter < _book.Chapters.Count;
        IsFootnotePopupOpen = true;
    }

    [RelayCommand]
    public void CloseFootnotePopup()
    {
        IsFootnotePopupOpen = false;
    }

    [RelayCommand]
    public void JumpToFootnoteTarget()
    {
        int ch = _footnoteTargetChapter;
        string? frag = _footnoteTargetFragment;
        CloseFootnotePopup();
        if (ch < 0 || ch >= _book.Chapters.Count) return;
        double offsetY = ReadCurrentScrollOffset?.Invoke() ?? 0;
        NavigateToInternalTarget(ch, frag, offsetY);
    }

    public void NavigateToInternalTarget(int targetChapterIndex, string? fragment, double currentScrollOffsetY)
    {
        if (targetChapterIndex < 0 || targetChapterIndex >= _book.Chapters.Count) return;
        CloseFootnotePopup();
        PushJumpLocation(currentScrollOffsetY);

        if (targetChapterIndex != CurrentChapterIndex)
            LoadChapter(targetChapterIndex, goToLastPage: false);

        int blockIdx = -1;
        if (!string.IsNullOrWhiteSpace(fragment))
        {
            for (int i = 0; i < _chapterBlocks.Count; i++)
            {
                var anchors = _chapterBlocks[i].AnchorIds;
                if (anchors is not null && anchors.Contains(fragment, StringComparer.OrdinalIgnoreCase))
                {
                    blockIdx = i;
                    break;
                }
            }
        }

        if (blockIdx >= 0)
        {
            if (IsPaginatedMode)
            {
                int page = FindPageForBlockIndex(blockIdx);
                CurrentPageInChapter = Math.Clamp(page, 0, Math.Max(0, TotalPagesInChapter - 1));
                if (CurrentPageInChapter < _paginatedPages.Count)
                    VisibleBlocks = _paginatedPages[CurrentPageInChapter];
                UpdateStatus();
                ContentUpdated?.Invoke();
            }
            else
            {
                ScrollToBlockRequested?.Invoke(blockIdx, null, 0);
            }
        }
        else if (!IsPaginatedMode)
        {
            ScrollRestoreRequested?.Invoke(0);
        }
    }

    private int FindPageForBlockIndex(int chapterBlockIndex)
    {
        if (chapterBlockIndex < 0 || chapterBlockIndex >= _chapterBlocks.Count) return 0;
        var target = _chapterBlocks[chapterBlockIndex];
        for (int p = 0; p < _paginatedPages.Count; p++)
        {
            var page = _paginatedPages[p];
            for (int b = 0; b < page.Count; b++)
            {
                if (ReferenceEquals(page[b], target))
                    return p;
            }
        }
        if (target.AnchorIds is { Count: > 0 })
        {
            for (int p = 0; p < _paginatedPages.Count; p++)
            {
                var page = _paginatedPages[p];
                for (int b = 0; b < page.Count; b++)
                {
                    if (page[b].AnchorIds is { Count: > 0 } pa &&
                        target.AnchorIds.Any(a => pa.Contains(a, StringComparer.OrdinalIgnoreCase)))
                    {
                        return p;
                    }
                }
            }
        }
        return 0;
    }

    public EpubReaderViewModel(
        EpubBook book,
        LibraryRepository libraryRepo,
        SettingsRepository settingsRepo,
        AppSettings settings,
        LocalizationService loc,
        int initialChapterIndex,
        Action onSessionChanged,
        EbookAnnotationRepository? annotationRepo = null,
        ITtsService? ttsService = null,
        DictionaryService? dictionaryService = null,
        EbookReaderSettings? ebookSettings = null,
        bool isNotInLibrary = false,
        LogService? logService = null)
    {
        _book = book;
        _libraryRepo = libraryRepo;
        _settingsRepo = settingsRepo;
        _annotationRepo = annotationRepo;
        _tts = ttsService;
        _dictionary = dictionaryService;
        _settings = settings;
        _ebookSettings = ebookSettings ?? EbookReaderSettings.FromDefaults(settings);
        _loc = loc;
        _onSessionChanged = onSessionChanged;
        _isNotInLibrary = isNotInLibrary;
        _logService = logService;

        foreach (var item in book.Toc)
            TocItems.Add(item);
        foreach (var font in EpubFontService.LoadFonts())
            AvailableFonts.Add(font);

        if (_tts is { IsSupported: true })
        {
            _ttsAllVoices.AddRange(_tts.GetVoices());
            RebuildTtsLanguages();
            RebuildTtsAudioOutputs();
            RebuildTtsSleepTimers();
            _tts.SpeakCompleted += OnTtsSpeakCompleted;
            _tts.IsLoadingChanged += OnTtsLoadingChanged;
            _tts.SpeechProgress += OnTtsSpeechProgress;
            UpdateTtsCapabilities();
        }

        TotalChapters = book.Chapters.Count;
        CurrentChapterIndex = TotalChapters > 0 ? Math.Clamp(initialChapterIndex, 0, TotalChapters - 1) : 0;

        _suppressOptionSave = true;
        TtsRate = Math.Clamp(_settings.TtsRate, -10, 10);
        TtsVolume = Math.Clamp(_settings.TtsVolume, 0, 100);
        TtsPitch = Math.Clamp(_settings.TtsPitch, -50, 50);
        TtsParagraphPauseMs = Math.Clamp(_settings.TtsParagraphPauseMs, 0, 1000);
        TtsAutoAdvanceChapter = _settings.TtsAutoAdvanceChapter;
        TtsHighlightParagraph = _settings.TtsHighlightParagraph;
        TtsAutoScroll = _settings.TtsAutoScroll;
        RebuildTtsTrackingModes();
        TtsTrackingModeIndex = Math.Clamp(_settings.TtsTrackingMode, 0, 2);
        TtsDimReadText = _settings.TtsDimReadText;
        if (TtsLanguages.Count > 0)
        {
            int lIdx = TtsLanguages.ToList().FindIndex(l => string.Equals(l.Code, _settings.TtsLanguageFilter, StringComparison.OrdinalIgnoreCase));
            TtsLanguageFilterIndex = lIdx >= 0 ? lIdx : 0;
        }
        RebuildFilteredTtsVoices(_settings.TtsVoiceName);
        if (TtsAudioOutputs.Count > 0)
        {
            int aIdx = TtsAudioOutputs.ToList().FindIndex(a => string.Equals(a.Id, _settings.TtsAudioOutputId, StringComparison.OrdinalIgnoreCase));
            TtsAudioOutputIndex = aIdx >= 0 ? aIdx : 0;
        }
        ReadingMode = _ebookSettings.ReadingMode;
        ReadingModeIndex = (int)ReadingMode;
        ThemeIndex = (int)_ebookSettings.Theme;
        FontChoiceIndex = EpubFontService.FindFontIndex(_ebookSettings.FontKey, AvailableFonts, _ebookSettings.FontFamily);
        JustifyText = _ebookSettings.Justify;
        BoldText = _ebookSettings.BoldText;
        CustomBgColor = Color.TryParse(_ebookSettings.CustomBg, out var cbg) ? cbg : Color.Parse("#FAF9F5");
        CustomFgColor = Color.TryParse(_ebookSettings.CustomFg, out var cfg) ? cfg : Color.Parse("#1F1F24");
        FontSize = Math.Clamp(_ebookSettings.FontSize, 12, 36);
        LineHeight = Math.Clamp(_ebookSettings.LineHeight, 1.2, 2.4);
        ParagraphSpacing = Math.Clamp(_ebookSettings.ParagraphSpacing, 0, 24);
        FirstLineIndent = Math.Clamp(_ebookSettings.FirstLineIndent, 0, 3.0);
        Hyphenation = _ebookSettings.Hyphenation;
        RespectPublisherCss = _ebookSettings.RespectPublisherCss;
        AvoidWidowsOrphans = _ebookSettings.AvoidWidowsOrphans;
        MaxAvailableColumnWidth = Math.Max(1200, Math.Ceiling(_ebookSettings.MaxWidth));
        MaxReadingWidth = Math.Clamp(_ebookSettings.MaxWidth, 480, 4000);
        MarginTop = Math.Clamp(_ebookSettings.MarginTop, 0, 140);
        MarginBottom = Math.Clamp(_ebookSettings.MarginBottom, 0, 140);
        MarginLeft = Math.Clamp(_ebookSettings.MarginLeft, 0, 180);
        MarginRight = Math.Clamp(_ebookSettings.MarginRight, 0, 180);
        TocWidth = Math.Clamp(_ebookSettings.TocWidth, 160, 1600);
        IsTocVisible = _ebookSettings.TocVisible;
        SidePanelTabIndex = Math.Clamp(_ebookSettings.SidePanelTabIndex, 0, 1);
        OnPropertyChanged(nameof(IsSideTocTab));
        OnPropertyChanged(nameof(IsSideAnnotationsTab));
        ClickToTurnPage = _ebookSettings.ClickToTurnPage;
        ShowHighlights = _ebookSettings.ShowHighlights;
        _suppressOptionSave = false;

        ApplyThemeBrushes();
        ApplyFontFamily();
        LoadAnnotations();
        LoadChapter(CurrentChapterIndex, goToLastPage: false);

        _loc.PropertyChanged += OnLocalizationChanged;
    }

    private void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed) return;
        UpdateStatus();
        RebuildTtsTrackingModes();
        if (_tts is { IsSupported: true })
        {
            RebuildTtsLanguages();
            RebuildTtsAudioOutputs();
            RebuildTtsSleepTimers();
        }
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

    public void UpdateViewportSize(double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        bool changed = !_hasMeasuredViewport || Math.Abs(_viewportWidth - width) > 4 || Math.Abs(_viewportHeight - height) > 4;
        _hasMeasuredViewport = true;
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
        UpdateBookmarkState();
    }

    private void UpdateAvailableColumnWidth()
    {
        if (!_hasMeasuredViewport)
        {
            double initialMax = Math.Max(1200, Math.Ceiling(_ebookSettings.MaxWidth));
            if (Math.Abs(MaxAvailableColumnWidth - initialMax) > 1)
                MaxAvailableColumnWidth = initialMax;
            OnPropertyChanged(nameof(EffectiveColumnWidth));
            OnPropertyChanged(nameof(ActivePanelWidth));
            return;
        }

        double scrollbarReserve = IsScrollMode ? 18 : 0;
        double nextMax = Math.Max(480, Math.Floor(_viewportWidth - MarginLeft - MarginRight - scrollbarReserve));
        _isUpdatingColumnLimit = true;
        try
        {
            if (Math.Abs(MaxAvailableColumnWidth - nextMax) > 1)
                MaxAvailableColumnWidth = nextMax;

            double desiredWidth = Math.Clamp(_ebookSettings.MaxWidth, 480, Math.Max(480, nextMax));
            if (Math.Abs(MaxReadingWidth - desiredWidth) > 0.5)
                MaxReadingWidth = desiredWidth;
        }
        finally
        {
            _isUpdatingColumnLimit = false;
        }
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

        int hashIdx = item.Href.IndexOf('#');
        string fragment = hashIdx >= 0 && hashIdx < item.Href.Length - 1
            ? EpubBook.SafeUnescapeDataString(item.Href[(hashIdx + 1)..])
            : "";

        bool isSubItem = IsSubTocItem(TocItems, item);
        if (item.ChapterIndex != CurrentChapterIndex || (string.IsNullOrEmpty(fragment) && !isSubItem))
            GoToChapter(item.ChapterIndex);

        if (string.IsNullOrEmpty(fragment) && !isSubItem)
            return;

        int targetBlock = FindTocTargetBlockIndex(fragment, item.Title);
        if (targetBlock >= 0)
            NavigateToChapterBlock(item.ChapterIndex, targetBlock, item.Title);
        else if (item.ChapterIndex == CurrentChapterIndex)
            GoToChapter(item.ChapterIndex);
    }

    private static bool IsSubTocItem(IEnumerable<EpubTocItem> roots, EpubTocItem target)
    {
        foreach (var root in roots)
        {
            if (ReferenceEquals(root, target)) return false;
            if (ContainsDescendant(root.Children, target)) return true;
        }
        return false;
    }

    private static bool ContainsDescendant(IEnumerable<EpubTocItem> items, EpubTocItem target)
    {
        foreach (var item in items)
        {
            if (ReferenceEquals(item, target) || ContainsDescendant(item.Children, target))
                return true;
        }
        return false;
    }

    private int FindTocTargetBlockIndex(string fragment, string title)
    {
        if (!string.IsNullOrEmpty(fragment))
        {
            for (int i = 0; i < _chapterBlocks.Count; i++)
            {
                var anchors = _chapterBlocks[i].AnchorIds;
                if (anchors is not null && anchors.Contains(fragment, StringComparer.OrdinalIgnoreCase))
                    return i;
            }
        }

        string needle = title.Trim();
        if (string.IsNullOrEmpty(needle)) return -1;

        for (int i = 0; i < _chapterBlocks.Count; i++)
        {
            var blk = _chapterBlocks[i];
            if (blk.Kind is EpubBlockKind.Heading1 or EpubBlockKind.Heading2 or EpubBlockKind.Heading3 &&
                string.Equals(ExtractPlainText(blk), needle, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        for (int i = 0; i < _chapterBlocks.Count; i++)
        {
            if (string.Equals(ExtractPlainText(_chapterBlocks[i]), needle, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        for (int i = 0; i < _chapterBlocks.Count; i++)
        {
            var blk = _chapterBlocks[i];
            if (blk.Kind is EpubBlockKind.Heading1 or EpubBlockKind.Heading2 or EpubBlockKind.Heading3 &&
                ExtractPlainText(blk).Contains(needle, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return -1;
    }

    internal string? GetChapterBlockPlainText(int blockIndex)
        => blockIndex >= 0 && blockIndex < _chapterBlocks.Count ? ExtractPlainText(_chapterBlocks[blockIndex]) : null;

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
            PageHeightMeasurer,
            avoidWidowsOrphans: EffectiveAvoidWidowsOrphans);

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
    private void ToggleMetadata()
    {
        if (!HasMetadata) return;
        IsMetadataOpen = !IsMetadataOpen;
    }

    [RelayCommand]
    public void CloseMetadata() => IsMetadataOpen = false;

    public void LookupWord(string word)
    {
        string clean = word.Trim();
        DictionaryQuery = clean;
        IsDictionaryOpen = true;
        OnPropertyChanged(nameof(HasDictionaries));
        _ = ExecuteDictionaryLookupAsync(clean);
    }

    [RelayCommand]
    private Task SearchDictionaryAsync() => ExecuteDictionaryLookupAsync(DictionaryQuery);

    [RelayCommand]
    private void RefreshDictionaries()
    {
        _dictionary?.RefreshDictionaries();
        OnPropertyChanged(nameof(HasDictionaries));
        _ = ExecuteDictionaryLookupAsync(DictionaryQuery);
    }

    [RelayCommand]
    private void OpenDictionariesFolder()
    {
        try
        {
            string dir = DictionaryService.GetPreferredDictionariesFolder();
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logService?.Warn("Dictionary", $"Error abriendo carpeta de diccionarios: {ex.Message}");
        }
    }

    [RelayCommand]
    private void SpeakDictionaryWord()
    {
        if (_tts is not { IsSupported: true } || string.IsNullOrWhiteSpace(DictionaryQuery))
            return;

        string? voiceId = TtsVoiceIndex >= 0 && TtsVoiceIndex < TtsVoices.Count ? TtsVoices[TtsVoiceIndex].Id : null;
        string? audioId = TtsAudioOutputIndex >= 0 && TtsAudioOutputIndex < TtsAudioOutputs.Count ? TtsAudioOutputs[TtsAudioOutputIndex].Id : null;
        _tts.Speak(DictionaryQuery.Trim(), voiceId, TtsRate, TtsVolume, TtsPitch, audioId);
    }

    [RelayCommand]
    private void CloseDictionary() => IsDictionaryOpen = false;

    private async Task ExecuteDictionaryLookupAsync(string rawWord)
    {
        string q = rawWord.Trim();
        DictionaryResults.Clear();
        OnPropertyChanged(nameof(HasDictionaryNoResults));

        if (_dictionary is null || !HasDictionaries || string.IsNullOrWhiteSpace(q))
            return;

        IsDictionarySearching = true;
        OnPropertyChanged(nameof(HasDictionaryNoResults));
        try
        {
            var found = await Task.Run(() => _dictionary.Lookup(q));
            if (!string.Equals(DictionaryQuery.Trim(), q, StringComparison.Ordinal))
                return;
            foreach (var r in found)
                DictionaryResults.Add(r);
        }
        catch (Exception ex)
        {
            _logService?.Warn("Dictionary", $"Error buscando '{q}': {ex.Message}");
        }
        finally
        {
            IsDictionarySearching = false;
            OnPropertyChanged(nameof(HasDictionaryNoResults));
        }
    }

    [RelayCommand]
    public void ToggleToc() => IsTocVisible = !IsTocVisible;

    [RelayCommand]
    public void ToggleOptions() => IsOptionsOpen = !IsOptionsOpen;

    [RelayCommand]
    public void ToggleJustify() => JustifyText = !JustifyText;

    [RelayCommand]
    public void ToggleClickToTurnPage() => ClickToTurnPage = !ClickToTurnPage;

    private void SaveBookOptions()
    {
        if (_disposed || _suppressOptionSave || IsNotInLibrary) return;
        _libraryRepo.SaveEbookSettings(BookPath, _ebookSettings);
    }

    [RelayCommand]
    private void AddToLibrary()
    {
        if (!IsNotInLibrary) return;
        var comicImg = ComicImageSettings.FromDefaults(_settings);
        _libraryRepo.TouchOpened(BookPath, TotalChapters, comicImg, _book.Metadata);
        _libraryRepo.SaveEbookSettings(BookPath, _ebookSettings);
        _libraryRepo.UpdateProgress(BookPath, CurrentChapterIndex, TotalChapters);
        var cover = _book.GetOrRenderCoverBytes();
        if (cover is { Length: > 0 })
            _libraryRepo.UpdateCoverIfMissing(BookPath, cover);
        IsNotInLibrary = false;
        AddedToLibrary?.Invoke();
        ShowHud(_loc["library.addedToLibrary"], force: true);
    }

    partial void OnClickToTurnPageChanged(bool value)
    {
        if (_suppressOptionSave) return;
        _ebookSettings.ClickToTurnPage = value;
        SaveBookOptions();
    }

    [RelayCommand]
    public void ToggleShowHighlights() => ShowHighlights = !ShowHighlights;

    partial void OnShowHighlightsChanged(bool value)
    {
        if (!_suppressOptionSave)
        {
            _ebookSettings.ShowHighlights = value;
            SaveBookOptions();
        }
        ContentUpdated?.Invoke();
    }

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

    [RelayCommand]
    private void OpenFolderInExplorer() => OpenFolderInExplorerRequested?.Invoke(BookPath);

    public void SetProgressRatio(double ratio)
    {
        if (TotalChapters <= 0) return;
        double clamped = Math.Clamp(ratio, 0, 1);
        int ch = Math.Clamp((int)Math.Round(clamped * Math.Max(0, TotalChapters - 1)), 0, TotalChapters - 1);
        GoToChapter(ch);
    }

    public void SetTocWidth(double width, bool persist)
    {
        double maxW = _viewportWidth > 0 ? Math.Max(400, _viewportWidth + TocWidth - 200) : 1600;
        double clamped = Math.Clamp(width, 160, maxW);
        TocWidth = clamped;
        _ebookSettings.TocWidth = clamped;
        if (persist)
            SaveBookOptions();
    }

    partial void OnReadingModeIndexChanged(int value)
    {
        if (value < 0 || value > 1) return;
        var mode = value == 1 ? EpubReadingMode.Paginated : EpubReadingMode.Scroll;
        ReadingMode = mode;
        OnPropertyChanged(nameof(IsScrollMode));
        OnPropertyChanged(nameof(IsPaginatedMode));
        UpdateAvailableColumnWidth();

        if (!_suppressOptionSave)
        {
            _ebookSettings.ReadingMode = mode;
            SaveBookOptions();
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
        if (value < 0 || value > 3) return;
        var theme = (EpubTheme)Math.Clamp(value, 0, 3);
        OnPropertyChanged(nameof(IsCustomTheme));
        if (!_suppressOptionSave)
        {
            _ebookSettings.Theme = theme;
            SaveBookOptions();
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
            _ebookSettings.FontKey = choice.Key;
            SaveBookOptions();
        }
        ApplyFontFamily();
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnJustifyTextChanged(bool value)
    {
        if (!_suppressOptionSave)
        {
            _ebookSettings.Justify = value;
            SaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnBoldTextChanged(bool value)
    {
        OnPropertyChanged(nameof(BaseTextWeight));
        OnPropertyChanged(nameof(Heading3Weight));
        OnPropertyChanged(nameof(TableHeaderWeight));
        if (!_suppressOptionSave)
        {
            _ebookSettings.BoldText = value;
            SaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnCustomBgColorChanged(Color value)
    {
        string hex = $"#{value.R:X2}{value.G:X2}{value.B:X2}";
        if (!_suppressOptionSave)
        {
            _ebookSettings.CustomBg = hex;
            SaveBookOptions();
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
            _ebookSettings.CustomFg = hex;
            SaveBookOptions();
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
            _ebookSettings.FontSize = clamped;
            SaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnLineHeightChanged(double value)
    {
        double clamped = Math.Round(Math.Clamp(value, 1.2, 2.4), 2);
        if (!_suppressOptionSave)
        {
            _ebookSettings.LineHeight = clamped;
            SaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnParagraphSpacingChanged(double value)
    {
        double clamped = Math.Round(Math.Clamp(value, 0, 24), 1);
        if (!_suppressOptionSave)
        {
            _ebookSettings.ParagraphSpacing = clamped;
            SaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnFirstLineIndentChanged(double value)
    {
        double clamped = Math.Round(Math.Clamp(value, 0, 3.0), 2);
        if (!_suppressOptionSave)
        {
            _ebookSettings.FirstLineIndent = clamped;
            SaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnHyphenationChanged(bool value)
    {
        if (!_suppressOptionSave)
        {
            _ebookSettings.Hyphenation = value;
            SaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnRespectPublisherCssChanged(bool value)
    {
        if (!_suppressOptionSave)
        {
            _ebookSettings.RespectPublisherCss = value;
            SaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    partial void OnAvoidWidowsOrphansChanged(bool value)
    {
        if (!_suppressOptionSave)
        {
            _ebookSettings.AvoidWidowsOrphans = value;
            SaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
        else ContentUpdated?.Invoke();
    }

    [RelayCommand]
    private void ResetAllOptions()
    {
        var defaults = EbookReaderSettings.FromDefaults(_settings);
        _suppressOptionSave = true;
        try
        {
            ReadingModeIndex = defaults.ReadingMode == EpubReadingMode.Paginated ? 1 : 0;
            ReadingMode = defaults.ReadingMode;
            OnPropertyChanged(nameof(IsScrollMode));
            OnPropertyChanged(nameof(IsPaginatedMode));
            ThemeIndex = (int)defaults.Theme;
            FontChoiceIndex = EpubFontService.FindFontIndex(defaults.FontKey, AvailableFonts, defaults.FontFamily);
            JustifyText = defaults.Justify;
            BoldText = defaults.BoldText;
            CustomBgColor = Color.TryParse(defaults.CustomBg, out var cbg) ? cbg : Color.Parse("#FAF9F5");
            CustomFgColor = Color.TryParse(defaults.CustomFg, out var cfg) ? cfg : Color.Parse("#1F1F24");
            FontSize = defaults.FontSize;
            LineHeight = defaults.LineHeight;
            MaxReadingWidth = Math.Clamp(defaults.MaxWidth, 480, Math.Max(480, MaxAvailableColumnWidth));
            MarginTop = defaults.MarginTop;
            MarginBottom = defaults.MarginBottom;
            MarginLeft = defaults.MarginLeft;
            MarginRight = defaults.MarginRight;
            ParagraphSpacing = defaults.ParagraphSpacing;
            FirstLineIndent = defaults.FirstLineIndent;
            Hyphenation = defaults.Hyphenation;
            AvoidWidowsOrphans = defaults.AvoidWidowsOrphans;
            RespectPublisherCss = defaults.RespectPublisherCss;

            _ebookSettings.ReadingMode = defaults.ReadingMode;
            _ebookSettings.Theme = defaults.Theme;
            _ebookSettings.FontFamily = defaults.FontFamily;
            _ebookSettings.FontKey = defaults.FontKey;
            _ebookSettings.Justify = defaults.Justify;
            _ebookSettings.BoldText = defaults.BoldText;
            _ebookSettings.CustomBg = defaults.CustomBg;
            _ebookSettings.CustomFg = defaults.CustomFg;
            _ebookSettings.FontSize = defaults.FontSize;
            _ebookSettings.LineHeight = defaults.LineHeight;
            _ebookSettings.MaxWidth = defaults.MaxWidth;
            _ebookSettings.MarginTop = defaults.MarginTop;
            _ebookSettings.MarginBottom = defaults.MarginBottom;
            _ebookSettings.MarginLeft = defaults.MarginLeft;
            _ebookSettings.MarginRight = defaults.MarginRight;
            _ebookSettings.ParagraphSpacing = defaults.ParagraphSpacing;
            _ebookSettings.FirstLineIndent = defaults.FirstLineIndent;
            _ebookSettings.Hyphenation = defaults.Hyphenation;
            _ebookSettings.AvoidWidowsOrphans = defaults.AvoidWidowsOrphans;
            _ebookSettings.RespectPublisherCss = defaults.RespectPublisherCss;
        }
        finally
        {
            _suppressOptionSave = false;
        }

        ApplyThemeBrushes();
        ApplyFontFamily();
        UpdateAvailableColumnWidth();
        SaveBookOptions();

        if (IsPaginatedMode)
        {
            RebuildPagination(keepRatio: true);
        }
        else
        {
            VisibleBlocks = _chapterBlocks;
            UpdateStatus();
            NotifyLayoutMetricsChanged();
            ContentUpdated?.Invoke();
        }
    }

    partial void OnIsTocVisibleChanged(bool value)
    {
        if (!_suppressOptionSave)
        {
            _ebookSettings.TocVisible = value;
            SaveBookOptions();
        }
    }

    partial void OnSidePanelTabIndexChanged(int value)
    {
        int clamped = Math.Clamp(value, 0, 1);
        OnPropertyChanged(nameof(IsSideTocTab));
        OnPropertyChanged(nameof(IsSideAnnotationsTab));
        if (!_suppressOptionSave)
        {
            _ebookSettings.SidePanelTabIndex = clamped;
            SaveBookOptions();
        }
    }

    partial void OnMaxReadingWidthChanged(double value)
    {
        double clamped = Math.Round(Math.Clamp(value, 480, 4000), 0);
        OnPropertyChanged(nameof(EffectiveColumnWidth));
        OnPropertyChanged(nameof(ActivePanelWidth));
        if (!_suppressOptionSave && !_isUpdatingColumnLimit)
        {
            _ebookSettings.MaxWidth = clamped;
            SaveBookOptions();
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
            _ebookSettings.MarginTop = clamped;
            SaveBookOptions();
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
            _ebookSettings.MarginBottom = clamped;
            SaveBookOptions();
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
            _ebookSettings.MarginLeft = clamped;
            SaveBookOptions();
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
            _ebookSettings.MarginRight = clamped;
            SaveBookOptions();
        }
        if (IsPaginatedMode) RebuildPagination(keepRatio: true);
    }

    private void ApplyThemeBrushes()
    {
        switch ((EpubTheme)Math.Clamp(ThemeIndex, 0, 3))
        {
            case EpubTheme.Light:
                PageBgBrush = new ImmutableSolidColorBrush(Color.Parse("#FAF9F5"));
                PageTextBrush = new ImmutableSolidColorBrush(Color.Parse("#1F1F24"));
                PageMutedBrush = new ImmutableSolidColorBrush(Color.Parse("#606070"));
                PageQuoteBgBrush = new ImmutableSolidColorBrush(Color.Parse("#EFECE4"));
                break;
            case EpubTheme.Sepia:
                PageBgBrush = new ImmutableSolidColorBrush(Color.Parse("#F4ECD8"));
                PageTextBrush = new ImmutableSolidColorBrush(Color.Parse("#3B2F23"));
                PageMutedBrush = new ImmutableSolidColorBrush(Color.Parse("#7A6752"));
                PageQuoteBgBrush = new ImmutableSolidColorBrush(Color.Parse("#EADEC3"));
                break;
            case EpubTheme.Custom:
                PageBgBrush = new ImmutableSolidColorBrush(CustomBgColor);
                PageTextBrush = new ImmutableSolidColorBrush(CustomFgColor);
                PageMutedBrush = new ImmutableSolidColorBrush(BlendColor(CustomFgColor, CustomBgColor, 0.55));
                PageQuoteBgBrush = new ImmutableSolidColorBrush(BlendColor(CustomFgColor, CustomBgColor, 0.08));
                break;
            default:
                PageBgBrush = new ImmutableSolidColorBrush(Color.Parse("#12121A"));
                PageTextBrush = new ImmutableSolidColorBrush(Color.Parse("#E6E6F0"));
                PageMutedBrush = new ImmutableSolidColorBrush(Color.Parse("#9494B0"));
                PageQuoteBgBrush = new ImmutableSolidColorBrush(Color.Parse("#1B1B2B"));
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
            ReaderFontFamily = EpubFontService.ResolveFontFamily(_ebookSettings.FontKey, AvailableFonts, _ebookSettings.FontFamily);
    }

    public void ShowHud(string message, bool force = false)
    {
        if (_disposed || (!force && !IsFullscreen && !BarsHidden)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            HudMessage = message;
            IsHudVisible = true;
            try { _hudCts?.Cancel(); } catch { }
            try { _hudCts?.Dispose(); } catch { }
            _hudCts = new CancellationTokenSource();
            var ct = _hudCts.Token;
            _ = Task.Delay(1600, ct).ContinueWith(_ =>
            {
                if (!ct.IsCancellationRequested && !_disposed)
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!ct.IsCancellationRequested && !_disposed)
                            IsHudVisible = false;
                    });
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
            catch (Exception ex)
            {
                _logService?.Warn("EPUB", $"Error guardando progreso: {ex.Message}");
            }
        }, ct);
    }

    public void SaveProgressNow()
    {
        if (_disposed || TotalChapters == 0) return;
        if (!IsNotInLibrary)
            _libraryRepo.UpdateProgress(BookPath, CurrentChapterIndex, TotalChapters);
        _onSessionChanged();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _loc.PropertyChanged -= OnLocalizationChanged;
        if (_tts is not null)
        {
            _tts.SpeakCompleted -= OnTtsSpeakCompleted;
            _tts.IsLoadingChanged -= OnTtsLoadingChanged;
            _tts.SpeechProgress -= OnTtsSpeechProgress;
            _tts.Stop();
        }
        CancelTtsPauseDelay();
        if (_ttsSleepTimer is not null)
        {
            _ttsSleepTimer.Stop();
            _ttsSleepTimer.Tick -= OnSleepTimerTick;
            _ttsSleepTimer = null;
        }
        if (_searchCts is not null)
        {
            try { _searchCts.Cancel(); } catch { }
            try { _searchCts.Dispose(); } catch { }
            _searchCts = null;
        }
        if (_hudCts is not null)
        {
            try { _hudCts.Cancel(); } catch { }
            try { _hudCts.Dispose(); } catch { }
            _hudCts = null;
        }
        if (_saveDebounceCts is not null)
        {
            try { _saveDebounceCts.Cancel(); } catch { }
            try { _saveDebounceCts.Dispose(); } catch { }
            _saveDebounceCts = null;
        }
        _book.Dispose();
    }

    // ═══════════════════════════════════════════════════════════════
    // MARCADORES, SUBRAYADOS Y NOTAS
    // ═══════════════════════════════════════════════════════════════

    private void LoadAnnotations()
    {
        if (_annotationRepo is null) return;
        Bookmarks.Clear();
        foreach (var b in _annotationRepo.GetBookmarks(BookPath))
            Bookmarks.Add(b);
        Highlights.Clear();
        foreach (var h in _annotationRepo.GetHighlights(BookPath))
            Highlights.Add(h);
        UpdateBookmarkState();
    }

    private void UpdateBookmarkState()
    {
        IsCurrentPageBookmarked = Bookmarks.Any(b =>
            b.ChapterIndex == CurrentChapterIndex &&
            (!IsPaginatedMode || b.PageInChapter == CurrentPageInChapter));
    }

    [RelayCommand]
    private void SelectSidePanelTab(string tabIdx)
    {
        if (int.TryParse(tabIdx, out int idx))
        {
            SidePanelTabIndex = Math.Clamp(idx, 0, 1);
            OnPropertyChanged(nameof(IsSideTocTab));
            OnPropertyChanged(nameof(IsSideAnnotationsTab));
        }
    }

    [RelayCommand]
    public void OpenAnnotationsPanel()
    {
        SidePanelTabIndex = 1;
        OnPropertyChanged(nameof(IsSideTocTab));
        OnPropertyChanged(nameof(IsSideAnnotationsTab));
        IsTocVisible = true;
    }

    [RelayCommand]
    public void ToggleBookmarkCurrentPage()
    {
        if (_annotationRepo is null || TotalChapters == 0) return;

        var existing = Bookmarks.FirstOrDefault(b =>
            b.ChapterIndex == CurrentChapterIndex &&
            (!IsPaginatedMode || b.PageInChapter == CurrentPageInChapter));

        if (existing is not null)
        {
            _annotationRepo.DeleteBookmark(existing.Id);
            Bookmarks.Remove(existing);
            IsCurrentPageBookmarked = false;
            ShowHud(_loc["epub.bookmarkRemoved"], force: true);
            return;
        }

        string preview = BuildCurrentPagePreview();
        string title = string.IsNullOrWhiteSpace(preview)
            ? $"{CurrentChapterTitle} · Pág. {CurrentPageInChapter + 1}"
            : $"{CurrentChapterTitle} — {preview}";
        var added = _annotationRepo.AddBookmark(BookPath, CurrentChapterIndex, CurrentPageInChapter, title);
        Bookmarks.Add(added);
        IsCurrentPageBookmarked = true;
        ShowHud(_loc["epub.bookmarkAdded"], force: true);
    }

    private string BuildCurrentPagePreview()
    {
        foreach (var blk in VisibleBlocks)
        {
            var txt = ExtractPlainText(blk);
            if (!string.IsNullOrWhiteSpace(txt))
                return txt.Length > 48 ? txt[..48].TrimEnd() + "…" : txt;
        }
        return "";
    }

    public int GetChapterBlockIndex(EpubContentBlock visibleBlock)
    {
        for (int i = 0; i < _chapterBlocks.Count; i++)
        {
            if (ReferenceEquals(_chapterBlocks[i], visibleBlock))
                return i;
        }

        string needle = ExtractPlainText(visibleBlock);
        if (string.IsNullOrEmpty(needle)) return -1;
        for (int i = 0; i < _chapterBlocks.Count; i++)
        {
            if (ExtractPlainText(_chapterBlocks[i]).Contains(needle, StringComparison.Ordinal))
                return i;
        }
        return -1;
    }

    public EbookHighlightEntry? AddHighlight(int chapterBlockIndex, int startChar, int endChar, string colorHex, string selectedText, string note = "")
    {
        if (_annotationRepo is null || string.IsNullOrWhiteSpace(selectedText)) return null;
        var entry = _annotationRepo.AddHighlight(
            BookPath,
            CurrentChapterIndex,
            chapterBlockIndex,
            startChar,
            endChar,
            colorHex,
            selectedText.Trim(),
            note.Trim());
        Highlights.Add(entry);
        if (!ShowHighlights)
            ShowHighlights = true;
        else
            ContentUpdated?.Invoke();
        return entry;
    }

    public void UpdateHighlightNote(long id, string note)
    {
        if (_annotationRepo is null) return;
        _annotationRepo.UpdateHighlightNote(id, note.Trim());
        for (int i = 0; i < Highlights.Count; i++)
        {
            if (Highlights[i].Id == id)
            {
                Highlights[i] = Highlights[i] with { Note = note.Trim() };
                break;
            }
        }
    }

    [RelayCommand]
    private void DeleteBookmark(EbookBookmarkEntry? entry)
    {
        if (entry is null || _annotationRepo is null) return;
        _annotationRepo.DeleteBookmark(entry.Id);
        Bookmarks.Remove(entry);
        UpdateBookmarkState();
    }

    [RelayCommand]
    private void DeleteHighlight(EbookHighlightEntry? entry)
    {
        if (entry is null || _annotationRepo is null) return;
        _annotationRepo.DeleteHighlight(entry.Id);
        Highlights.Remove(entry);
        ContentUpdated?.Invoke();
    }

    [RelayCommand]
    private void GoToBookmark(EbookBookmarkEntry? entry)
    {
        if (entry is null) return;
        if (entry.ChapterIndex != CurrentChapterIndex)
            GoToChapter(entry.ChapterIndex);

        if (IsPaginatedMode && entry.PageInChapter >= 0 && entry.PageInChapter < TotalPagesInChapter)
        {
            CurrentPageInChapter = entry.PageInChapter;
            VisibleBlocks = _paginatedPages[CurrentPageInChapter];
            UpdateStatus();
            NotifyLayoutMetricsChanged();
            ContentUpdated?.Invoke();
        }
    }

    [RelayCommand]
    private void GoToHighlight(EbookHighlightEntry? entry)
    {
        if (entry is null) return;
        NavigateToChapterBlock(entry.ChapterIndex, entry.BlockIndex, entry.SelectedText, entry.StartChar, forceRender: false);
    }

    // ═══════════════════════════════════════════════════════════════
    // BÚSQUEDA DE TEXTO EN EL LIBRO (Ctrl+F, no case sensitive por defecto)
    // ═══════════════════════════════════════════════════════════════

    [RelayCommand]
    public void OpenSearch() => IsSearchOpen = true;

    [RelayCommand]
    public void CloseSearch()
    {
        IsSearchOpen = false;
        ContentUpdated?.Invoke();
    }

    partial void OnSearchQueryChanged(string value) => RebuildSearchMatches();
    partial void OnSearchCaseSensitiveChanged(bool value) => RebuildSearchMatches();

    private void RebuildSearchMatches()
    {
        if (_searchCts is not null)
        {
            try { _searchCts.Cancel(); } catch { }
            try { _searchCts.Dispose(); } catch { }
            _searchCts = null;
        }

        string needle = SearchQuery;
        bool caseSensitive = SearchCaseSensitive;

        if (_disposed || string.IsNullOrWhiteSpace(needle) || TotalChapters == 0)
        {
            SearchMatches.Clear();
            CurrentSearchMatchIndex = -1;
            _pendingSearchTask = Task.CompletedTask;
            OnPropertyChanged(nameof(SearchCounterText));
            OnPropertyChanged(nameof(ActiveSearchMatch));
            ContentUpdated?.Invoke();
            return;
        }

        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var ct = cts.Token;
        int totalChapters = TotalChapters;
        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        _pendingSearchTask = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
                var results = new List<EpubSearchMatch>();

                for (int ch = 0; ch < totalChapters; ch++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (_disposed || results.Count >= MaxSearchMatches) break;

                    var blocks = _book.ReadChapterBlocks(ch);
                    string chTitle = _book.Chapters[ch].Title;
                    for (int b = 0; b < blocks.Count; b++)
                    {
                        if (results.Count >= MaxSearchMatches) break;
                        string plain = ExtractPlainText(blocks[b]);
                        if (string.IsNullOrEmpty(plain)) continue;

                        int pos = 0;
                        while ((pos = plain.IndexOf(needle, pos, comparison)) >= 0)
                        {
                            int previewStart = Math.Max(0, pos - 24);
                            int previewLen = Math.Min(plain.Length - previewStart, needle.Length + 48);
                            string preview = plain.Substring(previewStart, previewLen).Trim();
                            results.Add(new EpubSearchMatch(ch, b, pos, needle.Length, preview, chTitle));
                            if (results.Count >= MaxSearchMatches) break;
                            pos += Math.Max(1, needle.Length);
                        }
                    }
                }

                if (ct.IsCancellationRequested || _disposed) return;

                void ApplyResults()
                {
                    if (ct.IsCancellationRequested || _disposed) return;
                    SearchMatches.Clear();
                    foreach (var m in results)
                        SearchMatches.Add(m);

                    if (SearchMatches.Count > 0)
                    {
                        int firstInOrAfter = results.FindIndex(m => m.ChapterIndex >= CurrentChapterIndex);
                        CurrentSearchMatchIndex = firstInOrAfter >= 0 ? firstInOrAfter : 0;
                        NavigateToSearchMatch(SearchMatches[CurrentSearchMatchIndex]);
                    }
                    else
                    {
                        CurrentSearchMatchIndex = -1;
                        ContentUpdated?.Invoke();
                    }

                    OnPropertyChanged(nameof(SearchCounterText));
                    OnPropertyChanged(nameof(ActiveSearchMatch));
                }

                if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
                    Dispatcher.UIThread.Post(ApplyResults);
                else
                    ApplyResults();
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) when (_disposed) { }
            catch (Exception ex)
            {
                _logService?.Warn("EPUB", $"Error buscando en el libro: {ex.Message}");
            }
        }, ct);
    }

    [RelayCommand]
    public void FindNext()
    {
        if (SearchMatches.Count == 0) return;
        CurrentSearchMatchIndex = (CurrentSearchMatchIndex + 1) % SearchMatches.Count;
        OnPropertyChanged(nameof(SearchCounterText));
        OnPropertyChanged(nameof(ActiveSearchMatch));
        NavigateToSearchMatch(SearchMatches[CurrentSearchMatchIndex]);
    }

    [RelayCommand]
    public void FindPrev()
    {
        if (SearchMatches.Count == 0) return;
        CurrentSearchMatchIndex = (CurrentSearchMatchIndex - 1 + SearchMatches.Count) % SearchMatches.Count;
        OnPropertyChanged(nameof(SearchCounterText));
        OnPropertyChanged(nameof(ActiveSearchMatch));
        NavigateToSearchMatch(SearchMatches[CurrentSearchMatchIndex]);
    }

    private void NavigateToSearchMatch(EpubSearchMatch match)
    {
        NavigateToChapterBlock(match.ChapterIndex, match.BlockIndex, SearchQuery, match.StartChar, forceRender: true);
    }

    private void NavigateToChapterBlock(int chapterIndex, int blockIndex, string? fallbackText, int startChar = -1, bool forceRender = true)
    {
        bool chapterChanged = chapterIndex != CurrentChapterIndex;
        if (chapterChanged)
            GoToChapter(chapterIndex);

        if (IsPaginatedMode)
        {
            if (blockIndex >= 0 && blockIndex < _chapterBlocks.Count)
            {
                var targetBlock = _chapterBlocks[blockIndex];
                string targetText = !string.IsNullOrEmpty(fallbackText) ? fallbackText : ExtractPlainText(targetBlock);
                var comparison = SearchCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

                int foundPage = -1;
                for (int p = 0; p < _paginatedPages.Count; p++)
                {
                    if (_paginatedPages[p].Any(b => ReferenceEquals(b, targetBlock)))
                    {
                        foundPage = p;
                        break;
                    }
                }

                if (foundPage < 0 && !string.IsNullOrEmpty(targetText))
                {
                    for (int p = 0; p < _paginatedPages.Count; p++)
                    {
                        if (_paginatedPages[p].Any(b => ExtractPlainText(b).Contains(targetText, comparison)))
                        {
                            foundPage = p;
                            break;
                        }
                    }
                }

                if (foundPage >= 0 && foundPage < TotalPagesInChapter)
                {
                    CurrentPageInChapter = foundPage;
                    VisibleBlocks = _paginatedPages[CurrentPageInChapter];
                    UpdateStatus();
                    NotifyLayoutMetricsChanged();
                }
            }

            if (!chapterChanged || forceRender)
                ContentUpdated?.Invoke();
            return;
        }

        int resolvedBlockIndex = blockIndex;
        if ((resolvedBlockIndex < 0 || resolvedBlockIndex >= _chapterBlocks.Count) && !string.IsNullOrWhiteSpace(fallbackText))
        {
            for (int i = 0; i < _chapterBlocks.Count; i++)
            {
                if (ExtractPlainText(_chapterBlocks[i]).Contains(fallbackText, StringComparison.OrdinalIgnoreCase))
                {
                    resolvedBlockIndex = i;
                    break;
                }
            }
        }

        if (!chapterChanged && forceRender)
            ContentUpdated?.Invoke();

        if (resolvedBlockIndex >= 0)
            ScrollToBlockRequested?.Invoke(resolvedBlockIndex, fallbackText, startChar);
    }

    public static string ExtractPlainText(EpubContentBlock block)
    {
        if (block.Kind == EpubBlockKind.Table && block.TableRows is { Count: > 0 } rows)
        {
            var lines = new List<string>(rows.Count);
            foreach (var row in rows)
            {
                var cellTexts = row.Cells
                    .Select(c => string.Concat(c.Inlines.Select(s => s.Text)).Trim())
                    .Where(t => !string.IsNullOrEmpty(t));
                string line = string.Join(" | ", cellTexts);
                if (!string.IsNullOrEmpty(line))
                    lines.Add(line);
            }
            return string.Join("\n", lines);
        }
        if (block.Inlines.Count == 0) return "";
        return string.Concat(block.Inlines.Select(s => s.Text)).Trim();
    }

    // ═══════════════════════════════════════════════════════════════
    // TTS (LECTURA EN VOZ ALTA)
    // ═══════════════════════════════════════════════════════════════

    [RelayCommand]
    private void ToggleTtsBar()
    {
        if (!IsTtsSupported) return;
        IsTtsBarOpen = !IsTtsBarOpen;
        if (!IsTtsBarOpen)
        {
            IsTtsSettingsOpen = false;
            TtsStop();
        }
    }

    [RelayCommand]
    private void ToggleTtsSettings() => IsTtsSettingsOpen = !IsTtsSettingsOpen;

    [RelayCommand]
    public void RefreshTtsVoices()
    {
        if (_tts is not { IsSupported: true }) return;
        string? preferredId = TtsVoiceIndex >= 0 && TtsVoiceIndex < TtsVoices.Count
            ? TtsVoices[TtsVoiceIndex].Id
            : _settings.TtsVoiceName;

        _tts.RefreshVoices();
        _ttsAllVoices.Clear();
        _ttsAllVoices.AddRange(_tts.GetVoices());
        RebuildTtsLanguages();
        RebuildFilteredTtsVoices(preferredId);
        UpdateTtsCapabilities();
    }

    [RelayCommand]
    private void OpenTtsVoicesFolder()
    {
        try
        {
            string dir = PiperVoiceDiscovery.GetPreferredVoicesFolder();
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logService?.Warn("TTS", $"Error abriendo carpeta de voces: {ex.Message}");
        }
    }

    [RelayCommand]
    private void TtsPlayPause()
    {
        if (_tts is not { IsSupported: true }) return;

        if (IsTtsPlaying && !IsTtsPaused)
        {
            CancelTtsPauseDelay();
            _tts.Pause();
            IsTtsPaused = true;
            return;
        }

        if (IsTtsPlaying && IsTtsPaused)
        {
            _tts.Resume();
            IsTtsPaused = false;
            return;
        }

        StartSpeakingFromBlock(0);
    }

    [RelayCommand]
    public void TtsStop()
    {
        _ttsAdvancePending = false;
        CancelTtsPauseDelay();
        _ttsSleepTimer?.Stop();
        _tts?.Stop();
        IsTtsPlaying = false;
        IsTtsPaused = false;
        TtsActiveBlockIndex = -1;
        TtsActiveBlock = null;
        TtsWordStart = -1;
        TtsWordLength = 0;
        Interlocked.Increment(ref _ttsSpeakSerial);
        _ttsReadingChapterIndex = -1;
        _ttsReadingPages = [];
        _ttsReadingPageIndex = 0;
        _ttsReadingBlockIndex = -1;
        ContentUpdated?.Invoke();
    }

    [RelayCommand]
    private void TtsNextParagraph()
    {
        if (_tts is not { IsSupported: true }) return;
        if (IsTtsPlaying && _ttsReadingPages.Count > 0)
        {
            AdvanceTtsFromCurrent();
            return;
        }
        int start = TtsActiveBlockIndex >= 0 ? TtsActiveBlockIndex + 1 : 0;
        StartSpeakingFromBlock(start);
    }

    [RelayCommand]
    private void TtsPrevParagraph()
    {
        if (_tts is not { IsSupported: true }) return;
        if (IsTtsPlaying && _ttsReadingPages.Count > 0 && _ttsReadingPageIndex >= 0 && _ttsReadingPageIndex < _ttsReadingPages.Count)
        {
            var pageBlocks = _ttsReadingPages[_ttsReadingPageIndex];
            if (pageBlocks.Count == 0) return;
            for (int i = Math.Min(Math.Max(0, _ttsReadingBlockIndex - 1), pageBlocks.Count - 1); i >= 0; i--)
            {
                if (!string.IsNullOrWhiteSpace(ExtractPlainText(pageBlocks[i])))
                {
                    SpeakReadingBlock(_ttsReadingChapterIndex, _ttsReadingPages, _ttsReadingPageIndex, i);
                    return;
                }
            }
            return;
        }
        if (VisibleBlocks.Count == 0) return;
        int target = Math.Clamp(TtsActiveBlockIndex - 1, 0, VisibleBlocks.Count - 1);
        for (int i = target; i >= 0; i--)
        {
            if (!string.IsNullOrWhiteSpace(ExtractPlainText(VisibleBlocks[i])))
            {
                SpeakVisibleBlock(i);
                return;
            }
        }
    }

    [RelayCommand]
    private void ResetTtsSlider(string key)
    {
        switch (key)
        {
            case nameof(TtsRate): TtsRate = 0; break;
            case nameof(TtsVolume): TtsVolume = 100; break;
            case nameof(TtsPitch): TtsPitch = 0; break;
            case nameof(TtsParagraphPauseMs): TtsParagraphPauseMs = 0; break;
        }
    }

    public void PauseTtsIfSpeaking()
    {
        if (_tts is not { IsSupported: true } || !IsTtsPlaying || IsTtsPaused) return;
        CancelTtsPauseDelay();
        _tts.Pause();
        IsTtsPaused = true;
    }

    public (string? VoiceId, string VoiceDisplayName, int Rate, int Volume, int Pitch, int ParagraphPauseMs) GetCurrentTtsVoiceSnapshot()
    {
        var selected = TtsVoiceIndex >= 0 && TtsVoiceIndex < TtsVoices.Count ? TtsVoices[TtsVoiceIndex] : null;
        return (selected?.Id, selected?.DisplayName ?? "", TtsRate, TtsVolume, TtsPitch, TtsParagraphPauseMs);
    }

    public AudioExportDialogViewModel? CreateAudioExportViewModel(bool isWholeBook)
    {
        if (_tts is not { IsSupported: true }) return null;
        var snap = GetCurrentTtsVoiceSnapshot();
        return new AudioExportDialogViewModel(
            book: _book,
            tts: _tts,
            loc: _loc,
            isWholeBook: isWholeBook,
            currentChapterIndex: CurrentChapterIndex,
            voiceId: snap.VoiceId,
            voiceDisplayName: snap.VoiceDisplayName,
            rate: snap.Rate,
            volume: snap.Volume,
            pitch: snap.Pitch,
            paragraphPauseMs: snap.ParagraphPauseMs);
    }

    public void StartSpeakingFromSelection(int visibleBlockIndex, int startCharOffset)
    {
        if (_tts is not { IsSupported: true }) return;
        if (visibleBlockIndex >= 0 && visibleBlockIndex < VisibleBlocks.Count)
        {
            SpeakVisibleBlock(visibleBlockIndex, startCharOffset);
            return;
        }
        StartSpeakingFromBlock(0);
    }

    partial void OnTtsVoiceIndexChanged(int value)
    {
        if (_suppressOptionSave || value < 0 || value >= TtsVoices.Count) return;
        _settings.TtsVoiceName = TtsVoices[value].Id;
        _settingsRepo.Set(nameof(AppSettings.TtsVoiceName), _settings.TtsVoiceName);
        UpdateTtsCapabilities();
        if (IsTtsPlaying && !IsTtsPaused)
            RespeakCurrentTtsBlock();
    }

    partial void OnTtsRateChanged(int value)
    {
        if (_suppressOptionSave) return;
        _settings.TtsRate = Math.Clamp(value, -10, 10);
        _settingsRepo.Set(nameof(AppSettings.TtsRate), _settings.TtsRate);
        if (IsTtsPlaying && !IsTtsPaused)
            RespeakCurrentTtsBlock();
    }

    partial void OnTtsVolumeChanged(int value)
    {
        if (_suppressOptionSave) return;
        _settings.TtsVolume = Math.Clamp(value, 0, 100);
        _settingsRepo.Set(nameof(AppSettings.TtsVolume), _settings.TtsVolume);
        if (IsTtsPlaying && !IsTtsPaused)
            RespeakCurrentTtsBlock();
    }

    partial void OnTtsPitchChanged(int value)
    {
        if (_suppressOptionSave) return;
        _settings.TtsPitch = Math.Clamp(value, -50, 50);
        _settingsRepo.Set(nameof(AppSettings.TtsPitch), _settings.TtsPitch);
        if (IsTtsPlaying && !IsTtsPaused)
            RespeakCurrentTtsBlock();
    }

    partial void OnTtsLanguageFilterIndexChanged(int value)
    {
        if (value < 0 || value >= TtsLanguages.Count) return;
        string code = TtsLanguages[value].Code;
        if (!_suppressOptionSave)
        {
            _settings.TtsLanguageFilter = code;
            _settingsRepo.Set(nameof(AppSettings.TtsLanguageFilter), code);
        }
        string? preferredId = TtsVoiceIndex >= 0 && TtsVoiceIndex < TtsVoices.Count
            ? TtsVoices[TtsVoiceIndex].Id
            : _settings.TtsVoiceName;
        RebuildFilteredTtsVoices(preferredId);
    }

    partial void OnTtsAudioOutputIndexChanged(int value)
    {
        if (_suppressOptionSave || value < 0 || value >= TtsAudioOutputs.Count) return;
        _settings.TtsAudioOutputId = TtsAudioOutputs[value].Id;
        _settingsRepo.Set(nameof(AppSettings.TtsAudioOutputId), _settings.TtsAudioOutputId);
        if (IsTtsPlaying && !IsTtsPaused)
            RespeakCurrentTtsBlock();
    }

    partial void OnTtsParagraphPauseMsChanged(int value)
    {
        if (_suppressOptionSave) return;
        _settings.TtsParagraphPauseMs = Math.Clamp(value, 0, 1000);
        _settingsRepo.Set(nameof(AppSettings.TtsParagraphPauseMs), _settings.TtsParagraphPauseMs);
    }

    partial void OnTtsAutoAdvanceChapterChanged(bool value)
    {
        if (_suppressOptionSave) return;
        _settings.TtsAutoAdvanceChapter = value;
        _settingsRepo.Set(nameof(AppSettings.TtsAutoAdvanceChapter), value);
    }

    partial void OnTtsHighlightParagraphChanged(bool value)
    {
        if (_suppressOptionSave) return;
        _settings.TtsHighlightParagraph = value;
        _settingsRepo.Set(nameof(AppSettings.TtsHighlightParagraph), value);
        ContentUpdated?.Invoke();
    }

    partial void OnTtsAutoScrollChanged(bool value)
    {
        if (_suppressOptionSave) return;
        _settings.TtsAutoScroll = value;
        _settingsRepo.Set(nameof(AppSettings.TtsAutoScroll), value);
    }

    partial void OnTtsSleepTimerIndexChanged(int value)
    {
        ConfigureSleepTimer(restartIfPlaying: true);
    }

    private void RebuildTtsLanguages()
    {
        int prevIdx = TtsLanguageFilterIndex;
        string? prevCode = prevIdx >= 0 && prevIdx < TtsLanguages.Count ? TtsLanguages[prevIdx].Code : null;

        TtsLanguages.Clear();
        TtsLanguages.Add(new TtsLanguageFilterChoice("", _loc["epub.ttsAllLanguages"]));

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var langs = new List<TtsLanguageFilterChoice>();
        foreach (var v in _ttsAllVoices)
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
            TtsLanguages.Add(l);

        if (prevCode is not null)
        {
            int idx = TtsLanguages.ToList().FindIndex(l => string.Equals(l.Code, prevCode, StringComparison.OrdinalIgnoreCase));
            TtsLanguageFilterIndex = idx >= 0 ? idx : 0;
        }
    }

    private void RebuildTtsAudioOutputs()
    {
        if (_tts is null) return;
        int prevIdx = TtsAudioOutputIndex;
        string? prevId = prevIdx >= 0 && prevIdx < TtsAudioOutputs.Count ? TtsAudioOutputs[prevIdx].Id : null;

        TtsAudioOutputs.Clear();
        TtsAudioOutputs.Add(new TtsAudioOutputChoice("", _loc["epub.ttsDefaultOutput"]));
        foreach (var output in _tts.GetAudioOutputs())
            TtsAudioOutputs.Add(output);

        if (prevId is not null)
        {
            int idx = TtsAudioOutputs.ToList().FindIndex(a => string.Equals(a.Id, prevId, StringComparison.OrdinalIgnoreCase));
            TtsAudioOutputIndex = idx >= 0 ? idx : 0;
        }
    }

    private void RebuildTtsSleepTimers()
    {
        int prevIdx = TtsSleepTimerIndex;
        TtsSleepTimers.Clear();
        TtsSleepTimers.Add(new TtsSleepTimerChoice(0, _loc["epub.ttsSleepOff"]));
        foreach (int mins in new[] { 15, 30, 60, 90, 120, 180, 240 })
            TtsSleepTimers.Add(new TtsSleepTimerChoice(mins, string.Format(_loc["epub.ttsSleepMinutes"], mins)));
        TtsSleepTimers.Add(new TtsSleepTimerChoice(-1, _loc["epub.ttsSleepEndChapter"]));
        TtsSleepTimerIndex = Math.Clamp(prevIdx, 0, TtsSleepTimers.Count - 1);
    }

    private void RebuildFilteredTtsVoices(string? preferredVoiceId)
    {
        string filterCode = TtsLanguageFilterIndex >= 0 && TtsLanguageFilterIndex < TtsLanguages.Count
            ? TtsLanguages[TtsLanguageFilterIndex].Code
            : "";

        bool prevSuppress = _suppressOptionSave;
        _suppressOptionSave = true;
        try
        {
            TtsVoices.Clear();
            foreach (var v in _ttsAllVoices)
            {
                if (string.IsNullOrEmpty(filterCode) ||
                    string.Equals(v.LanguageCode, filterCode, StringComparison.OrdinalIgnoreCase))
                {
                    TtsVoices.Add(v);
                }
            }

            if (TtsVoices.Count > 0)
            {
                int idx = !string.IsNullOrWhiteSpace(preferredVoiceId)
                    ? TtsVoices.ToList().FindIndex(v => string.Equals(v.Id, preferredVoiceId, StringComparison.OrdinalIgnoreCase))
                    : -1;
                TtsVoiceIndex = idx >= 0 ? idx : 0;
            }
            else
            {
                TtsVoiceIndex = -1;
            }
        }
        finally
        {
            _suppressOptionSave = prevSuppress;
            UpdateTtsCapabilities();
        }
    }

    private void UpdateTtsCapabilities()
    {
        var selected = TtsVoiceIndex >= 0 && TtsVoiceIndex < TtsVoices.Count
            ? TtsVoices[TtsVoiceIndex]
            : null;
        CanAdjustTtsPitch = _tts?.SupportsPitch(selected?.Id) ?? true;
        ShowEspeakMissingWarning = selected?.Engine == TtsEngineKind.Sherpa && _tts?.HasEspeakData == false;
    }

    private void OnTtsLoadingChanged(bool loading)
        => Dispatcher.UIThread.Post(() => IsTtsLoadingVoice = loading);

    private int GetSelectedSleepMinutes()
    {
        return TtsSleepTimerIndex >= 0 && TtsSleepTimerIndex < TtsSleepTimers.Count
            ? TtsSleepTimers[TtsSleepTimerIndex].Minutes
            : 0;
    }

    private void ConfigureSleepTimer(bool restartIfPlaying)
    {
        _ttsSleepTimer?.Stop();
        int mins = GetSelectedSleepMinutes();
        if (mins <= 0 || (!IsTtsPlaying && !restartIfPlaying))
            return;
        if (!IsTtsPlaying)
            return;

        _ttsSleepTimer ??= new DispatcherTimer();
        _ttsSleepTimer.Tick -= OnSleepTimerTick;
        _ttsSleepTimer.Tick += OnSleepTimerTick;
        _ttsSleepTimer.Interval = TimeSpan.FromMinutes(mins);
        _ttsSleepTimer.Start();
    }

    private void OnSleepTimerTick(object? sender, EventArgs e)
    {
        _ttsSleepTimer?.Stop();
        if (_disposed || !IsTtsPlaying) return;
        TtsSleepTimerIndex = 0;
        TtsStop();
        ShowHud(_loc["epub.ttsSleepEnded"], force: true);
    }

    private void CancelTtsPauseDelay()
    {
        if (_ttsPauseDelayCts is null) return;
        try { _ttsPauseDelayCts.Cancel(); } catch { }
        try { _ttsPauseDelayCts.Dispose(); } catch { }
        _ttsPauseDelayCts = null;
    }

    private void StartSpeakingFromBlock(int startIndex)
    {
        for (int i = Math.Max(0, startIndex); i < VisibleBlocks.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(ExtractPlainText(VisibleBlocks[i])))
            {
                SpeakVisibleBlock(i);
                return;
            }
        }

        TtsStop();
    }

    private void AdvanceTtsFromCurrent()
    {
        if (_ttsReadingPages.Count == 0 || _ttsReadingPageIndex < 0 || _ttsReadingPageIndex >= _ttsReadingPages.Count)
        {
            StartSpeakingFromBlock(TtsActiveBlockIndex + 1);
            return;
        }

        // 1. Buscar siguiente bloque en la página de lectura actual
        var curPage = _ttsReadingPages[_ttsReadingPageIndex];
        for (int i = Math.Max(0, _ttsReadingBlockIndex + 1); i < curPage.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(ExtractPlainText(curPage[i])))
            {
                SpeakReadingBlock(_ttsReadingChapterIndex, _ttsReadingPages, _ttsReadingPageIndex, i);
                return;
            }
        }

        // 2. Comprobar si el usuario estaba viendo la página donde sonaba el TTS
        bool userFollowingTts = CurrentChapterIndex == _ttsReadingChapterIndex &&
                                (!IsPaginatedMode || CurrentPageInChapter == _ttsReadingPageIndex);

        // 3. Avanzar a la siguiente página dentro del mismo capítulo
        for (int p = _ttsReadingPageIndex + 1; p < _ttsReadingPages.Count; p++)
        {
            var nextPage = _ttsReadingPages[p];
            for (int i = 0; i < nextPage.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(ExtractPlainText(nextPage[i])))
                {
                    if (userFollowingTts)
                    {
                        if (IsPaginatedMode && p != CurrentPageInChapter)
                        {
                            if (p >= 0 && p < _paginatedPages.Count)
                            {
                                CurrentPageInChapter = p;
                                VisibleBlocks = _paginatedPages[p];
                                UpdateStatus();
                                NotifyLayoutMetricsChanged();
                                SpeakVisibleBlock(i);
                            }
                            else
                            {
                                // La paginación actual se redujo (resize/zoom): seguir leyendo en la snapshot vigente sin crashear.
                                SpeakReadingBlock(_ttsReadingChapterIndex, _ttsReadingPages, p, i);
                            }
                        }
                        else if (!IsPaginatedMode && p != _ttsReadingPageIndex)
                        {
                            NextStep();
                            SpeakVisibleBlock(i);
                        }
                        else
                        {
                            SpeakVisibleBlock(i);
                        }
                    }
                    else
                    {
                        SpeakReadingBlock(_ttsReadingChapterIndex, _ttsReadingPages, p, i);
                    }
                    return;
                }
            }
        }

        // 4. Fin de capítulo: temporizador o avance automático
        int sleepMins = GetSelectedSleepMinutes();
        if (sleepMins == -1)
        {
            TtsSleepTimerIndex = 0;
            TtsStop();
            ShowHud(_loc["epub.ttsSleepEnded"], force: true);
            return;
        }
        if (!TtsAutoAdvanceChapter || _ttsReadingChapterIndex + 1 >= TotalChapters)
        {
            TtsStop();
            return;
        }

        int nextChapter = _ttsReadingChapterIndex + 1;
        if (userFollowingTts)
        {
            GoToChapter(nextChapter, goToLastPage: false);
            StartSpeakingFromBlock(0);
        }
        else
        {
            // Leer siguiente capítulo en segundo plano sin cambiar la página que mira el usuario
            var nextBlocks = _book.ReadChapterBlocks(nextChapter);
            IReadOnlyList<IReadOnlyList<EpubContentBlock>> nextPages = IsPaginatedMode
                ? EpubHtmlParser.PaginateBlocks(
                    nextBlocks,
                    Math.Max(140, _viewportHeight - MarginTop - MarginBottom),
                    EffectiveColumnWidth,
                    FontSize,
                    LineHeight,
                    PageHeightMeasurer,
                    avoidWidowsOrphans: EffectiveAvoidWidowsOrphans)
                : new[] { nextBlocks };

            for (int p = 0; p < nextPages.Count; p++)
            {
                for (int i = 0; i < nextPages[p].Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(ExtractPlainText(nextPages[p][i])))
                    {
                        SpeakReadingBlock(nextChapter, nextPages, p, i);
                        return;
                    }
                }
            }
            TtsStop();
        }
    }

    private void SpeakVisibleBlock(int visibleIndex, int startCharOffset = 0)
    {
        if (_tts is not { IsSupported: true } || visibleIndex < 0 || visibleIndex >= VisibleBlocks.Count)
            return;

        IReadOnlyList<IReadOnlyList<EpubContentBlock>> pages = IsPaginatedMode
            ? _paginatedPages
            : new[] { _chapterBlocks };
        int pageIdx = IsPaginatedMode ? CurrentPageInChapter : 0;
        SpeakReadingBlock(CurrentChapterIndex, pages, pageIdx, visibleIndex, startCharOffset);
    }

    private void RespeakCurrentTtsBlock()
    {
        if (TtsActiveBlock is null || _ttsReadingPages.Count == 0) return;
        SpeakReadingBlock(_ttsReadingChapterIndex, _ttsReadingPages, _ttsReadingPageIndex, _ttsReadingBlockIndex);
    }

    private void SpeakReadingBlock(
        int chapterIndex,
        IReadOnlyList<IReadOnlyList<EpubContentBlock>> pages,
        int pageIndex,
        int blockIndex,
        int startCharOffset = 0)
    {
        if (_tts is not { IsSupported: true } ||
            pageIndex < 0 || pageIndex >= pages.Count ||
            blockIndex < 0 || blockIndex >= pages[pageIndex].Count)
            return;

        var block = pages[pageIndex][blockIndex];
        string text = ExtractPlainText(block);
        if (string.IsNullOrWhiteSpace(text)) return;
        // Offset of the spoken text inside the raw concatenated inline text (what the view renders),
        // so engine-reported positions can be mapped back onto the paragraph on screen.
        string rawInlineText = block.Inlines.Count > 0 ? string.Concat(block.Inlines.Select(s => s.Text)) : "";
        int baseOffset = rawInlineText.Length - rawInlineText.TrimStart().Length;
        if (startCharOffset > 0 && startCharOffset < text.Length)
        {
            string sub = text[startCharOffset..];
            string trimmedSub = sub.TrimStart();
            baseOffset += startCharOffset + (sub.Length - trimmedSub.Length);
            text = trimmedSub;
        }
        if (string.IsNullOrWhiteSpace(text)) return;

        string? voiceId = TtsVoiceIndex >= 0 && TtsVoiceIndex < TtsVoices.Count
            ? TtsVoices[TtsVoiceIndex].Id
            : null;
        string? audioOutputId = TtsAudioOutputIndex >= 0 && TtsAudioOutputIndex < TtsAudioOutputs.Count
            ? TtsAudioOutputs[TtsAudioOutputIndex].Id
            : null;

        CancelTtsPauseDelay();
        _ttsAdvancePending = false;
        bool wasPlaying = IsTtsPlaying;

        _ttsReadingChapterIndex = chapterIndex;
        _ttsReadingPages = pages;
        _ttsReadingPageIndex = pageIndex;
        _ttsReadingBlockIndex = blockIndex;
        TtsActiveBlock = block;
        Interlocked.Increment(ref _ttsSpeakSerial);
        _ttsSpokenBaseOffset = baseOffset;
        _ttsSpokenLength = text.Length;
        TtsWordStart = baseOffset;
        TtsWordLength = 0;

        bool visibleOnCurrentPage = chapterIndex == CurrentChapterIndex &&
                                    (!IsPaginatedMode || pageIndex == CurrentPageInChapter);
        TtsActiveBlockIndex = visibleOnCurrentPage ? blockIndex : -1;

        IsTtsPlaying = true;
        IsTtsPaused = false;
        if (!wasPlaying)
            ConfigureSleepTimer(restartIfPlaying: true);
        ContentUpdated?.Invoke();

        _ttsAdvancePending = true;
        try
        {
            _tts.Speak(text, voiceId, TtsRate, TtsVolume, TtsPitch, audioOutputId);
        }
        catch (Exception ex)
        {
            _logService?.Error("TTS", $"Error reproduciendo párrafo: {ex.Message}", ex);
            TtsStop();
        }
    }

    private void OnTtsSpeechProgress(int index, int length)
    {
        // Raised on a background thread; capture the speak serial so late events from a previous
        // paragraph are discarded once a new one has started.
        int serial = Volatile.Read(ref _ttsSpeakSerial);
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || !IsTtsPlaying || serial != _ttsSpeakSerial || TtsActiveBlock is null) return;
            if (index < 0 || index > _ttsSpokenLength) return;
            int len = Math.Clamp(length, 0, _ttsSpokenLength - index);
            int start = _ttsSpokenBaseOffset + index;
            if (start == TtsWordStart && len == TtsWordLength) return;
            TtsWordStart = start;
            TtsWordLength = len;
            TtsSpeechPositionChanged?.Invoke();
        });
    }

    private void RebuildTtsTrackingModes()
    {
        int prevIdx = TtsTrackingModeIndex;
        bool prevSuppress = _suppressOptionSave;
        _suppressOptionSave = true;
        TtsTrackingModes.Clear();
        TtsTrackingModes.Add(_loc["epub.ttsTrackingNone"]);
        TtsTrackingModes.Add(_loc["epub.ttsTrackingLine"]);
        TtsTrackingModes.Add(_loc["epub.ttsTrackingLineWord"]);
        TtsTrackingModeIndex = Math.Clamp(prevIdx, 0, TtsTrackingModes.Count - 1);
        _suppressOptionSave = prevSuppress;
    }

    partial void OnTtsTrackingModeIndexChanged(int value)
    {
        if (_suppressOptionSave || value < 0) return;
        _settings.TtsTrackingMode = Math.Clamp(value, 0, 2);
        _settingsRepo.Set(nameof(AppSettings.TtsTrackingMode), _settings.TtsTrackingMode);
        if (IsTtsPlaying)
            ContentUpdated?.Invoke();
    }

    partial void OnTtsDimReadTextChanged(bool value)
    {
        if (_suppressOptionSave) return;
        _settings.TtsDimReadText = value;
        _settingsRepo.Set(nameof(AppSettings.TtsDimReadText), value);
        TtsSpeechPositionChanged?.Invoke();
    }

    private void OnTtsSpeakCompleted(object? sender, EventArgs e)
    {
        int serial = Volatile.Read(ref _ttsSpeakSerial);
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                if (_disposed || !IsTtsPlaying || IsTtsPaused || !_ttsAdvancePending || serial != Volatile.Read(ref _ttsSpeakSerial))
                    return;
                _ttsAdvancePending = false;

                // Skip the inter-paragraph pause when a paragraph is split across two pages
                // so narration continues smoothly across the page turn.
                bool isMidParagraphSplit = TtsActiveBlock?.ContinuesOnNextPage == true;
                int pauseMs = isMidParagraphSplit ? 0 : Math.Clamp(TtsParagraphPauseMs, 0, 1000);
                if (pauseMs > 0)
                {
                    CancelTtsPauseDelay();
                    _ttsPauseDelayCts = new CancellationTokenSource();
                    var token = _ttsPauseDelayCts.Token;
                    try
                    {
                        await Task.Delay(pauseMs, token);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    if (_disposed || !IsTtsPlaying || IsTtsPaused || token.IsCancellationRequested || serial != Volatile.Read(ref _ttsSpeakSerial))
                        return;
                }

                AdvanceTtsFromCurrent();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logService?.Error("TTS", $"Error avanzando narración: {ex.Message}", ex);
                TtsStop();
            }
        });
    }
}
