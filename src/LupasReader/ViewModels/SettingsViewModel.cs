using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Ocr;
using LupasReader.Services.Translation;

namespace LupasReader.ViewModels;

public sealed record LanguageChoice(string Code, string DisplayName);

public sealed partial class FileAssociationItem : ObservableObject
{
    public string Extension { get; }
    [ObservableProperty] private bool _isSelected;

    public FileAssociationItem(string extension, bool isSelected)
    {
        Extension = extension;
        IsSelected = isSelected;
    }
}

public sealed partial class TranslationModelOptionViewModel : ObservableObject
{
    public TranslationModelDescriptor Descriptor { get; }
    public string Id => Descriptor.Id;
    public string DisplayName => Descriptor.DisplayName;
    public string Description => Descriptor.Description;
    public string SizeHint => Descriptor.SizeHint;

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isInstalled;

    public TranslationModelOptionViewModel(TranslationModelDescriptor descriptor, bool isSelected, bool isInstalled)
    {
        Descriptor = descriptor;
        IsSelected = isSelected;
        IsInstalled = isInstalled;
    }
}

public sealed partial class OcrModelOptionViewModel : ObservableObject
{
    public OcrModelDescriptor Descriptor { get; }
    public string Id => Descriptor.Id;
    public string DisplayName => Descriptor.DisplayName;
    public string Description => Descriptor.Description;
    public string SizeHint => Descriptor.SizeHint;

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isInstalled;

    public OcrModelOptionViewModel(OcrModelDescriptor descriptor, bool isSelected, bool isInstalled)
    {
        Descriptor = descriptor;
        IsSelected = isSelected;
        IsInstalled = isInstalled;
    }
}

public sealed partial class PiperVoiceOptionViewModel : ObservableObject
{
    public PiperVoiceDescriptor Descriptor { get; }
    public string Id => Descriptor.Id;
    public string DisplayName => Descriptor.DisplayName;
    public string Description => Descriptor.Description;
    public string SizeHint => Descriptor.SizeHint;

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isInstalled;

    public PiperVoiceOptionViewModel(PiperVoiceDescriptor descriptor, bool isSelected, bool isInstalled)
    {
        Descriptor = descriptor;
        IsSelected = isSelected;
        IsInstalled = isInstalled;
    }
}

public sealed class PiperVoiceGroupViewModel
{
    public string LanguageName { get; }
    public ObservableCollection<PiperVoiceOptionViewModel> Voices { get; }

    public PiperVoiceGroupViewModel(string languageName, IEnumerable<PiperVoiceOptionViewModel> voices)
    {
        LanguageName = languageName;
        Voices = new ObservableCollection<PiperVoiceOptionViewModel>(voices);
    }
}

public sealed partial class SettingsViewModel : ViewModelBase, IDisposable
{
    private int _disposed;
    private int _pluginsRefreshGen;
    private int _assocRefreshGen;
    private CancellationTokenSource? _pluginsRefreshCts;
    private readonly SettingsRepository _settingsRepo;
    private readonly AppDatabase _db;
    private readonly ThumbnailCacheRepository _thumbCacheRepo;
    private readonly ExplorerRepository _explorerRepo;
    private readonly LogService _logService;
    private readonly LocalizationService _loc;
    private readonly AppSettings _settings;
    private readonly DictionaryService? _dictionaryService;
    private readonly HybridOcrService? _ocrService;

    private bool _suppressSave;

    public LocalizationService Loc => _loc;
    public ObservableCollection<LanguageChoice> Languages { get; } = [];
    public ObservableCollection<EpubFontChoice> EpubFonts { get; } = [];
    public ObservableCollection<FileAssociationItem> FileAssociations { get; } = [];

    public int ExportMaxThreads { get; } = Math.Max(1, Environment.ProcessorCount);
    public bool IsFileAssocSupported => FileAssociationService.IsSupported;

    public Func<Task<string?>>? RequestPickExportFolderAsync { get; set; }
    public Func<string, Task<string?>>? RequestPickLogFileAsync { get; set; }

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private int _selectedTabIndex = 1; // 1=Apariencia

    // ── Globales ──
    [ObservableProperty] private int _themeIndex; // 0=dark, 1=light
    [ObservableProperty] private int _libraryCardScaleIndex = 1; // 0=0.75x, 1=1x, 2=1.5x, 3=2x
    [ObservableProperty] private int _globalReaderBgIndex;
    [ObservableProperty] private Color _globalReaderBgColor = Color.Parse("#0d0d16");
    [ObservableProperty] private bool _nightFilter;
    [ObservableProperty] private int _nightFilterIntensity = 30;

    [ObservableProperty] private int _defaultBrightness = 100;
    [ObservableProperty] private int _defaultContrast = 100;
    [ObservableProperty] private int _defaultSharp = 0;
    [ObservableProperty] private bool _defaultAutoLevels;
    [ObservableProperty] private bool _defaultAutoCrop;

    [ObservableProperty] private bool _mangaMode;
    [ObservableProperty] private bool _doubleCoverOffset = true;
    [ObservableProperty] private int _continueBehaviorIndex; // 0=ask, 1=auto, 2=begin
    [ObservableProperty] private int _defaultViewModeIndex; // 0=Single, 1=Double, 2=Webtoon
    [ObservableProperty] private int _endOfComicActionIndex; // 0=ask, 1=auto, 2=none
    [ObservableProperty] private int _precachePages = 30;
    [ObservableProperty] private bool _enableThumbnailCache = true;
    [ObservableProperty] private bool _showThumbFolders;
    [ObservableProperty] private int _thumbnailCacheMinPages = 30;

    [ObservableProperty] private int _languageIndex;
    [ObservableProperty] private int _thumbSizeIndex = 1; // 0=small, 1=normal, 2=large
    [ObservableProperty] private int _magnifierSize = 220;
    [ObservableProperty] private double _magnifierZoom = 2.5;

    [ObservableProperty] private int _epubReadingModeIndex;
    [ObservableProperty] private int _epubThemeIndex;
    [ObservableProperty] private Color _epubCustomBgColor = Color.Parse("#FAF9F5");
    [ObservableProperty] private Color _epubCustomFgColor = Color.Parse("#1F1F24");
    [ObservableProperty] private int _epubFontChoiceIndex;
    [ObservableProperty] private double _epubFontSize = 18;
    [ObservableProperty] private double _epubLineHeight = 1.6;
    [ObservableProperty] private double _epubMaxWidth = 740;
    [ObservableProperty] private double _epubMarginTop = 28;
    [ObservableProperty] private double _epubMarginBottom = 28;
    [ObservableProperty] private double _epubMarginLeft = 36;
    [ObservableProperty] private double _epubMarginRight = 36;
    [ObservableProperty] private bool _epubJustify;
    [ObservableProperty] private bool _epubBoldText;
    [ObservableProperty] private double _epubParagraphSpacing = 6;
    [ObservableProperty] private double _epubFirstLineIndent = 0;
    [ObservableProperty] private bool _epubHyphenation = true;
    [ObservableProperty] private bool _epubAvoidWidowsOrphans = true;
    [ObservableProperty] private bool _epubRespectPublisherCss = false;

    [ObservableProperty] private string _databaseSizeText = "";
    [ObservableProperty] private string _databaseStatusMessage = "";
    [ObservableProperty] private bool _isDatabaseBusy;

    // ── Cómic: Convertir ──
    [ObservableProperty] private int _exportFormatIndex;
    [ObservableProperty] private int _exportQuality = 78;
    [ObservableProperty] private int _exportScaleModeIndex;
    [ObservableProperty] private int _exportScaleValue = 75;
    [ObservableProperty] private int _exportThreads = 1;
    [ObservableProperty] private string _exportOutputFolder = "";
    [ObservableProperty] private string _exportFileSuffix = "_export";

    public bool ShowExportScaleValue => ExportScaleModeIndex > 0;
    public string ExportScaleLabel => ExportScaleModeIndex switch
    {
        1 => _loc["export.percent"],
        2 => _loc["export.maxWidth"],
        3 => _loc["export.maxHeight"],
        _ => ""
    };
    public string ExportScaleUnit => ExportScaleModeIndex == 1 ? "%" : "px";
    public int ExportScaleMin => ExportScaleModeIndex == 1 ? 10 : 200;
    public int ExportScaleMax => ExportScaleModeIndex == 1 ? 100 : 8000;
    public int ExportScaleStep => ExportScaleModeIndex == 1 ? 5 : 100;

    // ── Otros: Logs y Asociación de archivos ──
    [ObservableProperty] private string _logFilePathDisplay = "";
    [ObservableProperty] private string _logSizeText = "";
    [ObservableProperty] private string _logStatusMessage = "";
    [ObservableProperty] private string _fileAssocStatusMessage = "";

    [ObservableProperty] private int _selectedComicSubTabIndex; // 0=Lectura, 1=Precarga, 2=Efectos, 3=Lupa, 4=Convertir
    [ObservableProperty] private int _selectedEpubSubTabIndex; // 0=Lectura, 1=Página
    [ObservableProperty] private int _selectedPluginsSubTabIndex; // 0=Fuentes, 1=FFmpeg, 2=Diccionarios, 3=Voces, 4=OCR, 5=Traducción

