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
    private readonly Func<IReadOnlyList<EpubFontChoice>> _fontLoader;
    private Task _fontsLoadTask = Task.CompletedTask;
    internal Task WaitForFontsLoadedAsync() => _fontsLoadTask;
    internal Task WaitForChapterLoadedAsync() => AwaitChapterLoadAsync();

    // SHL-05: refrescar inventario de plugins (diccionarios y fuentes) en pestañas EPUB abiertas.
    public void RefreshPlugins()
    {
        if (_disposed) return;
        OnPropertyChanged(nameof(HasDictionaries));
        _fontsLoadTask = LoadFontsInBackgroundAsync();
    }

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
    private CancellationTokenSource? _bookOptionsSaveCts;
    private volatile bool _hasPendingBookOptionsSave;
    private CancellationTokenSource? _ttsSettingsSaveCts;
    private CancellationTokenSource? _ttsRespeakDebounceCts;
    private volatile bool _hasPendingTtsSettingsSave;
    private readonly Dictionary<EpubContentBlock, int> _chapterBlockIndexMap = new(ReferenceEqualityComparer.Instance);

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
    private bool _ttsAdvanceOnResume;
    private int _currentScrollBlockIndex;
    internal int CurrentScrollBlockIndex
    {
        get => _currentScrollBlockIndex;
        set
        {
            if (_currentScrollBlockIndex == value) return;
            _currentScrollBlockIndex = Math.Max(0, value);
            UpdateBookmarkState();
        }
    }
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
    [ObservableProperty] private bool _isChapterLoading;
    private int _chapterLoadGeneration;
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
            LoadChapter(target.ChapterIndex, goToLastPage: false, postLoad: () => ApplyJumpTarget(target));
        else
            ApplyJumpTarget(target);

        ScheduleSaveProgress();
    }

    private void ApplyJumpTarget(EpubJumpLocation target)
    {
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
        {
            LoadChapter(targetChapterIndex, goToLastPage: false, postLoad: () => NavigateToFragment(fragment));
            ScheduleSaveProgress();
            return;
        }

        NavigateToFragment(fragment);
        ScheduleSaveProgress();
    }

    private void NavigateToFragment(string? fragment)
    {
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
        LogService? logService = null,
        Func<IReadOnlyList<EpubFontChoice>>? fontLoader = null)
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
        _fontLoader = fontLoader ?? (() => EpubFontService.LoadFonts());

        foreach (var item in book.Toc)
            TocItems.Add(item);

        // EPUB-01: poblar los presets síncronamente para que estén disponibles de inmediato
        // antes de aplicar _ebookSettings.FontKey.
        foreach (var preset in EpubFontService.GetPresetFonts())
            AvailableFonts.Add(preset);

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
        ClickToTurnPage = _ebookSettings.ClickToTurnPage;
        ShowHighlights = _ebookSettings.ShowHighlights;
        _suppressOptionSave = false;

        ApplyThemeBrushes();
        ApplyFontFamily();
        LoadAnnotations();
        LoadChapter(CurrentChapterIndex, goToLastPage: false);

        // EBOOK-07 / EPUB-01: enumerar fuentes portables y del sistema en segundo plano
        // y publicarlas en el hilo de UI reaplicando la fuente guardada.
        _fontsLoadTask = LoadFontsInBackgroundAsync();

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
        if (changed)
            RequestRebuildPagination(keepRatio: true); // EBOOK-04: coalesce ráfagas de resize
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
        if (item.ChapterIndex != CurrentChapterIndex)
        {
            if (string.IsNullOrEmpty(fragment) && !isSubItem)
            {
                GoToChapter(item.ChapterIndex);
                return;
            }

            LoadChapter(item.ChapterIndex, goToLastPage: false, postLoad: () =>
            {
                int targetBlock = FindTocTargetBlockIndex(fragment, item.Title);
                if (targetBlock >= 0)
                    _ = NavigateToChapterBlockAsync(item.ChapterIndex, targetBlock, item.Title);
            });
            ScheduleSaveProgress();
            return;
        }

        if (string.IsNullOrEmpty(fragment) && !isSubItem)
        {
            GoToChapter(item.ChapterIndex);
            return;
        }

        int currentTargetBlock = FindTocTargetBlockIndex(fragment, item.Title);
        if (currentTargetBlock >= 0)
            _ = NavigateToChapterBlockAsync(item.ChapterIndex, currentTargetBlock, item.Title);
        else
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

    private void LoadChapter(int index, bool goToLastPage, Action? postLoad = null)
    {
        CloseFootnotePopup();
        if (TotalChapters == 0)
        {
            _chapterBlocks = [];
            _chapterBlockIndexMap.Clear();
            VisibleBlocks = [];
            ContentUpdated?.Invoke();
            return;
        }

        CurrentChapterIndex = Math.Clamp(index, 0, TotalChapters - 1);
        var ch = _book.Chapters[CurrentChapterIndex];
        CurrentChapterTitle = ch.Title;
        UpdateTocHighlights(TocItems, CurrentChapterIndex);

        _chapterLoadTask = LoadChapterBlocksAsync(CurrentChapterIndex, goToLastPage, postLoad);
    }

    private Task? _chapterLoadTask;

    // EBOOK-07 / EPUB-01: carga de fuentes en segundo plano (publica en el contexto de UI al terminar).
    private async Task LoadFontsInBackgroundAsync()
    {
        try
        {
            IReadOnlyList<EpubFontChoice> fonts = await Task.Run(() => _fontLoader());
            if (_disposed) return;

            var existingKeys = new HashSet<string>(AvailableFonts.Select(f => f.Key), StringComparer.OrdinalIgnoreCase);
            foreach (var font in fonts)
            {
                if (existingKeys.Add(font.Key))
                    AvailableFonts.Add(font);
            }

            var prevFamily = ReaderFontFamily;
            bool prevSuppress = _suppressOptionSave;
            _suppressOptionSave = true;
            bool indexChanged = false;
            try
            {
                int targetIdx = EpubFontService.FindFontIndex(_ebookSettings.FontKey, AvailableFonts, _ebookSettings.FontFamily);
                if (FontChoiceIndex != targetIdx)
                {
                    FontChoiceIndex = targetIdx;
                    indexChanged = true;
                }
                else
                {
                    ApplyFontFamily();
                }
            }
            finally
            {
                _suppressOptionSave = prevSuppress;
            }

            OnPropertyChanged(nameof(AvailableFonts));
            if (!indexChanged && !Equals(prevFamily, ReaderFontFamily))
            {
                if (IsPaginatedMode) RequestRebuildPagination(keepRatio: true);
                else ContentUpdated?.Invoke();
            }
        }
        catch (Exception ex)
        {
            _logService?.Warn("ePub", $"No se pudieron cargar las fuentes: {ex.Message}", ex);
        }
    }

    /// <summary>CONC-03: espera la carga del capítulo en curso (la generación
    /// interna descarta resultados obsoletos) antes de resolver páginas.</summary>
    private async Task AwaitChapterLoadAsync()
    {
        var task = _chapterLoadTask;
        if (task is null) return;
        try { await task; } catch { }
    }

    private async Task LoadChapterBlocksAsync(int chapterIndex, bool goToLastPage, Action? postLoad = null)
    {
        int generation = ++_chapterLoadGeneration;
        IsChapterLoading = true;
        ShowHud(_loc["epub.loadingChapter"], force: true);

        IReadOnlyList<EpubContentBlock> blocks;
        try
        {
            blocks = await Task.Run(() => _book.ReadChapterBlocks(chapterIndex));
        }
        catch (Exception ex)
        {
            // EBOOK-01: no tragar el error; log + aviso al usuario.
            if (generation == _chapterLoadGeneration)
            {
                IsChapterLoading = false;
                _logService?.Error("ePub", $"Error cargando el capítulo {chapterIndex}: {ex.Message}", ex);
                ShowHud($"No se pudo cargar el capítulo: {ex.Message}", force: true);
            }
            return;
        }

        // Discard stale results when the user switched chapter while loading.
        if (generation != _chapterLoadGeneration || _disposed) return;
        IsChapterLoading = false;

        ApplyChapterBlocks(blocks, goToLastPage);
        postLoad?.Invoke();
    }

    private void ApplyChapterBlocks(IReadOnlyList<EpubContentBlock> blocks, bool goToLastPage)
    {
        _chapterBlocks = blocks;
        _chapterBlockIndexMap.Clear();
        for (int i = 0; i < _chapterBlocks.Count; i++)
            _chapterBlockIndexMap[_chapterBlocks[i]] = i;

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

    // EBOOK-04: throttle con flush final — el primer cambio repagina de inmediato
    // (cambios discretos y tests); las ráfagas (sliders) se coalescen en un rebuild final.
    private const int RepaginateThrottleMs = 200;
    private DateTime _lastRepaginateUtc;
    private DispatcherTimer? _repaginateTimer;
    private bool _pendingRepaginateKeepRatio;

    private void RequestRebuildPagination(bool keepRatio)
    {
        if (!IsPaginatedMode) return;

        DateTime now = DateTime.UtcNow;
        if ((now - _lastRepaginateUtc).TotalMilliseconds >= RepaginateThrottleMs)
        {
            _lastRepaginateUtc = now;
            RebuildPagination(keepRatio);
            return;
        }

        _pendingRepaginateKeepRatio = keepRatio;
        _repaginateTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(RepaginateThrottleMs) };
        _repaginateTimer.Tick -= OnRepaginateTimerTick;
        _repaginateTimer.Tick += OnRepaginateTimerTick;
        _repaginateTimer.Start();
    }

    private void OnRepaginateTimerTick(object? sender, EventArgs e)
    {
        _repaginateTimer?.Stop();
        if (_disposed || !IsPaginatedMode) return;
        _lastRepaginateUtc = DateTime.UtcNow;
        RebuildPagination(_pendingRepaginateKeepRatio);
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
            ShowHud(ex.Message, force: true);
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

    private int _dictionaryLookupGen;

    private async Task ExecuteDictionaryLookupAsync(string rawWord)
    {
        int gen = Interlocked.Increment(ref _dictionaryLookupGen);
        string q = rawWord.Trim();
        DictionaryResults.Clear();
        OnPropertyChanged(nameof(HasDictionaryNoResults));

        if (_dictionary is null || !HasDictionaries || string.IsNullOrWhiteSpace(q))
        {
            IsDictionarySearching = false;
            OnPropertyChanged(nameof(HasDictionaryNoResults));
            return;
        }

        IsDictionarySearching = true;
        OnPropertyChanged(nameof(HasDictionaryNoResults));
        try
        {
            var found = await Task.Run(() => _dictionary.Lookup(q));
            if (gen != Volatile.Read(ref _dictionaryLookupGen) || _disposed || !string.Equals(DictionaryQuery.Trim(), q, StringComparison.Ordinal))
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
            if (gen == Volatile.Read(ref _dictionaryLookupGen))
            {
                IsDictionarySearching = false;
                OnPropertyChanged(nameof(HasDictionaryNoResults));
            }
        }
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
        FlushPendingBookOptionsSave();
        FlushPendingTtsSettingsSave();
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
        if (_repaginateTimer is not null)
        {
            _repaginateTimer.Stop();
            _repaginateTimer.Tick -= OnRepaginateTimerTick;
            _repaginateTimer = null;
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
        var pendingSearch = _pendingSearchTask;
        if (pendingSearch is null || pendingSearch.IsCompleted)
        {
            _book.Dispose();
        }
        else
        {
            _ = pendingSearch.ContinueWith(_ =>
            {
                try { _book.Dispose(); } catch { }
            }, TaskScheduler.Default);
        }
    }

}