    public bool IsAppearanceTabSelected => SelectedTabIndex == 1 || SelectedTabIndex == 0;
    public bool IsReadingTabSelected => SelectedTabIndex == 2;
    public bool IsEpubTabSelected => SelectedTabIndex == 3;
    public bool IsInterfaceTabSelected => SelectedTabIndex == 4;
    public bool IsSystemTabSelected => SelectedTabIndex == 5;
    public bool IsExplorerTabSelected => SelectedTabIndex == 6;
    public bool IsPluginsTabSelected => SelectedTabIndex == 7;
    public bool IsSimpleTabSelected => IsAppearanceTabSelected || IsInterfaceTabSelected || IsSystemTabSelected || IsExplorerTabSelected;

    [ObservableProperty] private int _explorerDriveBehaviorIndex; // 0=Ir a raíz, 1=Recordar carpeta
    [ObservableProperty] private int _explorerFilterBehaviorIndex; // 0=Mantener filtro, 1=Limpiar filtro
    [ObservableProperty] private bool _explorerAllowMultipleTabs;
    [ObservableProperty] private bool _addToLibraryFromExplorer;
    [ObservableProperty] private bool _addToLibraryFromExternal;

    public Func<bool>? ShouldConfirmDisableMultipleExplorers { get; set; }
    public event Action? DisableMultipleExplorersRequested;
    public bool IsEpubCustomTheme => EpubThemeIndex == 3;
    public bool IsGlobalReaderBgCustom => GlobalReaderBgIndex == 5;

    public bool IsComicSubReading => SelectedComicSubTabIndex == 0;
    public bool IsComicSubPreload => SelectedComicSubTabIndex == 1;
    public bool IsComicSubEffects => SelectedComicSubTabIndex == 2;
    public bool IsComicSubMagnifier => SelectedComicSubTabIndex == 3;
    public bool IsComicSubConvert => SelectedComicSubTabIndex == 4;
    public bool IsComicSubThumbnails => SelectedComicSubTabIndex == 5;

    public bool IsEpubSubReading => SelectedEpubSubTabIndex == 0;
    public bool IsEpubSubPage => SelectedEpubSubTabIndex == 1;

    public bool IsPluginsSubFonts => SelectedPluginsSubTabIndex == 0;
    public bool IsPluginsSubFfmpeg => SelectedPluginsSubTabIndex == 1;
    public bool IsPluginsSubDicts => SelectedPluginsSubTabIndex == 2;
    public bool IsPluginsSubVoices => SelectedPluginsSubTabIndex == 3;
    public bool IsPluginsSubOcr => SelectedPluginsSubTabIndex == 4;
    public bool IsPluginsSubTranslation => SelectedPluginsSubTabIndex == 5;
    public bool IsPluginsSubSimple => IsPluginsSubFonts || IsPluginsSubFfmpeg || IsPluginsSubDicts;

    public event Action<string>? ThemeChanged;
    public event Action<int>? LibraryCardScaleChanged;
    public event Action? ReaderBackgroundChanged;
    public event Action? NightFilterChanged;
    public event Action<bool>? MangaModeChanged;
    public event Action? DoubleCoverOffsetChanged;
    public event Action? ThumbSizeChanged;
    public event Action? MagnifierSettingsChanged;
    public event Action? ShowThumbFoldersChanged;
    public event Action? PluginsChanged;

    // ── Plugins ──
    [ObservableProperty] private string _externalFontsPath = "";
    [ObservableProperty] private string _externalFontsCountText = "";

    [ObservableProperty] private bool _isFfmpegAvailable;
    [ObservableProperty] private string _ffmpegStatusText = "";
    [ObservableProperty] private string _ffmpegExternalPath = "";
    [ObservableProperty] private bool _isDownloadingFfmpeg;
    [ObservableProperty] private string _ffmpegDownloadStatus = "";
    public bool CanDownloadFfmpeg => OperatingSystem.IsWindows() && !IsDownloadingFfmpeg;
    private CancellationTokenSource? _ffmpegDownloadCts;

    [ObservableProperty] private string _dictionariesPath = "";
    [ObservableProperty] private string _dictionariesCountText = "";
    [ObservableProperty] private bool _isDownloadingDictionaries;
    [ObservableProperty] private string _dictionariesDownloadStatus = "";
    private CancellationTokenSource? _dictionariesDownloadCts;

    [ObservableProperty] private string _voicesPath = "";
    [ObservableProperty] private string _voicesCountText = "";
    [ObservableProperty] private bool _isDownloadingVoices;
    [ObservableProperty] private string _voicesDownloadStatus = "";
    public ObservableCollection<PiperVoiceGroupViewModel> VoiceGroups { get; } = [];
    private CancellationTokenSource? _voicesDownloadCts;

    [ObservableProperty] private string _ocrModelsPath = "";
    [ObservableProperty] private string _ocrModelsCountText = "";
    [ObservableProperty] private bool _isDownloadingOcrModels;
    [ObservableProperty] private string _ocrDownloadStatus = "";
    [ObservableProperty] private int _ocrEngineIndex;
    public ObservableCollection<OcrEngineOption> OcrEngines { get; } = [];
    public bool HasOcrEngineChoice => OcrEngines.Count > 1;
    public ObservableCollection<OcrModelOptionViewModel> OcrModels { get; } = [];
    private CancellationTokenSource? _ocrDownloadCts;

    [ObservableProperty] private string _translationModelsPath = "";
    [ObservableProperty] private string _translationModelsCountText = "";
    [ObservableProperty] private bool _isDownloadingTranslationModels;
    [ObservableProperty] private string _translationDownloadStatus = "";
    public ObservableCollection<TranslationModelOptionViewModel> TranslationModels { get; } = [];
    private CancellationTokenSource? _translationDownloadCts;

    public SettingsViewModel(
        SettingsRepository settingsRepo,
        AppDatabase db,
        ThumbnailCacheRepository thumbCacheRepo,
        ExplorerRepository explorerRepo,
        LogService logService,
        LocalizationService loc,
        AppSettings settings,
        DictionaryService? dictionaryService = null,
        HybridOcrService? ocrService = null)
    {
        _settingsRepo = settingsRepo;
        _db = db;
        _thumbCacheRepo = thumbCacheRepo;
        _explorerRepo = explorerRepo;
        _logService = logService;
        _loc = loc;
        _settings = settings;
        _dictionaryService = dictionaryService;
        _ocrService = ocrService;

        foreach (var f in EpubFontService.LoadFonts())
            EpubFonts.Add(f);

        RebuildLanguageChoices();
        SyncFromAppSettings();
        _loc.PropertyChanged += OnLocalizationPropertyChanged;
    }

    private void OnLocalizationPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        RebuildLanguageChoices();
        OnPropertyChanged(nameof(ExportScaleLabel));
    }

    private void RebuildLanguageChoices()
    {
        _suppressSave = true;
        Languages.Clear();
        Languages.Add(new LanguageChoice("auto", _loc["language.auto"]));
        foreach (var l in LocalizationService.SupportedLanguages)
            Languages.Add(new LanguageChoice(l.Code, l.Name));

        int idx = 0;
        for (int i = 0; i < Languages.Count; i++)
        {
            if (string.Equals(Languages[i].Code, _settings.Language, StringComparison.OrdinalIgnoreCase))
            {
                idx = i;
                break;
            }
        }
        LanguageIndex = idx;
        _suppressSave = false;
    }

    private readonly Dictionary<string, object?> _pendingDebouncedSaves = new(StringComparer.Ordinal);
    private readonly object _debounceLock = new();
    private CancellationTokenSource? _sliderDebounceCts;
    internal int SliderDebounceMs { get; set; } = 300;

    private void ScheduleDebouncedSettingSave(string key, object value)
    {
        if (SliderDebounceMs <= 0)
        {
            _settingsRepo.Set(key, value);
            return;
        }

        CancellationToken ct;
        lock (_debounceLock)
        {
            _pendingDebouncedSaves[key] = value;
            try { _sliderDebounceCts?.Cancel(); } catch (ObjectDisposedException) { }
            try { _sliderDebounceCts?.Dispose(); } catch (ObjectDisposedException) { }
            var cts = new CancellationTokenSource();
            _sliderDebounceCts = cts;
            ct = cts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(SliderDebounceMs, ct).ConfigureAwait(false);
                FlushPendingSliderSaves();
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);
    }

    public void FlushPendingSliderSaves()
    {
        List<KeyValuePair<string, object?>> snapshot;
        lock (_debounceLock)
        {
            if (_pendingDebouncedSaves.Count == 0)
                return;
            snapshot = _pendingDebouncedSaves.ToList();
            _pendingDebouncedSaves.Clear();
            try { _sliderDebounceCts?.Cancel(); } catch (ObjectDisposedException) { }
            try { _sliderDebounceCts?.Dispose(); } catch (ObjectDisposedException) { }
            _sliderDebounceCts = null;
        }

        foreach (var (key, value) in snapshot)
            _settingsRepo.Set(key, value);
    }

    /// <summary>
    /// Sincroniza propiedades en memoria desde <see cref="AppSettings"/> sin ejecutar I/O
    /// de disco ni lecturas del Registro de Windows (SHL-27).
    /// </summary>
    public void SyncFromAppSettings()
    {
        _suppressSave = true;
        ThemeIndex = _settings.Theme == "light" ? 1 : 0;
        LibraryCardScaleIndex = Math.Clamp(_settings.LibraryCardScaleIndex, 0, 3);
        ExplorerDriveBehaviorIndex = _settings.ExplorerRememberDriveFolder ? 1 : 0;
        ExplorerFilterBehaviorIndex = _settings.ExplorerClearFilterOnNavigate ? 1 : 0;
        ExplorerAllowMultipleTabs = _settings.ExplorerAllowMultipleTabs;
        AddToLibraryFromExplorer = _settings.AddToLibraryFromExplorer;
        AddToLibraryFromExternal = _settings.AddToLibraryFromExternal;
        GlobalReaderBgIndex = BgKeyToIndex(_settings.ReaderBg);
        GlobalReaderBgColor = BgKeyToColor(_settings.ReaderBg, _settings.Theme);
        NightFilter = _settings.NightFilter;
        NightFilterIntensity = _settings.NightFilterIntensity;

        DefaultBrightness = _settings.Brightness;
        DefaultContrast = _settings.Contrast;
        DefaultSharp = _settings.Sharp;
        DefaultAutoLevels = _settings.AutoLevels;
        DefaultAutoCrop = _settings.AutoCrop;

        MangaMode = _settings.MangaMode;
        DoubleCoverOffset = _settings.DoubleCoverOffset;
        ContinueBehaviorIndex = (int)_settings.ContinuePrevious;
        DefaultViewModeIndex = (int)_settings.ViewMode;
        EndOfComicActionIndex = (int)_settings.EndOfComicAction;
        PrecachePages = _settings.PrecachePages;
        EnableThumbnailCache = _settings.EnableThumbnailCache;
        ShowThumbFolders = _settings.ShowThumbFolders;
        ThumbnailCacheMinPages = _settings.ThumbnailCacheMinPages;

        ThumbSizeIndex = (int)_settings.ThumbSize;

        MagnifierSize = _settings.MagnifierSize;
        MagnifierZoom = _settings.MagnifierZoom;

        EpubReadingModeIndex = (int)_settings.EpubReadingMode;
        EpubThemeIndex = (int)_settings.EpubTheme;
        EpubCustomBgColor = Color.TryParse(_settings.EpubCustomBg, out var ecbg) ? ecbg : Color.Parse("#FAF9F5");
        EpubCustomFgColor = Color.TryParse(_settings.EpubCustomFg, out var ecfg) ? ecfg : Color.Parse("#1F1F24");
        EpubFontChoiceIndex = EpubFontService.FindFontIndex(_settings.EpubFontKey, EpubFonts, _settings.EpubFontFamily);
        EpubFontSize = _settings.EpubFontSize;
        EpubLineHeight = _settings.EpubLineHeight;
        EpubMaxWidth = _settings.EpubMaxWidth;
        EpubMarginTop = _settings.EpubMarginTop;
        EpubMarginBottom = _settings.EpubMarginBottom;
        EpubMarginLeft = _settings.EpubMarginLeft;
        EpubMarginRight = _settings.EpubMarginRight;
        EpubJustify = _settings.EpubJustify;
        EpubBoldText = _settings.EpubBoldText;
        EpubParagraphSpacing = Math.Clamp(_settings.EpubParagraphSpacing, 0, 24);
        EpubFirstLineIndent = Math.Clamp(_settings.EpubFirstLineIndent, 0, 3.0);
        EpubHyphenation = _settings.EpubHyphenation;
        EpubAvoidWidowsOrphans = _settings.EpubAvoidWidowsOrphans;
        EpubRespectPublisherCss = _settings.EpubRespectPublisherCss;

        ExportFormatIndex = _settings.ExportFormat.ToLowerInvariant() switch
        {
            "png" => 1,
            "jpg" or "jpeg" => 2,
            _ => 0
        };
        ExportQuality = Math.Clamp(_settings.ExportQuality, 1, 100);
        ExportScaleModeIndex = _settings.ExportScaleMode switch
        {
            "percent" => 1,
            "maxWidth" => 2,
            "maxHeight" => 3,
            _ => 0
        };
        ExportScaleValue = _settings.ExportScaleValue > 0 ? _settings.ExportScaleValue : 75;
        ExportThreads = _settings.ExportThreads > 0
            ? Math.Clamp(_settings.ExportThreads, 1, ExportMaxThreads)
            : Math.Max(1, Math.Min(ExportMaxThreads, ExportMaxThreads - 1));
        ExportOutputFolder = _settings.ExportOutputFolder;
        ExportFileSuffix = string.IsNullOrEmpty(_settings.ExportFileSuffix) ? "_export" : _settings.ExportFileSuffix;

        _suppressSave = false;
        OnPropertyChanged(nameof(IsGlobalReaderBgCustom));
        OnPropertyChanged(nameof(ShowExportScaleValue));
        OnPropertyChanged(nameof(ExportScaleLabel));
        OnPropertyChanged(nameof(ExportScaleUnit));
        OnPropertyChanged(nameof(ExportScaleMin));
        OnPropertyChanged(nameof(ExportScaleMax));
        OnPropertyChanged(nameof(ExportScaleStep));
    }

    public void LoadFromAppSettings()
    {
        SyncFromAppSettings();
        RefreshDatabaseSize();
        RefreshLogInfo();
        RefreshFileAssociations();
    }

    private void NotifyTabSelectionChanged()
    {
        OnPropertyChanged(nameof(IsAppearanceTabSelected));
        OnPropertyChanged(nameof(IsReadingTabSelected));
        OnPropertyChanged(nameof(IsEpubTabSelected));
        OnPropertyChanged(nameof(IsInterfaceTabSelected));
        OnPropertyChanged(nameof(IsSystemTabSelected));
        OnPropertyChanged(nameof(IsExplorerTabSelected));
        OnPropertyChanged(nameof(IsPluginsTabSelected));
        OnPropertyChanged(nameof(IsSimpleTabSelected));
    }

    [RelayCommand]
    public void Toggle()
    {
        IsOpen = !IsOpen;
        if (IsOpen)
        {
            LoadFromAppSettings();
            SelectedTabIndex = 1;
            NotifyTabSelectionChanged();
            RefreshDatabaseSize();
            RefreshPluginsInfo();
            DatabaseStatusMessage = "";
        }
    }

    [RelayCommand]
    public void Close() => IsOpen = false;

    [RelayCommand]
    private void SelectEpubSubTab(string tabIdx)
    {
        if (int.TryParse(tabIdx, out int idx))
        {
            SelectedEpubSubTabIndex = Math.Clamp(idx, 0, 1);
            OnPropertyChanged(nameof(IsEpubSubReading));
            OnPropertyChanged(nameof(IsEpubSubPage));
        }
    }

    [RelayCommand]
    private void SelectComicSubTab(string tabIdx)
    {
        if (int.TryParse(tabIdx, out int idx))
        {
            SelectedComicSubTabIndex = Math.Clamp(idx, 0, 5);
            OnPropertyChanged(nameof(IsComicSubReading));
            OnPropertyChanged(nameof(IsComicSubPreload));
            OnPropertyChanged(nameof(IsComicSubEffects));
            OnPropertyChanged(nameof(IsComicSubMagnifier));
            OnPropertyChanged(nameof(IsComicSubConvert));
            OnPropertyChanged(nameof(IsComicSubThumbnails));
        }
    }

    [RelayCommand]
    private void SelectPluginsSubTab(string tabIdx)
    {
        if (int.TryParse(tabIdx, out int idx))
        {
            SelectedPluginsSubTabIndex = Math.Clamp(idx, 0, 5);
            OnPropertyChanged(nameof(IsPluginsSubFonts));
            OnPropertyChanged(nameof(IsPluginsSubFfmpeg));
            OnPropertyChanged(nameof(IsPluginsSubDicts));
            OnPropertyChanged(nameof(IsPluginsSubVoices));
            OnPropertyChanged(nameof(IsPluginsSubOcr));
            OnPropertyChanged(nameof(IsPluginsSubTranslation));
            OnPropertyChanged(nameof(IsPluginsSubSimple));
        }
    }

    [RelayCommand]
    private void SelectTab(string tabIdx)
    {
        if (int.TryParse(tabIdx, out int idx))
        {
            SelectedTabIndex = Math.Clamp(idx, 1, 7);
            if (SelectedTabIndex == 7)
                RefreshPluginsInfo();
            NotifyTabSelectionChanged();
        }
    }

    partial void OnExplorerDriveBehaviorIndexChanged(int value)
    {
        if (_suppressSave) return;
        bool remember = value == 1;
        _settings.ExplorerRememberDriveFolder = remember;
        _settingsRepo.Set(nameof(AppSettings.ExplorerRememberDriveFolder), remember);
    }

    partial void OnExplorerFilterBehaviorIndexChanged(int value)
    {
        if (_suppressSave) return;
        bool clear = value == 1;
        _settings.ExplorerClearFilterOnNavigate = clear;
        _settingsRepo.Set(nameof(AppSettings.ExplorerClearFilterOnNavigate), clear);
    }

    partial void OnExplorerAllowMultipleTabsChanged(bool value)
    {
        if (_suppressSave) return;
        if (!value && ShouldConfirmDisableMultipleExplorers?.Invoke() == true)
        {
            DisableMultipleExplorersRequested?.Invoke();
            return;
        }
        _settings.ExplorerAllowMultipleTabs = value;
        _settingsRepo.Set(nameof(AppSettings.ExplorerAllowMultipleTabs), value);
    }

    public void ApplyExplorerAllowMultipleTabsFromHost(bool value, bool persist)
    {
        _suppressSave = true;
        try
        {
            ExplorerAllowMultipleTabs = value;
        }
        finally
        {
            _suppressSave = false;
        }

        if (persist)
        {
            _settings.ExplorerAllowMultipleTabs = value;
            _settingsRepo.Set(nameof(AppSettings.ExplorerAllowMultipleTabs), value);
        }
    }

    partial void OnAddToLibraryFromExplorerChanged(bool value)
    {
        if (_suppressSave) return;
        _settings.AddToLibraryFromExplorer = value;
        _settingsRepo.Set(nameof(AppSettings.AddToLibraryFromExplorer), value);
    }

    partial void OnAddToLibraryFromExternalChanged(bool value)
    {
        if (_suppressSave) return;
        _settings.AddToLibraryFromExternal = value;
        _settingsRepo.Set(nameof(AppSettings.AddToLibraryFromExternal), value);
    }

    [RelayCommand]
    private void ResetSlider(string key)
    {
        switch (key)
        {
            case nameof(NightFilterIntensity): NightFilterIntensity = 30; break;
            case nameof(DefaultBrightness): DefaultBrightness = 100; break;
            case nameof(DefaultContrast): DefaultContrast = 100; break;
            case nameof(DefaultSharp): DefaultSharp = 0; break;
            case nameof(MagnifierSize): MagnifierSize = 220; break;
            case nameof(MagnifierZoom): MagnifierZoom = 2.5; break;
            case nameof(EpubFontSize): EpubFontSize = 18; break;
            case nameof(EpubLineHeight): EpubLineHeight = 1.6; break;
            case nameof(EpubMaxWidth): EpubMaxWidth = 740; break;
            case nameof(EpubMarginTop): EpubMarginTop = 28; break;
            case nameof(EpubMarginBottom): EpubMarginBottom = 28; break;
            case nameof(EpubMarginLeft): EpubMarginLeft = 36; break;
            case nameof(EpubMarginRight): EpubMarginRight = 36; break;
            case nameof(EpubParagraphSpacing): EpubParagraphSpacing = 6; break;
            case nameof(EpubFirstLineIndent): EpubFirstLineIndent = 0; break;
            case nameof(EpubHyphenation): EpubHyphenation = true; break;
            case nameof(EpubAvoidWidowsOrphans): EpubAvoidWidowsOrphans = true; break;
            case nameof(EpubRespectPublisherCss): EpubRespectPublisherCss = false; break;
        }
    }

    // ── Cambios Globales ──
    partial void OnLibraryCardScaleIndexChanged(int value)
    {
        if (_suppressSave) return;
        int clamped = Math.Clamp(value, 0, 3);
        _settings.LibraryCardScaleIndex = clamped;
        _settingsRepo.Set(nameof(AppSettings.LibraryCardScaleIndex), clamped);
        LibraryCardScaleChanged?.Invoke(clamped);
    }

    partial void OnThemeIndexChanged(int value)
    {
        if (_suppressSave) return;
        string theme = value == 1 ? "light" : "dark";
        _settings.Theme = theme;
        _settingsRepo.Set(nameof(AppSettings.Theme), theme);
        ThemeChanged?.Invoke(theme);
    }

    partial void OnGlobalReaderBgIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsGlobalReaderBgCustom));
        if (_suppressSave) return;
        if (value == 5)
        {
            string hex = $"#{GlobalReaderBgColor.R:X2}{GlobalReaderBgColor.G:X2}{GlobalReaderBgColor.B:X2}";
            _settings.ReaderBg = hex;
            _settingsRepo.Set(nameof(AppSettings.ReaderBg), hex);
            ReaderBackgroundChanged?.Invoke();
            return;
        }
        string key = IndexToBgKey(value);
        _settings.ReaderBg = key;
        _settingsRepo.Set(nameof(AppSettings.ReaderBg), key);
        _suppressSave = true;
        GlobalReaderBgColor = BgKeyToColor(key, _settings.Theme);
        _suppressSave = false;
        ReaderBackgroundChanged?.Invoke();
    }

    partial void OnGlobalReaderBgColorChanged(Color value)
    {
        if (_suppressSave) return;
        string hex = $"#{value.R:X2}{value.G:X2}{value.B:X2}";
        _suppressSave = true;
        GlobalReaderBgIndex = 5;
        _suppressSave = false;
        _settings.ReaderBg = hex;
        _settingsRepo.Set(nameof(AppSettings.ReaderBg), hex);
        ReaderBackgroundChanged?.Invoke();
    }

    partial void OnNightFilterChanged(bool value)
    {
        if (_suppressSave) return;
        _settings.NightFilter = value;
        _settingsRepo.Set(nameof(AppSettings.NightFilter), value);
        NightFilterChanged?.Invoke();
    }

    partial void OnNightFilterIntensityChanged(int value)
    {
        if (_suppressSave) return;
        _settings.NightFilterIntensity = value;
        ScheduleDebouncedSettingSave(nameof(AppSettings.NightFilterIntensity), value);
        NightFilterChanged?.Invoke();
    }

    partial void OnDefaultBrightnessChanged(int value) { if (!_suppressSave) { _settings.Brightness = value; ScheduleDebouncedSettingSave(nameof(AppSettings.Brightness), value); } }
    partial void OnDefaultContrastChanged(int value) { if (!_suppressSave) { _settings.Contrast = value; ScheduleDebouncedSettingSave(nameof(AppSettings.Contrast), value); } }
    partial void OnDefaultSharpChanged(int value) { if (!_suppressSave) { _settings.Sharp = value; ScheduleDebouncedSettingSave(nameof(AppSettings.Sharp), value); } }
    partial void OnDefaultAutoLevelsChanged(bool value) { if (!_suppressSave) { _settings.AutoLevels = value; _settingsRepo.Set(nameof(AppSettings.AutoLevels), value); } }
    partial void OnDefaultAutoCropChanged(bool value) { if (!_suppressSave) { _settings.AutoCrop = value; _settingsRepo.Set(nameof(AppSettings.AutoCrop), value); } }

    partial void OnMangaModeChanged(bool value)
    {
        if (_suppressSave) return;
        _settings.MangaMode = value;
        _settingsRepo.Set(nameof(AppSettings.MangaMode), value);
        MangaModeChanged?.Invoke(value);
    }

    partial void OnDoubleCoverOffsetChanged(bool value)
    {
        if (_suppressSave) return;
        _settings.DoubleCoverOffset = value;
        _settingsRepo.Set(nameof(AppSettings.DoubleCoverOffset), value);
        DoubleCoverOffsetChanged?.Invoke();
    }

    partial void OnContinueBehaviorIndexChanged(int value)
    {
        if (_suppressSave) return;
        var cb = (ContinueBehavior)Math.Clamp(value, 0, 2);
        _settings.ContinuePrevious = cb;
        _settingsRepo.Set(nameof(AppSettings.ContinuePrevious), cb);
    }

    partial void OnDefaultViewModeIndexChanged(int value)
    {
        if (_suppressSave) return;
        var mode = (ViewMode)Math.Clamp(value, 0, 2);
        _settings.ViewMode = mode;
        _settingsRepo.Set(SettingsRepository.DefaultViewModeKey, mode);
    }

    partial void OnEndOfComicActionIndexChanged(int value)
    {
        if (_suppressSave) return;
        var ecb = (EndOfComicBehavior)Math.Clamp(value, 0, 2);
        _settings.EndOfComicAction = ecb;
        _settingsRepo.Set(nameof(AppSettings.EndOfComicAction), ecb);
    }

    partial void OnPrecachePagesChanged(int value)
    {
        if (_suppressSave) return;
        _settings.PrecachePages = Math.Clamp(value, 0, 200);
        _settingsRepo.Set(nameof(AppSettings.PrecachePages), _settings.PrecachePages);
    }

    partial void OnEnableThumbnailCacheChanged(bool value)
    {
        if (_suppressSave) return;
        _settings.EnableThumbnailCache = value;
        _settingsRepo.Set(nameof(AppSettings.EnableThumbnailCache), value);
    }

    partial void OnShowThumbFoldersChanged(bool value)
    {
        if (_suppressSave) return;
        _settings.ShowThumbFolders = value;
        _settingsRepo.Set(nameof(AppSettings.ShowThumbFolders), value);
        ShowThumbFoldersChanged?.Invoke();
    }

    partial void OnThumbnailCacheMinPagesChanged(int value)
    {
        if (_suppressSave) return;
        _settings.ThumbnailCacheMinPages = Math.Clamp(value, 1, 500);
        _settingsRepo.Set(nameof(AppSettings.ThumbnailCacheMinPages), _settings.ThumbnailCacheMinPages);
    }

    partial void OnLanguageIndexChanged(int value)
    {
        if (_suppressSave || value < 0 || value >= Languages.Count) return;
        string code = Languages[value].Code;
        _settings.Language = code;
        _settingsRepo.Set(nameof(AppSettings.Language), code);
        _loc.SetLanguage(code);
    }

    partial void OnThumbSizeIndexChanged(int value)
    {
        if (_suppressSave) return;
        var preset = (ThumbSizePreset)Math.Clamp(value, 0, 2);
        _settings.ThumbSize = preset;
        _settingsRepo.Set(nameof(AppSettings.ThumbSize), preset);
        ThumbSizeChanged?.Invoke();
    }

    partial void OnMagnifierSizeChanged(int value)
    {
        if (_suppressSave) return;
        _settings.MagnifierSize = Math.Clamp(value, 220, 660);
        ScheduleDebouncedSettingSave(nameof(AppSettings.MagnifierSize), _settings.MagnifierSize);
        MagnifierSettingsChanged?.Invoke();
    }

    partial void OnMagnifierZoomChanged(double value)
    {
        if (_suppressSave) return;
        _settings.MagnifierZoom = Math.Round(Math.Clamp(value, 1.5, 8.0), 1);
        ScheduleDebouncedSettingSave(nameof(AppSettings.MagnifierZoom), _settings.MagnifierZoom);
        MagnifierSettingsChanged?.Invoke();
    }

    partial void OnEpubReadingModeIndexChanged(int value)
    {
        if (_suppressSave) return;
        var mode = value == 1 ? EpubReadingMode.Paginated : EpubReadingMode.Scroll;
        _settings.EpubReadingMode = mode;
        _settingsRepo.Set(nameof(AppSettings.EpubReadingMode), mode);
    }

    partial void OnEpubThemeIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsEpubCustomTheme));
        if (_suppressSave) return;
        var theme = (EpubTheme)Math.Clamp(value, 0, 3);
        _settings.EpubTheme = theme;
        _settingsRepo.Set(nameof(AppSettings.EpubTheme), theme);
    }

    partial void OnEpubCustomBgColorChanged(Color value)
    {
        if (_suppressSave) return;
        string hex = $"#{value.R:X2}{value.G:X2}{value.B:X2}";
        _settings.EpubCustomBg = hex;
        _settingsRepo.Set(nameof(AppSettings.EpubCustomBg), hex);
    }

    partial void OnEpubCustomFgColorChanged(Color value)
    {
        if (_suppressSave) return;
        string hex = $"#{value.R:X2}{value.G:X2}{value.B:X2}";
        _settings.EpubCustomFg = hex;
        _settingsRepo.Set(nameof(AppSettings.EpubCustomFg), hex);
    }

    partial void OnEpubFontChoiceIndexChanged(int value)
    {
        if (_suppressSave || value < 0 || value >= EpubFonts.Count) return;
        string key = EpubFonts[value].Key;
        _settings.EpubFontKey = key;
        _settingsRepo.Set(nameof(AppSettings.EpubFontKey), key);
    }

    partial void OnEpubFontSizeChanged(double value)
    {
        if (_suppressSave) return;
        _settings.EpubFontSize = Math.Round(Math.Clamp(value, 12, 36), 0);
        ScheduleDebouncedSettingSave(nameof(AppSettings.EpubFontSize), _settings.EpubFontSize);
    }

    partial void OnEpubLineHeightChanged(double value)
    {
        if (_suppressSave) return;
        _settings.EpubLineHeight = Math.Round(Math.Clamp(value, 1.2, 2.4), 2);
        ScheduleDebouncedSettingSave(nameof(AppSettings.EpubLineHeight), _settings.EpubLineHeight);
    }

    partial void OnEpubMaxWidthChanged(double value)
    {
        if (_suppressSave) return;
        _settings.EpubMaxWidth = Math.Round(Math.Clamp(value, 480, 4000), 0);
        ScheduleDebouncedSettingSave(nameof(AppSettings.EpubMaxWidth), _settings.EpubMaxWidth);
    }

    partial void OnEpubMarginTopChanged(double value)
    {
        if (_suppressSave) return;
        _settings.EpubMarginTop = Math.Round(Math.Clamp(value, 0, 140), 0);
        ScheduleDebouncedSettingSave(nameof(AppSettings.EpubMarginTop), _settings.EpubMarginTop);
    }

    partial void OnEpubMarginBottomChanged(double value)
    {
        if (_suppressSave) return;
        _settings.EpubMarginBottom = Math.Round(Math.Clamp(value, 0, 140), 0);
        ScheduleDebouncedSettingSave(nameof(AppSettings.EpubMarginBottom), _settings.EpubMarginBottom);
    }

    partial void OnEpubMarginLeftChanged(double value)
    {
        if (_suppressSave) return;
        _settings.EpubMarginLeft = Math.Round(Math.Clamp(value, 0, 180), 0);
        ScheduleDebouncedSettingSave(nameof(AppSettings.EpubMarginLeft), _settings.EpubMarginLeft);
    }

    partial void OnEpubMarginRightChanged(double value)
    {
        if (_suppressSave) return;
        _settings.EpubMarginRight = Math.Round(Math.Clamp(value, 0, 180), 0);
        ScheduleDebouncedSettingSave(nameof(AppSettings.EpubMarginRight), _settings.EpubMarginRight);
    }

    partial void OnEpubJustifyChanged(bool value)
    {
        if (_suppressSave) return;
        _settings.EpubJustify = value;
        _settingsRepo.Set(nameof(AppSettings.EpubJustify), value);
    }

    partial void OnEpubBoldTextChanged(bool value)
    {
        if (_suppressSave) return;
        _settings.EpubBoldText = value;
        _settingsRepo.Set(nameof(AppSettings.EpubBoldText), value);
    }

    partial void OnEpubParagraphSpacingChanged(double value)
    {
        if (_suppressSave) return;
        _settings.EpubParagraphSpacing = Math.Round(Math.Clamp(value, 0, 24), 1);
        ScheduleDebouncedSettingSave(nameof(AppSettings.EpubParagraphSpacing), _settings.EpubParagraphSpacing);
    }

    partial void OnEpubFirstLineIndentChanged(double value)
    {
        if (_suppressSave) return;
        _settings.EpubFirstLineIndent = Math.Round(Math.Clamp(value, 0, 3.0), 2);
        ScheduleDebouncedSettingSave(nameof(AppSettings.EpubFirstLineIndent), _settings.EpubFirstLineIndent);
    }

    partial void OnEpubHyphenationChanged(bool value)
    {
        if (_suppressSave) return;
        _settings.EpubHyphenation = value;
        _settingsRepo.Set(nameof(AppSettings.EpubHyphenation), value);
    }

    partial void OnEpubAvoidWidowsOrphansChanged(bool value)
    {
        if (_suppressSave) return;
        _settings.EpubAvoidWidowsOrphans = value;
        _settingsRepo.Set(nameof(AppSettings.EpubAvoidWidowsOrphans), value);
    }

    partial void OnEpubRespectPublisherCssChanged(bool value)
    {
        if (_suppressSave) return;
        _settings.EpubRespectPublisherCss = value;
        _settingsRepo.Set(nameof(AppSettings.EpubRespectPublisherCss), value);
    }

    public void RefreshDatabaseSize()
    {
        DatabaseSizeText = $"{_db.GetDatabaseSizeMb():0.##} MB";
    }

    // ── Cómic: Convertir ──
    partial void OnExportFormatIndexChanged(int value)
    {
        if (_suppressSave) return;
        string fmt = value switch { 1 => "png", 2 => "jpg", _ => "webp" };
        _settings.ExportFormat = fmt;
        _settingsRepo.Set(nameof(AppSettings.ExportFormat), fmt);
        ExportQuality = value switch { 1 => 80, 2 => 85, _ => 78 };
    }

    partial void OnExportQualityChanged(int value)
    {
        if (_suppressSave) return;
        int clamped = Math.Clamp(value, 1, 100);
        _settings.ExportQuality = clamped;
        ScheduleDebouncedSettingSave(nameof(AppSettings.ExportQuality), clamped);
    }

    partial void OnExportScaleModeIndexChanged(int value)
    {
        if (_suppressSave) return;
        string mode = value switch
        {
            1 => "percent",
            2 => "maxWidth",
            3 => "maxHeight",
            _ => "original"
        };
        _settings.ExportScaleMode = mode;
        _settingsRepo.Set(nameof(AppSettings.ExportScaleMode), mode);

        int nextVal = value switch
        {
            1 => 75,
            2 => 1600,
            3 => 2160,
            _ => ExportScaleValue
        };
        if (value > 0)
            nextVal = Math.Clamp(nextVal, ExportScaleMin, ExportScaleMax);

        _suppressSave = true;
        try
        {
            OnPropertyChanged(nameof(ShowExportScaleValue));
            OnPropertyChanged(nameof(ExportScaleLabel));
            OnPropertyChanged(nameof(ExportScaleUnit));
            OnPropertyChanged(nameof(ExportScaleMin));
            OnPropertyChanged(nameof(ExportScaleMax));
            OnPropertyChanged(nameof(ExportScaleStep));
            ExportScaleValue = nextVal;
        }
        finally
        {
            _suppressSave = false;
        }

        if (value > 0)
        {
            _settings.ExportScaleValue = nextVal;
            _settingsRepo.Set(nameof(AppSettings.ExportScaleValue), nextVal);
        }
    }

    partial void OnExportScaleValueChanged(int value)
    {
        if (_suppressSave) return;
        int clamped = ExportScaleModeIndex > 0 ? Math.Clamp(value, ExportScaleMin, ExportScaleMax) : value;
        _settings.ExportScaleValue = clamped;
        ScheduleDebouncedSettingSave(nameof(AppSettings.ExportScaleValue), clamped);
    }

    partial void OnExportThreadsChanged(int value)
    {
        if (_suppressSave) return;
        int clamped = Math.Clamp(value, 1, ExportMaxThreads);
        _settings.ExportThreads = clamped;
        _settingsRepo.Set(nameof(AppSettings.ExportThreads), clamped);
    }

    partial void OnExportOutputFolderChanged(string value)
    {
        if (_suppressSave) return;
        string clean = value?.Trim() ?? "";
        _settings.ExportOutputFolder = clean;
        _settingsRepo.Set(nameof(AppSettings.ExportOutputFolder), clean);
    }

    [RelayCommand]
    private async Task BrowseExportFolderAsync()
    {
        if (RequestPickExportFolderAsync is null) return;
        string? folder = await RequestPickExportFolderAsync();
        if (!string.IsNullOrWhiteSpace(folder))
            ExportOutputFolder = folder;
    }

    [RelayCommand]
    private void ResetExportFolder() => ExportOutputFolder = "";

    partial void OnExportFileSuffixChanged(string value)
    {
        if (_suppressSave) return;
        string clean = value ?? "";
        _settings.ExportFileSuffix = clean;
        _settingsRepo.Set(nameof(AppSettings.ExportFileSuffix), clean);
    }

    [RelayCommand]
    private void ResetExportFileSuffix() => ExportFileSuffix = "_export";

    // ── Otros: Logs ──
    public void RefreshLogInfo()
    {
        LogFilePathDisplay = _logService.GetCurrentLogPath();
        LogSizeText = $"{_logService.GetLogSizeMb():0.##} MB";
    }

    [RelayCommand]
    private async Task BrowseLogFileAsync()
    {
        if (RequestPickLogFileAsync is null) return;
        string? path = await RequestPickLogFileAsync(_logService.GetCurrentLogPath());
        if (!string.IsNullOrWhiteSpace(path))
        {
            _logService.SetLogPath(path);
            RefreshLogInfo();
            LogStatusMessage = _loc["settings.logPathUpdated"];
        }
    }

    [RelayCommand]
    private void ResetLogPath()
    {
        _logService.SetLogPath("");
        RefreshLogInfo();
        LogStatusMessage = _loc["settings.logPathReset"];
    }

    [RelayCommand]
    private void OpenLogFolder() => _logService.OpenLogFolder();

    [RelayCommand]
    private void DeleteLog()
    {
        _logService.DeleteLog();
        RefreshLogInfo();
        LogStatusMessage = _loc["settings.logDeleted"];
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _loc.PropertyChanged -= OnLocalizationPropertyChanged;
        FlushPendingSliderSaves();
        try { _pluginsRefreshCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _ffmpegDownloadCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _dictionariesDownloadCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _voicesDownloadCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _ocrDownloadCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _translationDownloadCts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private static void PostToUiIfNeeded(Action action)
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess() || Avalonia.Application.Current is null)
            action();
        else
            Avalonia.Threading.Dispatcher.UIThread.Post(action);
    }

    // ── Otros: Asociación de archivos ──
    public void RefreshFileAssociations() => _ = RefreshFileAssociationsAsync();

    internal async Task RefreshFileAssociationsAsync()
    {
        if (!FileAssociationService.IsSupported || Volatile.Read(ref _disposed) != 0) return;
        int gen = Interlocked.Increment(ref _assocRefreshGen);
        var associated = await Task.Run(() =>
            FileAssociationService.GetCurrentlyAssociatedExtensions(FileAssociationService.AllSupportedExtensions, _logService));

        if (Volatile.Read(ref _disposed) != 0 || gen != Volatile.Read(ref _assocRefreshGen)) return;
        PostToUiIfNeeded(() =>
        {
            if (Volatile.Read(ref _disposed) != 0 || gen != Volatile.Read(ref _assocRefreshGen)) return;
            FileAssociations.Clear();
            foreach (var ext in FileAssociationService.AllSupportedExtensions)
                FileAssociations.Add(new FileAssociationItem(ext, associated.Contains(ext)));
        });
    }

    [RelayCommand]
    private void SelectComicAssociations()
    {
        var comicExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".cbz", ".cbr", ".cb7", ".cbt", ".zip", ".rar", ".7z", ".tar", ".pdf" };
        foreach (var item in FileAssociations)
            item.IsSelected = comicExts.Contains(item.Extension);
    }

    [RelayCommand]
    private void SelectEbookAssociations()
    {
        var ebookExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".epub", ".fb2", ".md", ".markdown", ".txt" };
        foreach (var item in FileAssociations)
            item.IsSelected = ebookExts.Contains(item.Extension);
    }

    [RelayCommand]
    private void SelectAllAssociations()
    {
        foreach (var item in FileAssociations) item.IsSelected = true;
    }

    [RelayCommand]
    private void ClearAllAssociations()
    {
        foreach (var item in FileAssociations) item.IsSelected = false;
    }

    [RelayCommand]
    private void ApplyFileAssociations()
    {
        var selected = FileAssociations.Where(x => x.IsSelected).Select(x => x.Extension).ToList();
        bool ok = FileAssociationService.ApplyAssociations(selected, FileAssociationService.AllSupportedExtensions, _logService);
        FileAssocStatusMessage = _loc[ok ? "settings.assocApplied" : "settings.assocFailed"];
    }

    [RelayCommand]
    private async Task CompactDatabaseAsync()
    {
        if (IsDatabaseBusy) return;
        IsDatabaseBusy = true;
        try
        {
            var before = $"{_db.GetDatabaseSizeMb():0.##} MB";
            await Task.Run(() =>
            {
                _thumbCacheRepo.PurgeOrphansNotInLibrary();
                _db.CompactDatabase();
            });
            var after = $"{_db.GetDatabaseSizeMb():0.##} MB";
            DatabaseSizeText = after;
            DatabaseStatusMessage = _loc.Translate("settings.dbCompacted", ("before", before), ("after", after));
        }
        catch (Exception ex)
        {
            _logService.Error("Database", "Error compacting database", ex);
            DatabaseStatusMessage = ex.Message;
        }
        finally
        {
            IsDatabaseBusy = false;
        }
    }

    [RelayCommand]
    private async Task ClearThumbnailCacheAsync()
    {
        if (IsDatabaseBusy) return;
        IsDatabaseBusy = true;
        try
        {
            var before = $"{_db.GetDatabaseSizeMb():0.##} MB";
            int removed = await Task.Run(() =>
            {
                int thumbs = _thumbCacheRepo.ClearAll();
                int covers = _explorerRepo.ClearAllCovers();
                _db.CompactDatabase();
                return thumbs + covers;
            });
            var after = $"{_db.GetDatabaseSizeMb():0.##} MB";
            DatabaseSizeText = after;
            DatabaseStatusMessage = _loc.Translate("settings.dbCacheCleared",
                ("count", removed), ("before", before), ("after", after));
        }
        catch (Exception ex)
        {
            _logService.Error("Database", "Error clearing thumbnail cache", ex);
            DatabaseStatusMessage = ex.Message;
        }
        finally
        {
            IsDatabaseBusy = false;
        }
    }

    private static int BgKeyToIndex(string? key) => key switch
    {
        "default" or null or "" => 0,
        "black" => 1,
        "gray" => 2,
        "white" => 3,
        "cream" => 4,
        _ => 5
    };

    private static string IndexToBgKey(int index) => index switch
    {
        1 => "black",
        2 => "gray",
        3 => "white",
        4 => "cream",
        _ => "default"
    };

    private static Color BgKeyToColor(string? key, string theme)
    {
        string hex = key switch
        {
            "black" => "#000000",
            "gray" => "#404040",
            "white" => "#FFFFFF",
            "cream" => "#F5F0E1",
            "default" or null or "" => theme == "light" ? "#e8e8ee" : "#0d0d16",
            _ when key.StartsWith('#') => key,
            _ => "#0d0d16"
        };
        return Color.TryParse(hex, out var c) ? c : Color.Parse("#0d0d16");
    }

    // ── Plugins ──
    partial void OnIsDownloadingFfmpegChanged(bool value) => OnPropertyChanged(nameof(CanDownloadFfmpeg));

    partial void OnOcrEngineIndexChanged(int value)
    {
        if (_suppressSave || value < 0 || value >= OcrEngines.Count) return;
        string id = OcrEngines[value].Id;
        _settings.OcrEngine = id;
        _settingsRepo.Set(nameof(AppSettings.OcrEngine), id);
        if (_ocrService is not null)
            _ocrService.ActiveEngine = id;
        PluginsChanged?.Invoke();
    }

    public void RefreshPluginsInfo() => _ = RefreshPluginsInfoAsync();

    internal async Task RefreshPluginsInfoAsync()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        int gen = Interlocked.Increment(ref _pluginsRefreshGen);

        var localCts = new CancellationTokenSource();
        Interlocked.Exchange(ref _pluginsRefreshCts, localCts)?.Cancel();
        var ct = localCts.Token;

        string activeEngine = _settings.OcrEngine;
        string engWinLabel = _loc["ocr.engineWindows"];
        string engOnnxLabel = _loc["ocr.engineOnnx"];

        try
        {
            var snap = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                string fontsFolder = EpubFontService.GetPreferredFontsFolder();
                int fontCount = 0;
                if (Directory.Exists(fontsFolder))
                {
                    try
                    {
                        fontCount = Directory.EnumerateFiles(
                                fontsFolder,
                                "*.*",
                                new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                            .Count(f => f.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) ||
                                        f.EndsWith(".otf", StringComparison.OrdinalIgnoreCase));
                    }
                    catch { }
                }

                ct.ThrowIfCancellationRequested();
                string? ffPath = FfmpegHelper.FindFfmpegPath();
                bool ffmpegAvail = !string.IsNullOrEmpty(ffPath);
                string binName = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
                string ffmpegExtPath = Path.Combine(FfmpegHelper.ToolsDirectory, binName);

                ct.ThrowIfCancellationRequested();
                string dictsPath = DictionaryService.GetPreferredDictionariesFolder();
                _dictionaryService?.RefreshDictionaries();
                int dictCount = _dictionaryService?.DictionaryCount ?? 0;

                ct.ThrowIfCancellationRequested();
                string voicesPath = PiperVoiceDiscovery.GetPreferredVoicesFolder();
                int voiceCount = PiperVoiceDiscovery.DiscoverVoices().Count;
                string[] voiceRoots = [PiperVoiceDiscovery.ExecutableVoicesRoot, PiperVoiceDiscovery.UserDataVoicesRoot];
                var installedVoices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var desc in PiperVoiceCatalog.Voices)
                {
                    if (PiperVoiceCatalog.IsInstalled(desc.Id, voiceRoots))
                        installedVoices.Add(desc.Id);
                }

                ct.ThrowIfCancellationRequested();
                string ocrPath = Directory.Exists(OcrModelDiscovery.ExecutableOcrRoot)
                    ? OcrModelDiscovery.ExecutableOcrRoot
                    : OcrModelDiscovery.UserDataOcrRoot;
                _ocrService?.RefreshOnnxModels();
                var inv = _ocrService?.OnnxEngine.GetInventory() ?? OcrModelDiscovery.DiscoverModels();
                var engines = new List<OcrEngineOption>();
                int selectedEngineIdx = 0;
                if (_ocrService is not null)
                {
                    _ocrService.ActiveEngine = activeEngine;
                    engines.AddRange(_ocrService.GetAvailableEngines(engWinLabel, engOnnxLabel));
                    int idx = engines.FindIndex(e => string.Equals(e.Id, _ocrService.ActiveEngine, StringComparison.OrdinalIgnoreCase));
                    selectedEngineIdx = idx >= 0 ? idx : 0;
                }
                string[] ocrRoots = [OcrModelDiscovery.ExecutableOcrRoot, OcrModelDiscovery.UserDataOcrRoot];
                var installedOcrIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var desc in OcrModelCatalog.Models)
                {
                    if (OcrModelCatalog.IsInstalled(desc, ocrRoots))
                        installedOcrIds.Add(desc.Id);
                }

                ct.ThrowIfCancellationRequested();
                string transPath = TranslationModelDiscovery.GetPreferredTranslationsFolder();
                var transInv = TranslationModelDiscovery.DiscoverModels();
                var installedTransIds = new HashSet<string>(
                    transInv.Models.Select(m => m.Descriptor.Id),
                    StringComparer.OrdinalIgnoreCase);

                return (
                    fontsFolder, fontCount,
                    ffmpegAvail, ffmpegExtPath,
                    dictsPath, dictCount,
                    voicesPath, voiceCount, installedVoices,
                    ocrPath, inv, engines, selectedEngineIdx, installedOcrIds,
                    transPath, installedTransIds);
            }, ct);

            if (Volatile.Read(ref _disposed) != 0 || gen != Volatile.Read(ref _pluginsRefreshGen) || ct.IsCancellationRequested)
                return;

            PostToUiIfNeeded(() =>
            {
                if (Volatile.Read(ref _disposed) != 0 || gen != Volatile.Read(ref _pluginsRefreshGen))
                    return;

                ExternalFontsPath = snap.fontsFolder;
                ExternalFontsCountText = _loc.Translate("plugins.fontsCount", ("count", snap.fontCount));

                IsFfmpegAvailable = snap.ffmpegAvail;
                FfmpegExternalPath = snap.ffmpegExtPath;
                FfmpegStatusText = snap.ffmpegAvail
                    ? _loc["plugins.ffmpegAvailable"]
                    : _loc["plugins.ffmpegMissing"];

                DictionariesPath = snap.dictsPath;
                DictionariesCountText = _loc.Translate("plugins.dictsCount", ("count", snap.dictCount));

                VoicesPath = snap.voicesPath;
                VoicesCountText = _loc.Translate("plugins.voicesCount", ("count", snap.voiceCount));
                if (VoiceGroups.Count == 0)
                {
                    foreach (var grp in PiperVoiceCatalog.Voices.GroupBy(v => v.LanguageGroup))
                    {
                        var items = grp.Select(desc =>
                        {
                            bool isInstalled = snap.installedVoices.Contains(desc.Id);
                            bool defaultSelected = desc.IsDefault && !isInstalled;
                            return new PiperVoiceOptionViewModel(desc, defaultSelected, isInstalled);
                        });
                        VoiceGroups.Add(new PiperVoiceGroupViewModel(grp.Key, items));
                    }
                }
                else
                {
                    foreach (var grp in VoiceGroups)
                    {
                        foreach (var item in grp.Voices)
                        {
                            item.IsInstalled = snap.installedVoices.Contains(item.Id);
                            if (item.IsInstalled)
                                item.IsSelected = false;
                        }
                    }
                }

                OcrModelsPath = snap.ocrPath;
                OcrModelsCountText = _loc.Translate("plugins.ocrModelsCount",
                    ("det", string.IsNullOrEmpty(snap.inv.DetModelPath) ? 0 : 1),
                    ("rec", snap.inv.RecModels.Count));

                bool prev = _suppressSave;
                _suppressSave = true;
                try
                {
                    OcrEngines.Clear();
                    foreach (var eng in snap.engines)
                        OcrEngines.Add(eng);
                    OcrEngineIndex = snap.selectedEngineIdx;
                    OnPropertyChanged(nameof(HasOcrEngineChoice));
                }
                finally
                {
                    _suppressSave = prev;
                }

                if (OcrModels.Count == 0)
                {
                    foreach (var desc in OcrModelCatalog.Models)
                    {
                        bool isInstalled = snap.installedOcrIds.Contains(desc.Id);
                        bool defaultSelected = desc.IsDefault && !isInstalled;
                        OcrModels.Add(new OcrModelOptionViewModel(desc, defaultSelected, isInstalled));
                    }
                }
                else
                {
                    foreach (var item in OcrModels)
                    {
                        item.IsInstalled = snap.installedOcrIds.Contains(item.Id);
                        if (item.IsInstalled)
                            item.IsSelected = false;
                    }
                }

                TranslationModelsPath = snap.transPath;
                if (TranslationModels.Count == 0)
                {
                    foreach (var desc in TranslationModelCatalog.Models)
                    {
                        bool isInstalled = snap.installedTransIds.Contains(desc.Id);
                        bool defaultSelected = desc.IsDefault && !isInstalled;
                        TranslationModels.Add(new TranslationModelOptionViewModel(desc, defaultSelected, isInstalled));
                    }
                }
                else
                {
                    foreach (var item in TranslationModels)
                    {
                        item.IsInstalled = snap.installedTransIds.Contains(item.Id);
                        if (item.IsInstalled)
                            item.IsSelected = false;
                    }
                }

                TranslationModelsCountText = _loc.Translate("plugins.translationCount", ("count", snap.installedTransIds.Count));
            });

            // SHL-05: propagar el inventario actualizado a lectores de cómic y EPUB abiertos.
            if (Volatile.Read(ref _disposed) == 0 && gen == Volatile.Read(ref _pluginsRefreshGen))
                PluginsChanged?.Invoke();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logService.Warn("Settings", "Failed refreshing plugins info", ex);
        }
        finally
        {
            Interlocked.CompareExchange(ref _pluginsRefreshCts, null, localCts);
            localCts.Dispose();
        }
    }

    [RelayCommand]
    private async Task RefreshExternalFontsAsync()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var fonts = await Task.Run(() => EpubFontService.LoadFonts());
        if (Volatile.Read(ref _disposed) != 0) return;

        bool prev = _suppressSave;
        _suppressSave = true;
        try
        {
            EpubFonts.Clear();
            foreach (var f in fonts)
                EpubFonts.Add(f);
            EpubFontChoiceIndex = EpubFontService.FindFontIndex(_settings.EpubFontKey, fonts, _settings.EpubFontFamily);
        }
        finally
        {
            _suppressSave = prev;
        }

        await RefreshPluginsInfoAsync();
        PluginsChanged?.Invoke();
    }

    [RelayCommand]
    private void OpenExternalFontsFolder() => PlatformService.OpenFolder(ExternalFontsPath);

    [RelayCommand]
    private async Task DownloadFfmpegAsync()
    {
        if (IsDownloadingFfmpeg || !OperatingSystem.IsWindows()) return;
        IsDownloadingFfmpeg = true;
        FfmpegDownloadStatus = _loc["plugins.downloading"];
        var localCts = new CancellationTokenSource();
        Interlocked.Exchange(ref _ffmpegDownloadCts, localCts)?.Cancel();
        var ct = localCts.Token;
        try
        {
            var progress = new Progress<string>(msg => FfmpegDownloadStatus = msg);
            var path = await PluginDownloadService.DownloadFfmpegAsync(progress, ct, downloadingLabel: _loc["epub.audioDownloadingFfmpeg"]);
            FfmpegDownloadStatus = !string.IsNullOrEmpty(path)
                ? _loc["plugins.downloadDone"]
                : _loc["plugins.downloadFailed"];
            RefreshPluginsInfo();
        }
        catch (OperationCanceledException)
        {
            FfmpegDownloadStatus = _loc["translation.cancelled"];
        }
        catch (Exception ex)
        {
            _logService.Error("Plugins", "Failed downloading FFmpeg", ex);
            FfmpegDownloadStatus = ex.Message;
        }
        finally
        {
            Interlocked.CompareExchange(ref _ffmpegDownloadCts, null, localCts);
            localCts.Dispose();
            IsDownloadingFfmpeg = false;
        }
    }

    [RelayCommand]
    private void CancelFfmpegDownload() => _ffmpegDownloadCts?.Cancel();

    [RelayCommand]
    private void OpenFfmpegFolder() => PlatformService.OpenFolder(FfmpegHelper.ToolsDirectory);

    [RelayCommand]
    private void OpenFfmpegDownloadUrl() => PlatformService.OpenUrl("https://www.gyan.dev/ffmpeg/builds/");

    [RelayCommand]
    private async Task DownloadAllDictionariesAsync()
        => await DownloadDictionariesCoreAsync(PluginDownloadService.AllDictionaryIds);

    [RelayCommand]
    private async Task DownloadFreeDictAsync()
        => await DownloadDictionariesCoreAsync(["eng-spa", "spa-eng"]);

    [RelayCommand]
    private async Task DownloadWikDictAsync()
        => await DownloadDictionariesCoreAsync(["wikdict-en-es", "wikdict-es-en"]);

    private async Task DownloadDictionariesCoreAsync(IEnumerable<string> ids)
    {
        if (IsDownloadingDictionaries) return;
        IsDownloadingDictionaries = true;
        DictionariesDownloadStatus = _loc["plugins.downloading"];
        var localCts = new CancellationTokenSource();
        Interlocked.Exchange(ref _dictionariesDownloadCts, localCts)?.Cancel();
        var ct = localCts.Token;
        try
        {
            var progress = new Progress<string>(msg => DictionariesDownloadStatus = msg);
            int count = await PluginDownloadService.DownloadDictionariesAsync(ids, DictionariesPath, progress, ct);
            DictionariesDownloadStatus = _loc.Translate("plugins.dictsDownloaded", ("count", count));
            RefreshPluginsInfo();
            PluginsChanged?.Invoke();
        }
        catch (OperationCanceledException)
        {
            DictionariesDownloadStatus = _loc["translation.cancelled"];
        }
        catch (Exception ex)
        {
            _logService.Error("Plugins", "Failed downloading dictionaries", ex);
            DictionariesDownloadStatus = ex.Message;
        }
        finally
        {
            Interlocked.CompareExchange(ref _dictionariesDownloadCts, null, localCts);
            localCts.Dispose();
            IsDownloadingDictionaries = false;
        }
    }

    [RelayCommand]
    private void CancelDictionariesDownload() => _dictionariesDownloadCts?.Cancel();

    [RelayCommand]
    private void OpenDictionariesFolder() => PlatformService.OpenFolder(DictionariesPath);

    [RelayCommand]
    private void OpenFreeDictUrl() => PlatformService.OpenUrl("https://freedict.org/downloads/");

    [RelayCommand]
    private void OpenWikDictUrl() => PlatformService.OpenUrl("https://download.wikdict.com/dictionaries/stardict/");

    [RelayCommand]
    private void OpenWiktionaryUrl() => PlatformService.OpenUrl("https://github.com/xxyzz/wiktionary_stardict/releases");

    [RelayCommand]
    private async Task DownloadSelectedVoicesAsync()
    {
        if (IsDownloadingVoices) return;

        var selectedIds = VoiceGroups
            .SelectMany(g => g.Voices)
            .Where(v => v.IsSelected)
            .Select(v => v.Id)
            .ToList();

        if (selectedIds.Count == 0)
        {
            VoicesDownloadStatus = _loc["plugins.translationSelectNone"];
            return;
        }

        IsDownloadingVoices = true;
        VoicesDownloadStatus = _loc["plugins.downloading"];
        var localCts = new CancellationTokenSource();
        Interlocked.Exchange(ref _voicesDownloadCts, localCts)?.Cancel();
        var ct = localCts.Token;

        try
        {
            var progress = new Progress<string>(msg => VoicesDownloadStatus = msg);
            await PluginDownloadService.DownloadPiperVoicesAsync(selectedIds, VoicesPath, progress, ct);
            VoicesDownloadStatus = _loc["plugins.downloadDone"];
            await RefreshPluginsInfoAsync();
            PluginsChanged?.Invoke();
        }
        catch (OperationCanceledException)
        {
            VoicesDownloadStatus = _loc["translation.cancelled"];
            await RefreshPluginsInfoAsync();
        }
        catch (Exception ex)
        {
            _logService.Error("Plugins", "Failed downloading Piper voices", ex);
            VoicesDownloadStatus = ex.Message;
        }
        finally
        {
            Interlocked.CompareExchange(ref _voicesDownloadCts, null, localCts);
            localCts.Dispose();
            IsDownloadingVoices = false;
        }
    }

    [RelayCommand]
    private void CancelVoicesDownload() => _voicesDownloadCts?.Cancel();

    [RelayCommand]
    private void RefreshVoices()
    {
        RefreshPluginsInfo();
        PluginsChanged?.Invoke();
    }

    [RelayCommand]
    private void OpenVoicesFolder() => PlatformService.OpenFolder(VoicesPath);

    [RelayCommand]
    private void OpenVoicesCatalogUrl() => PlatformService.OpenUrl("https://huggingface.co/rhasspy/piper-voices/tree/main");

    [RelayCommand]
    private async Task DownloadOcrModelsAsync()
    {
        if (IsDownloadingOcrModels) return;

        var selectedIds = OcrModels
            .Where(m => m.IsSelected)
            .Select(m => m.Id)
            .ToList();

        if (selectedIds.Count == 0)
        {
            OcrDownloadStatus = _loc["plugins.translationSelectNone"];
            return;
        }

        IsDownloadingOcrModels = true;
        OcrDownloadStatus = _loc["plugins.downloading"];
        var localCts = new CancellationTokenSource();
        Interlocked.Exchange(ref _ocrDownloadCts, localCts)?.Cancel();
        var ct = localCts.Token;

        try
        {
            var progress = new Progress<string>(msg => OcrDownloadStatus = msg);
            await PluginDownloadService.DownloadOcrModelsAsync(selectedIds, OcrModelsPath, progress, ct);
            OcrDownloadStatus = _loc["plugins.downloadDone"];
            RefreshPluginsInfo();
            PluginsChanged?.Invoke();
        }
        catch (OperationCanceledException)
        {
            OcrDownloadStatus = _loc["translation.cancelled"];
            RefreshPluginsInfo();
        }
        catch (Exception ex)
        {
            _logService.Error("Plugins", "Failed downloading OCR models", ex);
            OcrDownloadStatus = ex.Message;
        }
        finally
        {
            Interlocked.CompareExchange(ref _ocrDownloadCts, null, localCts);
            localCts.Dispose();
            IsDownloadingOcrModels = false;
        }
    }

    [RelayCommand]
    private void CancelOcrDownload() => _ocrDownloadCts?.Cancel();

    [RelayCommand]
    private void RefreshOcrModels() => RefreshPluginsInfo();

    [RelayCommand]
    private void OpenOcrModelsFolder() => PlatformService.OpenFolder(OcrModelsPath);

    [RelayCommand]
    private void OpenOcrV5Url() => PlatformService.OpenUrl("https://huggingface.co/monkt/paddleocr-onnx/tree/main");

    [RelayCommand]
    private void OpenOcrRapidUrl() => PlatformService.OpenUrl("https://huggingface.co/SWHL/RapidOCR/tree/main");

    [RelayCommand]
    private void OpenOcrSpanishUrl() => PlatformService.OpenUrl("https://huggingface.co/alfonsodlg/rapidocr-spanish/tree/main");

    [RelayCommand]
    private async Task DownloadSelectedTranslationModelsAsync()
    {
        if (IsDownloadingTranslationModels) return;

        var selectedIds = TranslationModels
            .Where(m => m.IsSelected)
            .Select(m => m.Id)
            .ToList();

        if (selectedIds.Count == 0)
        {
            TranslationDownloadStatus = _loc["plugins.translationSelectNone"];
            return;
        }

        IsDownloadingTranslationModels = true;
        TranslationDownloadStatus = _loc["plugins.downloading"];
        var localCts = new CancellationTokenSource();
        Interlocked.Exchange(ref _translationDownloadCts, localCts)?.Cancel();
        var ct = localCts.Token;

        try
        {
            var progress = new Progress<string>(msg => TranslationDownloadStatus = msg);
            await PluginDownloadService.DownloadTranslationModelsAsync(
                selectedIds, TranslationModelsPath, progress, ct);

            TranslationDownloadStatus = _loc["plugins.downloadDone"];
            RefreshPluginsInfo();
            PluginsChanged?.Invoke();
        }
        catch (OperationCanceledException)
        {
            TranslationDownloadStatus = _loc["translation.cancelled"];
            RefreshPluginsInfo();
        }
        catch (Exception ex)
        {
            _logService.Error("Plugins", "Failed downloading translation models", ex);
            TranslationDownloadStatus = ex.Message;
        }
        finally
        {
            Interlocked.CompareExchange(ref _translationDownloadCts, null, localCts);
            localCts.Dispose();
            IsDownloadingTranslationModels = false;
        }
    }

    [RelayCommand]
    private void CancelTranslationDownload() => _translationDownloadCts?.Cancel();

    [RelayCommand]
    private void OpenTranslationModelsFolder() => PlatformService.OpenFolder(TranslationModelsPath);

    [RelayCommand]
    private void RefreshTranslationModels() => RefreshPluginsInfo();
}
