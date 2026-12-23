using System.Collections.ObjectModel;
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

public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly SettingsRepository _settingsRepo;
    private readonly LibraryRepository _libraryRepo;
    private readonly LibraryBackupService _libraryBackup;
    private readonly ThumbnailCacheRepository _thumbCacheRepo;
    private readonly SessionRepository _sessionRepo;
    private readonly EbookAnnotationRepository _annotationRepo;
    private readonly EffectPresetRepository _presetRepo;
    private readonly ImageProcessingService _imgProc;
    private readonly LogService _logService;
    private readonly ITtsService _ttsService;
    private readonly DictionaryService _dictionaryService;
    private readonly IOcrService _ocrService;
    private readonly ITranslationService? _translationService;
    private readonly LocalizationService _loc;
    private readonly AppSettings _settings;

    private bool _isRestoringSession;
    private int _continueSavedPage;
    private ReaderViewModel? _pendingContinueReader;
    private readonly List<TabViewModel> _tabHistory = [];
    private EpubReaderViewModel? _pendingContinueEpub;

    public LocalizationService Loc => _loc;
    public LogService Log => _logService;
    public AppSettings Settings => _settings;
    public LibraryViewModel Library { get; }
    public ExplorerViewModel Explorer { get; }
    public SettingsViewModel SettingsVm { get; }
    public HelpDialogViewModel HelpVm { get; }
    public ShortcutService Shortcuts { get; }
    public ExportDialogViewModel ExportVm { get; }
    public BatchExportViewModel BatchExportVm { get; }

    public ObservableCollection<TabViewModel> Tabs { get; } = [];

    [ObservableProperty] private TabViewModel? _activeTab;
    [ObservableProperty] private bool _isFullscreen;
    [ObservableProperty] private bool _isMaximized;
    [ObservableProperty] private bool _barsHidden;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _loadingMessage = "";

    [ObservableProperty] private bool _isContinueDialogOpen;
    [ObservableProperty] private string _continuePromptText = "";

    [ObservableProperty] private bool _isAdjacentComicDialogOpen;
    [ObservableProperty] private string _adjacentComicPromptText = "";
    [ObservableProperty] private string _adjacentComicName = "";
    private string? _pendingAdjacentComicPath;

    [ObservableProperty] private bool _isAlertOpen;
    [ObservableProperty] private string _alertText = "";

    [ObservableProperty] private bool _isToastVisible;
    [ObservableProperty] private string _toastMessage = "";
    private CancellationTokenSource? _toastCts;

    [ObservableProperty] private bool _isClearLibraryDialogOpen;

    [ObservableProperty] private bool _isImportLibraryDialogOpen;

    [ObservableProperty] private bool _isMissingFileDialogOpen;
    [ObservableProperty] private string _missingFilePromptText = "";
    private string? _pendingMissingFilePath;

    [ObservableProperty] private bool _nightFilterEnabled;
    [ObservableProperty] private double _nightOverlayOpacity = 0.25;

    private EpubReaderViewModel? _observedEpubVm;
    private bool _libraryLoadedOnce;
    private readonly HashSet<TabViewModel> _materializingTabs = [];

    public string WindowTitle
    {
        get
        {
            if (ActiveTab?.IsReaderMode == true && ActiveTab.Reader is { } r)
                return $"LupasReader - {r.ComicTitle}";
            if (ActiveTab?.IsEpubMode == true && ActiveTab.EpubReader is { } e)
            {
                return !string.IsNullOrWhiteSpace(e.CurrentChapterTitle)
                    ? $"LupasReader - {e.BookTitle} [{e.CurrentChapterTitle}]"
                    : $"LupasReader - {e.BookTitle}";
            }
            if (ActiveTab?.IsExplorerMode == true)
            {
                string path = !string.IsNullOrWhiteSpace(Explorer.CurrentPath)
                    ? Explorer.CurrentPath
                    : _loc["tabs.explorer"];
                return $"LupasReader - {path}";
            }
            return $"LupasReader - {_loc["tabs.library"]}";
        }
    }

    public bool IsReaderActive => ActiveTab?.IsReaderMode == true;
    public bool IsEpubActive => ActiveTab?.IsEpubMode == true;
    public bool IsExplorerActive => ActiveTab?.IsExplorerMode == true;
    public bool IsAnyReaderActive => ActiveTab?.IsAnyReaderMode == true;
    public bool ShowTabsBar => !IsFullscreen;

    public Func<Task<string?>>? RequestOpenFilePathAsync { get; set; }
    public Func<Task<string?>>? RequestOpenFolderPathAsync { get; set; }
    public Func<Task<string?>>? RequestSaveLibraryFileAsync { get; set; }
    public Func<Task<string?>>? RequestOpenLibraryFileAsync { get; set; }
    public Action<string>? CopyTextToClipboard { get; set; }

    /// <summary>Lee la imagen del portapapeles (bytes PNG) o null si no hay imagen. Lo instala la vista.</summary>
    public Func<Task<byte[]?>>? RequestClipboardImageAsync { get; set; }

    /// <summary>Habilita el item de menú "abrir imagen del portapapeles"; se actualiza al abrir el flyout.</summary>
    [ObservableProperty] private bool _canOpenClipboardImage;
    public event Action<string>? ThemeApplyRequested;
    public event Action? FullscreenToggleRequested;
    public event Action? MinimizeRequested;
    public event Action? MaximizeRestoreRequested;
    public event Action? CloseWindowRequested;

    public MainWindowViewModel(
        SettingsRepository settingsRepo,
        LibraryRepository libraryRepo,
        AppDatabase db,
        ThumbnailCacheRepository thumbCacheRepo,
        SessionRepository sessionRepo,
        EbookAnnotationRepository annotationRepo,
        EffectPresetRepository presetRepo,
        ImageProcessingService imgProc,
        LogService logService,
        ITtsService ttsService,
        DictionaryService dictionaryService,
        LocalizationService loc,
        AppSettings settings,
        LibraryViewModel library,
        ExplorerViewModel explorer,
        SettingsViewModel settingsVm,
        HelpDialogViewModel helpVm,
        ExportDialogViewModel exportVm,
        BatchExportViewModel batchExportVm,
        ShortcutService shortcuts,
        IOcrService? ocrService = null,
        ITranslationService? translationService = null)
    {
        _settingsRepo = settingsRepo;
        _libraryRepo = libraryRepo;
        _libraryBackup = new LibraryBackupService(db, libraryRepo, imgProc, logService);
        _thumbCacheRepo = thumbCacheRepo;
        _sessionRepo = sessionRepo;
        _annotationRepo = annotationRepo;
        _presetRepo = presetRepo;
        _imgProc = imgProc;
        _logService = logService;
        _ttsService = ttsService;
        _dictionaryService = dictionaryService;
        _ocrService = ocrService ?? OcrServiceFactory.Create();
        _translationService = translationService;
        _loc = loc;
        _settings = settings;
        Library = library;
        Explorer = explorer;
        SettingsVm = settingsVm;
        HelpVm = helpVm;
        Shortcuts = shortcuts;
        ExportVm = exportVm;
        BatchExportVm = batchExportVm;

        _loc.SetLanguage(_settings.Language);
        _loc.PropertyChanged += (_, _) => OnPropertyChanged(nameof(WindowTitle));
        Explorer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ExplorerViewModel.CurrentPath) && ActiveTab?.IsExplorerMode == true)
                OnPropertyChanged(nameof(WindowTitle));
        };
        UpdateNightOverlay();

        Library.ComicOpenRequested += fp => _ = OpenComicAsync(fp);
        Library.ToastRequested += ShowToast;
        Library.OpenInExplorerRequested += ShowFolderInExplorer;
        Library.CopyPathRequested += fp => CopyTextToClipboard?.Invoke(fp);
        Library.SendToBatchExportRequested += paths =>
        {
            if (BatchExportVm.IsProgressModalOpen || BatchExportVm.IsConverting) return;
            BatchExportVm.Open();
            BatchExportVm.AddFiles(paths);
        };
        Explorer.FileOpenRequested += fp => _ = OpenComicAsync(fp, openInNewTabIfReading: true, addToLibrary: _settings.AddToLibraryFromExplorer);
        Explorer.SendToBatchExportRequested += paths =>
        {
            if (BatchExportVm.IsProgressModalOpen || BatchExportVm.IsConverting) return;
            BatchExportVm.Open();
            BatchExportVm.AddFiles(paths);
        };
        Explorer.SendFoldersToBatchExportRequested += folders =>
        {
            if (BatchExportVm.IsProgressModalOpen || BatchExportVm.IsConverting) return;
            BatchExportVm.Open();
            BatchExportVm.AddFolders(folders, recursive: true);
        };
        Explorer.LibraryChanged += () => Library.Refresh();
        Library.LibraryRefreshed += () => Explorer.InvalidateLibraryCache();
        Explorer.AlertRequested += ShowAlert;
        Explorer.CopyTextRequested += text => CopyTextToClipboard?.Invoke(text);
        Explorer.SettingsRequested += () => SettingsVm.Toggle();
        Explorer.BatchExportRequested += OpenBatchExport;
        BatchExportVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BatchExportViewModel.IsProgressModalOpen))
                Explorer.IsBatchExportBusy = BatchExportVm.IsProgressModalOpen;
        };

        SettingsVm.ThemeChanged += theme =>
        {
            ThemeApplyRequested?.Invoke(theme);
            ActiveTab?.Reader?.ApplyReaderBackground();
        };
        SettingsVm.LibraryCardScaleChanged += idx => Library.SetCardScaleIndex(idx, persist: false);
        Library.CardScaleChanged += () => SettingsVm.LoadFromAppSettings();
        SettingsVm.NightFilterChanged += UpdateNightOverlay;
        SettingsVm.ShowThumbFoldersChanged += () =>
        {
            foreach (var t in Tabs)
                t.Reader?.RefreshThumbFolderVisibility();
        };
        SettingsVm.PluginsChanged += () =>
        {
            foreach (var t in Tabs)
            {
                t.Reader?.RefreshOcrEngineOptions();
                t.Reader?.RefreshOcrTtsVoices();
                t.EpubReader?.RefreshTtsVoices();
            }
        };
        ExportVm.ShowNotification = ShowAlert;

        var firstTab = new TabViewModel(_loc) { IsActive = true };
        Tabs.Add(firstTab);
        _tabHistory.Add(firstTab);
        ActiveTab = firstTab;
    }

    private void UpdateNightOverlay()
    {
        NightFilterEnabled = _settings.NightFilter;
        NightOverlayOpacity = Math.Clamp(_settings.NightFilterIntensity / 100.0 * 0.65, 0.03, 0.55);
    }

    public async Task InitializeSessionAsync(string? initialCliFile)
    {
        bool hasCliFile = !string.IsNullOrWhiteSpace(initialCliFile) &&
                          (File.Exists(initialCliFile) || Directory.Exists(initialCliFile));

        var savedTabs = _sessionRepo.GetTabs();
        if (savedTabs.Count > 0)
        {
            _isRestoringSession = true;
            TabViewModel? targetActive = null;
            try
            {
                bool firstUsed = false;

                foreach (var st in savedTabs)
                {
                    if (string.Equals(st.FilePath, "library://", StringComparison.OrdinalIgnoreCase))
                    {
                        var libTab = AcquireInitTab(ref firstUsed);
                        libTab.ResetToLibrary();
                        if (st.IsActive)
                            targetActive = libTab;
                        continue;
                    }

                    if (st.FilePath.StartsWith("explorer://", StringComparison.OrdinalIgnoreCase))
                    {
                        var expTab = AcquireInitTab(ref firstUsed);
                        expTab.SetPending(st.FilePath, 0);
                        if (st.IsActive)
                            targetActive = expTab;
                        continue;
                    }

                    if (!File.Exists(st.FilePath) && !Directory.Exists(st.FilePath)) continue;
                    var tab = AcquireInitTab(ref firstUsed);
                    tab.SetPending(st.FilePath, st.CurrentPage, st.AddToLibrary);
                    if (st.IsActive)
                        targetActive = tab;
                }

                targetActive ??= Tabs.Count > 0 ? Tabs[0] : null;
                if (targetActive is not null && !hasCliFile)
                {
                    if (ReferenceEquals(ActiveTab, targetActive))
                        RefreshActiveTabView();
                    else
                        ActivateTab(targetActive);

                    if (targetActive.IsPending)
                        await MaterializePendingTabAsync(targetActive, silentErrors: true);
                }
            }
            finally
            {
                _isRestoringSession = false;
                PersistSession();
            }
        }
        else if (!hasCliFile)
        {
            _libraryLoadedOnce = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(
                () => Library.Refresh(),
                Avalonia.Threading.DispatcherPriority.Background);
        }

        if (hasCliFile)
        {
            await OpenComicAsync(initialCliFile!, addToLibrary: _settings.AddToLibraryFromExternal);
        }
    }

    private TabViewModel AcquireInitTab(ref bool firstUsed)
    {
        if (!firstUsed && Tabs.Count > 0)
        {
            firstUsed = true;
            return Tabs[0];
        }
        firstUsed = true;
        var tab = new TabViewModel(_loc);
        Tabs.Add(tab);
        return tab;
    }

    private async Task MaterializePendingTabAsync(TabViewModel tab, bool silentErrors = false)
    {
        if (!tab.IsPending || !_materializingTabs.Add(tab))
            return;

        try
        {
            if (tab.IsPendingExplorer)
            {
                string targetDir = tab.PendingPath!["explorer://".Length..];
                tab.SetExplorer(Explorer);
                if (!Explorer.RestoreSessionFolder(targetDir) && !string.IsNullOrWhiteSpace(targetDir))
                    ShowAlert(_loc.Translate("explorer.sessionDirUnavailable", ("path", targetDir)));
                if (ReferenceEquals(ActiveTab, tab))
                    RefreshActiveTabView();
                PersistSession();
                return;
            }

            string fp = tab.PendingPath!;
            int page = tab.PendingPage;
            bool addToLibrary = tab.PendingAddToLibrary;
            bool ok = await OpenComicInTabAsync(fp, tab, forcePage: page, silentErrors: silentErrors, activate: ReferenceEquals(ActiveTab, tab), addToLibrary: addToLibrary);
            if (!ok && Tabs.Count > 1 && Tabs.Contains(tab))
                CloseTab(tab);
            PersistSession();
        }
        finally
        {
            _materializingTabs.Remove(tab);
        }
    }

    partial void OnActiveTabChanged(TabViewModel? value)
    {
        foreach (var t in Tabs)
            t.IsActive = ReferenceEquals(t, value);

        RefreshActiveTabView();
    }

    private void RefreshActiveTabView(bool renderComic = true)
    {
        var value = ActiveTab;
        if (_observedEpubVm is not null)
        {
            _observedEpubVm.PropertyChanged -= OnObservedEpubPropertyChanged;
            _observedEpubVm = null;
        }

        SettingsVm.AttachReader(value?.Reader);
        if (value?.Reader is not null)
        {
            value.Reader.SetWindowVisualState(IsFullscreen, BarsHidden);
            if (renderComic)
                _ = value.Reader.RenderCurrentPageAsync();
        }
        else if (value?.EpubReader is not null)
        {
            _observedEpubVm = value.EpubReader;
            _observedEpubVm.PropertyChanged += OnObservedEpubPropertyChanged;
            value.EpubReader.SetWindowVisualState(IsFullscreen, BarsHidden);
        }
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(IsReaderActive));
        OnPropertyChanged(nameof(IsEpubActive));
        OnPropertyChanged(nameof(IsExplorerActive));
        OnPropertyChanged(nameof(IsAnyReaderActive));
        if (value?.IsExplorerMode == true)
            Explorer.RefreshLibraryBadges();
        else if (value is not null && !value.IsAnyReaderMode && !_libraryLoadedOnce && !_isRestoringSession)
        {
            _libraryLoadedOnce = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(
                () => Library.Refresh(),
                Avalonia.Threading.DispatcherPriority.Background);
        }
    }

    private void OnObservedEpubPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EpubReaderViewModel.CurrentChapterTitle) or nameof(EpubReaderViewModel.BookTitle))
            OnPropertyChanged(nameof(WindowTitle));
    }

    public void ActivateTab(TabViewModel tab)
    {
        _tabHistory.Remove(tab);
        _tabHistory.Add(tab);

        if (ReferenceEquals(ActiveTab, tab))
        {
            if (tab.IsPending && !_isRestoringSession)
                _ = MaterializePendingTabAsync(tab);
            return;
        }
        ActiveTab?.Reader?.SaveProgressNow();
        ActiveTab?.EpubReader?.SaveProgressNow();
        ActiveTab = tab;
        if (tab.IsPending && !_isRestoringSession)
            _ = MaterializePendingTabAsync(tab);
        PersistSession();
    }

    [RelayCommand]
    public void NewTab()
    {
        ActiveTab?.Reader?.SaveProgressNow();
        ActiveTab?.EpubReader?.SaveProgressNow();
        var tab = new TabViewModel(_loc);
        Tabs.Add(tab);
        ActivateTab(tab);
        Library.Refresh();
    }

    [RelayCommand]
    public void SelectTab(TabViewModel tab) => ActivateTab(tab);

    public void MoveTab(TabViewModel tab, int targetIndex)
    {
        int oldIndex = Tabs.IndexOf(tab);
        if (oldIndex < 0) return;
        int clamped = Math.Clamp(targetIndex, 0, Tabs.Count - 1);
        if (oldIndex == clamped) return;
        Tabs.Move(oldIndex, clamped);
        PersistSession();
    }

    [RelayCommand]
    public void CloseTab(TabViewModel? tab)
    {
        tab ??= ActiveTab;
        if (tab is null) return;

        int idx = Tabs.IndexOf(tab);
        if (idx < 0) return;

        bool closingActive = ReferenceEquals(tab, ActiveTab);
        Tabs.Remove(tab);
        _tabHistory.Remove(tab);
        tab.Dispose();

        if (Tabs.Count == 0)
        {
            var fresh = new TabViewModel(_loc);
            Tabs.Add(fresh);
            ActivateTab(fresh);
            Library.Refresh();
        }
        else if (closingActive)
        {
            var next = _tabHistory.LastOrDefault(t => Tabs.Contains(t))
                       ?? Tabs[Math.Min(idx, Tabs.Count - 1)];
            ActivateTab(next);
        }

        PersistSession();
    }

    public void SwitchRelativeTab(int delta)
    {
        if (Tabs.Count <= 1 || ActiveTab is null) return;
        int idx = Tabs.IndexOf(ActiveTab);
        int nextIdx = (idx + delta + Tabs.Count) % Tabs.Count;
        ActivateTab(Tabs[nextIdx]);
    }

    public bool AddToLibraryFromExternal => _settings.AddToLibraryFromExternal;

    [RelayCommand]
    public async Task OpenFileDialogAsync()
    {
        if (RequestOpenFilePathAsync is null) return;
        string? fp = await RequestOpenFilePathAsync();
        if (!string.IsNullOrWhiteSpace(fp))
            await OpenComicAsync(fp, addToLibrary: _settings.AddToLibraryFromExternal);
    }

    [RelayCommand]
    public async Task OpenFolderDialogAsync()
    {
        if (RequestOpenFolderPathAsync is null) return;
        string? folder = await RequestOpenFolderPathAsync();
        if (!string.IsNullOrWhiteSpace(folder))
            await OpenComicAsync(folder, addToLibrary: _settings.AddToLibraryFromExternal);
    }

    /// <summary>
    /// Refresca el estado del item de menú "abrir imagen del portapapeles".
    /// Se invoca cada vez que se abre el flyout del botón de nueva pestaña.
    /// </summary>
    public async Task RefreshClipboardImageStateAsync()
    {
        if (!PlatformService.ClipboardHasImage())
        {
            CanOpenClipboardImage = false;
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            // La comprobación Win32 ya es fiable.
            CanOpenClipboardImage = true;
            return;
        }

        byte[]? bytes = RequestClipboardImageAsync is null ? null : await RequestClipboardImageAsync();
        CanOpenClipboardImage = bytes is { Length: > 0 };
    }

    /// <summary>
    /// Abre la imagen del portapapeles como un cómic efímero de una sola página en
    /// una pestaña nueva. No se añade a la biblioteca ni guarda progreso, y el
    /// lector se abre directamente, sin overlay de progreso.
    /// </summary>
    [RelayCommand]
    public async Task OpenClipboardComicAsync()
    {
        byte[]? bytes = RequestClipboardImageAsync is null ? null : await RequestClipboardImageAsync();
        if (bytes is not { Length: > 0 })
        {
            ShowAlert(_loc["clipboard.noImage"]);
            return;
        }

        bool decodable = await Task.Run(() =>
        {
            try
            {
                using var bmp = SKBitmap.Decode(bytes);
                return bmp is not null && bmp.Width > 0 && bmp.Height > 0;
            }
            catch
            {
                return false;
            }
        });
        if (!decodable)
        {
            ShowAlert(_loc["clipboard.noImage"]);
            return;
        }

        NewTab();
        if (ActiveTab is not { } tab) return;
        await OpenClipboardInTabAsync(bytes, tab);
    }

    private async Task<bool> OpenClipboardInTabAsync(byte[] pngBytes, TabViewModel targetTab)
    {
        if (!Tabs.Contains(targetTab)) return false;

        var source = new ClipboardComicSource(pngBytes);
        var comicImg = ComicImageSettings.FromDefaults(_settings);
        var reader = new ReaderViewModel(
            source,
            _imgProc,
            _libraryRepo,
            _thumbCacheRepo,
            _settings,
            _loc,
            comicImg,
            0,
            PersistSession,
            _logService,
            _annotationRepo,
            _settingsRepo,
            _presetRepo,
            _ocrService,
            _ttsService,
            _translationService,
            isNotInLibrary: true,
            isFromClipboard: true);

        AttachReaderEvents(reader);
        targetTab.SetReader(reader);
        PersistSession();

        if (ReferenceEquals(ActiveTab, targetTab))
            RefreshActiveTabView(renderComic: false);
        else
            ActivateTab(targetTab);

        await reader.RenderCurrentPageAsync();
        return true;
    }

    public async Task OpenAdjacentComicAsync(int delta)
    {
        if (ActiveTab?.Reader is not { } reader) return;
        if (reader.IsFromClipboard) return;
        var nextPath = ComicSourceHelpers.FindSiblingComic(reader.ComicPath, delta);
        if (string.IsNullOrEmpty(nextPath))
        {
            reader.ShowHud(_loc[delta > 0 ? "hud.noNextComic" : "hud.noPrevComic"], force: true);
            return;
        }

        var existing = Tabs.FirstOrDefault(t =>
            t.IsReaderMode &&
            string.Equals(t.Reader?.ComicPath, nextPath, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            ActivateTab(existing);
            return;
        }

        await OpenComicInTabAsync(nextPath, ActiveTab);
    }

    public async Task<bool> OpenComicAsync(string filePath, bool openInNewTabIfReading = true, bool? addToLibrary = null)
    {
        bool shouldAdd = addToLibrary ?? _settings.AddToLibraryFromExternal;
        // Si el elemento se abre desde una pestaña de Biblioteca, recordarla para poder
        // cerrarla después cuando existan más pestañas de tipo Biblioteca.
        TabViewModel? sourceLibraryTab = ActiveTab is { } active && !active.IsAnyReaderMode ? active : null;

        var existing = Tabs.FirstOrDefault(t =>
            (t.IsReaderMode && string.Equals(t.Reader?.ComicPath, filePath, StringComparison.OrdinalIgnoreCase)) ||
            (t.IsEpubMode && string.Equals(t.EpubReader?.BookPath, filePath, StringComparison.OrdinalIgnoreCase)) ||
            (t.IsPending && !t.IsPendingExplorer && string.Equals(t.PendingPath, filePath, StringComparison.OrdinalIgnoreCase)));
        if (existing is not null)
        {
            ActivateTab(existing);
            TryCloseRedundantLibraryTab(sourceLibraryTab, excludeTab: existing);
            return true;
        }

        bool createdNewTab = false;
        if (openInNewTabIfReading && ActiveTab is not null)
        {
            NewTab();
            createdNewTab = true;
        }

        var tab = ActiveTab ?? Tabs[0];
        bool ok = await OpenComicInTabAsync(filePath, tab, addToLibrary: shouldAdd);
        if (ok)
        {
            TryCloseRedundantLibraryTab(sourceLibraryTab, excludeTab: tab);
        }
        else if (createdNewTab && Tabs.Count > 1 && Tabs.Contains(tab))
        {
            CloseTab(tab);
        }
        return ok;
    }

    private void AttachReaderEvents(ReaderViewModel reader)
    {
        reader.ExportRequested += () =>
        {
            if (ActiveTab?.Reader is { } r)
                ExportVm.OpenForComic(r.Source, r.ComicTitle, r.ComicImage);
        };
        reader.SettingsRequested += () => SettingsVm.Toggle();
        reader.HelpRequested += () => HelpVm.Open();
        reader.FullscreenRequested += ToggleFullscreen;
        reader.OpenFolderInExplorerRequested += ShowFolderInExplorer;
        reader.ThumbSettingsChanged += () =>
        {
            _settingsRepo.Set(nameof(AppSettings.ThumbSize), _settings.ThumbSize);
            _settingsRepo.Set(nameof(AppSettings.ThumbPanelWidth), _settings.ThumbPanelWidth);
            SettingsVm.LoadFromAppSettings();
        };
        reader.BoundaryReached += delta => HandleComicBoundary(reader, delta);
        reader.CoverUpdated += () => Library.Refresh();
        reader.AddedToLibrary += () =>
        {
            if (_libraryLoadedOnce) Library.Refresh();
            PersistSession();
        };
    }

    /// <summary>
    /// Cierra la pestaña de Biblioteca desde la que se abrió un elemento, pero solo
    /// si había más pestañas de tipo Biblioteca además de ella. Si era la única,
    /// se queda abierta como hasta ahora.
    /// </summary>
    private void TryCloseRedundantLibraryTab(TabViewModel? sourceTab, TabViewModel excludeTab)
    {
        if (sourceTab is null ||
            ReferenceEquals(sourceTab, excludeTab) ||
            !Tabs.Contains(sourceTab))
        {
            return;
        }

        bool hasOtherLibraryTab = Tabs.Any(t =>
            !ReferenceEquals(t, sourceTab) &&
            !ReferenceEquals(t, excludeTab) &&
            !t.IsAnyReaderMode);
        if (hasOtherLibraryTab)
            CloseTab(sourceTab);
    }

    private async Task<bool> OpenComicInTabAsync(
        string filePath,
        TabViewModel targetTab,
        int? forcePage = null,
        bool silentErrors = false,
        bool activate = true,
        bool addToLibrary = true)
    {
        if (!File.Exists(filePath) && !Directory.Exists(filePath))
        {
            if (!silentErrors)
            {
                if (_libraryRepo.GetByPath(filePath) is not null)
                {
                    _pendingMissingFilePath = filePath;
                    MissingFilePromptText = _loc.Translate("library.missingRemovePrompt", ("path", filePath));
                    IsMissingFileDialogOpen = true;
                }
                else
                {
                    ShowAlert(_loc.Translate("err.open", ("error", filePath)));
                }
            }
            return false;
        }

        LoadingMessage = _loc["loading.extracting"];
        IsLoading = true;

        IComicSource? source = null;
        EpubBook? epubBook = null;
        try
        {
            if (ComicSourceHelpers.IsEbookFile(filePath))
            {
                epubBook = await Task.Run(() => EpubBook.OpenDocument(filePath));
                if (epubBook.IsComicLike)
                {
                    source = new EpubComicSource(epubBook);
                    epubBook = null;
                }
                else if (epubBook.Chapters.Count == 0)
                {
                    throw new InvalidOperationException(_loc["err.noPages"]);
                }
            }
            else
            {
                source = await Task.Run(() => ComicSourceFactory.Open(filePath));
                if (source.Pages.Count == 0)
                    throw new InvalidOperationException(_loc["err.noPages"]);
            }
        }
        catch (Exception ex)
        {
            source?.Dispose();
            epubBook?.Dispose();
            IsLoading = false;
            _logService.Error("OpenFile", $"Error al abrir '{filePath}'", ex);
            if (!silentErrors)
                ShowAlert(_loc.Translate("err.open", ("error", ex.Message)));
            return false;
        }

        IsLoading = false;

        if (!Tabs.Contains(targetTab))
        {
            source?.Dispose();
            epubBook?.Dispose();
            return false;
        }

        if (epubBook is not null)
            return OpenEpubInTab(epubBook, filePath, targetTab, forcePage, activate, addToLibrary);

        var existingLib = _libraryRepo.GetByPath(filePath);
        bool isNotInLibrary = !addToLibrary && existingLib is null;
        int savedPage = forcePage ?? existingLib?.CurrentPage ?? 0;
        var comicImg = existingLib?.ImageSettings?.Clone() ?? ComicImageSettings.FromDefaults(_settings);

        if (!isNotInLibrary)
        {
            _libraryRepo.TouchOpened(filePath, source!.Pages.Count, comicImg, source.Metadata);
            if (_libraryLoadedOnce) Library.Refresh();
        }

        int initialIdx = forcePage.HasValue
            ? Math.Clamp(savedPage, 0, source!.Pages.Count - 1)
            : (_settings.ContinuePrevious == ContinueBehavior.Auto ? Math.Clamp(savedPage, 0, source!.Pages.Count - 1) : 0);

        var reader = new ReaderViewModel(
            source!,
            _imgProc,
            _libraryRepo,
            _thumbCacheRepo,
            _settings,
            _loc,
            comicImg,
            initialIdx,
            PersistSession,
            _logService,
            _annotationRepo,
            _settingsRepo,
            _presetRepo,
            _ocrService,
            _ttsService,
            _translationService,
            isNotInLibrary);

        AttachReaderEvents(reader);

        targetTab.SetReader(reader);
        PersistSession();
        if (!isNotInLibrary)
            _ = reader.EnsureCoverIfMissingAsync();

        if (!activate)
            return true;

        if (ReferenceEquals(ActiveTab, targetTab))
            RefreshActiveTabView(renderComic: false);
        else
            ActivateTab(targetTab);

        if (!forcePage.HasValue && savedPage > 0 && _settings.ContinuePrevious == ContinueBehavior.Ask)
        {
            _continueSavedPage = Math.Clamp(savedPage, 0, source!.Pages.Count - 1);
            _pendingContinueReader = reader;
            _pendingContinueEpub = null;
            ContinuePromptText = _loc.Translate("continue.prompt", ("page", _continueSavedPage + 1));
            IsContinueDialogOpen = true;
            await reader.RenderCurrentPageAsync();
        }
        else
        {
            await reader.RenderCurrentPageAsync();
        }

        return true;
    }

    private bool OpenEpubInTab(
        EpubBook book,
        string filePath,
        TabViewModel targetTab,
        int? forceChapter,
        bool activate,
        bool addToLibrary = true)
    {
        var existingLib = _libraryRepo.GetByPath(filePath);
        bool isNotInLibrary = !addToLibrary && existingLib is null;
        string dbFilePath = existingLib?.FilePath ?? filePath;
        int savedChapter = forceChapter ?? existingLib?.CurrentPage ?? 0;
        var comicImg = existingLib?.ImageSettings?.Clone() ?? ComicImageSettings.FromDefaults(_settings);
        var ebookSettings = existingLib?.EbookSettings?.Clone() ?? EbookReaderSettings.FromDefaults(_settings);

        if (!isNotInLibrary)
        {
            _libraryRepo.TouchOpened(dbFilePath, book.Chapters.Count, comicImg, book.Metadata);
            if (existingLib?.EbookSettings is null)
                _libraryRepo.SaveEbookSettings(dbFilePath, ebookSettings);
            if (existingLib?.CoverBytes is not { Length: > 0 })
            {
                var cover = book.GetOrRenderCoverBytes();
                if (cover is { Length: > 0 })
                    _libraryRepo.UpdateCoverIfMissing(dbFilePath, cover);
            }
            if (_libraryLoadedOnce) Library.Refresh();
        }

        int initialIdx = forceChapter.HasValue
            ? Math.Clamp(savedChapter, 0, Math.Max(0, book.Chapters.Count - 1))
            : (_settings.ContinuePrevious == ContinueBehavior.Auto
                ? Math.Clamp(savedChapter, 0, Math.Max(0, book.Chapters.Count - 1))
                : 0);

        var epubVm = new EpubReaderViewModel(
            book,
            _libraryRepo,
            _settingsRepo,
            _settings,
            _loc,
            initialIdx,
            PersistSession,
            _annotationRepo,
            _ttsService,
            _dictionaryService,
            ebookSettings,
            isNotInLibrary);

        epubVm.SettingsRequested += () => SettingsVm.Toggle();
        epubVm.HelpRequested += () => HelpVm.Open();
        epubVm.FullscreenRequested += ToggleFullscreen;
        epubVm.OpenFolderInExplorerRequested += ShowFolderInExplorer;
        epubVm.AddedToLibrary += () =>
        {
            if (_libraryLoadedOnce) Library.Refresh();
            PersistSession();
        };

        targetTab.SetEpubReader(epubVm);
        PersistSession();

        if (!activate)
            return true;

        if (ReferenceEquals(ActiveTab, targetTab))
            RefreshActiveTabView();
        else
            ActivateTab(targetTab);

        if (!forceChapter.HasValue && savedChapter > 0 && _settings.ContinuePrevious == ContinueBehavior.Ask)
        {
            _continueSavedPage = Math.Clamp(savedChapter, 0, Math.Max(0, book.Chapters.Count - 1));
            _pendingContinueReader = null;
            _pendingContinueEpub = epubVm;
            ContinuePromptText = _loc.Translate("continue.prompt", ("page", _continueSavedPage + 1));
            IsContinueDialogOpen = true;
        }

        return true;
    }

    [RelayCommand]
    private void ContinueFromSaved()
    {
        IsContinueDialogOpen = false;
        if (_pendingContinueReader is not null)
        {
            _pendingContinueReader.GoToPage(_continueSavedPage);
            _pendingContinueReader = null;
        }
        else if (_pendingContinueEpub is not null)
        {
            _pendingContinueEpub.GoToChapter(_continueSavedPage);
            _pendingContinueEpub = null;
        }
    }

    [RelayCommand]
    private void ContinueFromBeginning()
    {
        IsContinueDialogOpen = false;
        _pendingContinueReader = null;
        _pendingContinueEpub = null;
    }

    private void HandleComicBoundary(ReaderViewModel reader, int delta)
    {
        if (reader.IsFromClipboard) return;
        if (_settings.EndOfComicAction == EndOfComicBehavior.None)
            return;
        if (IsAdjacentComicDialogOpen || IsContinueDialogOpen || IsAlertOpen || IsLoading)
            return;

        var sibling = ComicSourceHelpers.FindSiblingComic(reader.ComicPath, delta);
        if (sibling is null)
        {
            reader.ShowHud(_loc[delta > 0 ? "hud.noNextComic" : "hud.noPrevComic"], force: true);
            return;
        }

        if (_settings.EndOfComicAction == EndOfComicBehavior.Auto)
        {
            _ = OpenComicAsync(sibling, openInNewTabIfReading: false, addToLibrary: !reader.IsNotInLibrary);
            return;
        }

        _pendingAdjacentComicPath = sibling;
        AdjacentComicPromptText = _loc[delta > 0 ? "adjacent.nextMsg" : "adjacent.prevMsg"];
        AdjacentComicName = Path.GetFileName(sibling);
        IsAdjacentComicDialogOpen = true;
    }

    [RelayCommand]
    private async Task ConfirmAdjacentComicAsync()
    {
        IsAdjacentComicDialogOpen = false;
        var path = _pendingAdjacentComicPath;
        _pendingAdjacentComicPath = null;
        if (!string.IsNullOrEmpty(path))
            await OpenComicAsync(path, openInNewTabIfReading: false, addToLibrary: !(ActiveTab?.Reader?.IsNotInLibrary ?? false));
    }

    [RelayCommand]
    private void CancelAdjacentComic()
    {
        IsAdjacentComicDialogOpen = false;
        _pendingAdjacentComicPath = null;
    }

    [RelayCommand]
    public void ToggleTheme()
    {
        string next = _settings.Theme == "dark" ? "light" : "dark";
        _settings.Theme = next;
        _settingsRepo.Set(nameof(AppSettings.Theme), next);
        SettingsVm.LoadFromAppSettings();
        ThemeApplyRequested?.Invoke(next);
        ActiveTab?.Reader?.ApplyReaderBackground();
    }

    [RelayCommand]
    public void ToggleNightFilter()
    {
        _settings.NightFilter = !_settings.NightFilter;
        _settingsRepo.Set(nameof(AppSettings.NightFilter), _settings.NightFilter);
        if (ActiveTab?.Reader is { } r) r.NightFilter = _settings.NightFilter;
        SettingsVm.LoadFromAppSettings();
        UpdateNightOverlay();
    }

    [RelayCommand]
    public void ToggleFullscreen() => FullscreenToggleRequested?.Invoke();

    public void OnWindowFullscreenChanged(bool isFullscreen)
    {
        IsFullscreen = isFullscreen;
        if (!isFullscreen) BarsHidden = false;
        OnPropertyChanged(nameof(ShowTabsBar));
        ActiveTab?.Reader?.SetWindowVisualState(IsFullscreen, BarsHidden);
        ActiveTab?.EpubReader?.SetWindowVisualState(IsFullscreen, BarsHidden);
        if (isFullscreen && IsReaderActive)
            ActiveTab?.Reader?.ShowHud(_loc["hud.fullscreen"]);
        else if (isFullscreen && IsEpubActive)
            ActiveTab?.EpubReader?.ShowHud(_loc["hud.fullscreen"]);
    }

    public void ToggleBarsVisibility()
    {
        BarsHidden = false;
        ActiveTab?.Reader?.SetWindowVisualState(IsFullscreen, false);
        ActiveTab?.EpubReader?.SetWindowVisualState(IsFullscreen, false);
    }

    public void ReturnActiveTabToLibrary()
    {
        if (ActiveTab is null || !ActiveTab.IsAnyReaderMode) return;
        BarsHidden = false;
        ActiveTab.ResetToLibrary();
        SettingsVm.AttachReader(null);
        OnPropertyChanged(nameof(IsReaderActive));
        OnPropertyChanged(nameof(IsEpubActive));
        OnPropertyChanged(nameof(IsExplorerActive));
        OnPropertyChanged(nameof(IsAnyReaderActive));
        Library.Refresh();
        Explorer.RefreshLibraryBadges();
        PersistSession();
    }

    [RelayCommand]
    public void OpenExplorerTab()
    {
        var existing = Tabs.FirstOrDefault(t => t.IsExplorerMode || t.IsPendingExplorer);
        if (existing is not null)
        {
            ActivateTab(existing);
            return;
        }

        ActiveTab?.Reader?.SaveProgressNow();
        ActiveTab?.EpubReader?.SaveProgressNow();
        var tab = new TabViewModel(_loc);
        tab.SetExplorer(Explorer);
        Tabs.Add(tab);
        ActivateTab(tab);
        PersistSession();
    }

    private void ShowFolderInExplorer(string path)
    {
        string? folder = File.Exists(path)
            ? Path.GetDirectoryName(path)
            : (Directory.Exists(path)
                ? Path.GetDirectoryName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? path
                : Path.GetDirectoryName(path));
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            return;
        OpenExplorerTab();
        Explorer.NavigateTo(folder);
    }

    [RelayCommand]
    private void MinimizeWindow() => MinimizeRequested?.Invoke();

    [RelayCommand]
    private void MaximizeRestoreWindow() => MaximizeRestoreRequested?.Invoke();

    [RelayCommand]
    private void CloseWindow() => CloseWindowRequested?.Invoke();

    [RelayCommand]
    private void CloseAlert() => IsAlertOpen = false;

    [RelayCommand]
    private void OpenBatchExport()
    {
        if (BatchExportVm.IsProgressModalOpen || BatchExportVm.IsConverting) return;
        BatchExportVm.Open();
    }

    [RelayCommand]
    private void RequestClearLibrary()
    {
        if (!Library.IsEmpty)
            IsClearLibraryDialogOpen = true;
    }

    [RelayCommand]
    private void ConfirmClearLibrary()
    {
        IsClearLibraryDialogOpen = false;
        Library.ClearAll();
    }

    [RelayCommand]
    private void CancelClearLibrary() => IsClearLibraryDialogOpen = false;

    // ═══════════════════════════════════════════════════════════════
    // GUARDAR / CARGAR LIBRERÍA (JSON)
    // ═══════════════════════════════════════════════════════════════

    [RelayCommand]
    private async Task SaveLibraryAsync()
    {
        if (IsLoading) return;
        var saveDialog = RequestSaveLibraryFileAsync;
        string? path = saveDialog is not null ? await saveDialog.Invoke() : null;
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            LoadingMessage = _loc["library.exporting"];
            IsLoading = true;
            int count = await Task.Run(() => _libraryBackup.Export(path));
            ShowAlert(_loc.Translate("library.exportDone", ("count", count)));
        }
        catch (Exception ex)
        {
            _logService.Error("LibraryBackup", $"Error al guardar la librería en '{path}'", ex);
            ShowAlert(_loc.Translate("err.open", ("error", ex.Message)));
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private async Task RequestLoadLibraryAsync()
    {
        if (IsLoading) return;
        var openDialog = RequestOpenLibraryFileAsync;
        string? path = openDialog is not null ? await openDialog.Invoke() : null;
        if (string.IsNullOrWhiteSpace(path)) return;

        LibraryBackupData? data;
        try
        {
            data = await Task.Run(() => _libraryBackup.ReadBackup(path));
        }
        catch (Exception ex)
        {
            _logService.Error("LibraryBackup", $"Error al leer '{path}'", ex);
            data = null;
        }

        if (data is null || (data.Items.Count == 0 && data.Collections.Count == 0))
        {
            ShowAlert(_loc["library.importInvalid"]);
            return;
        }

        if (Library.IsEmpty)
        {
            // Librería vacía: no hay nada que preguntar, importar directamente.
            await ImportLibraryCoreAsync(path, replace: true, preloadedData: data);
        }
        else
        {
            _pendingImportPath = path;
            _pendingImportData = data;
            IsImportLibraryDialogOpen = true;
        }
    }

    [RelayCommand]
    private async Task ConfirmImportKeepLibraryAsync()
    {
        IsImportLibraryDialogOpen = false;
        await ImportLibraryCoreAsync(_pendingImportPath, replace: false, preloadedData: _pendingImportData);
    }

    [RelayCommand]
    private async Task ConfirmImportReplaceLibraryAsync()
    {
        IsImportLibraryDialogOpen = false;
        await ImportLibraryCoreAsync(_pendingImportPath, replace: true, preloadedData: _pendingImportData);
    }

    [RelayCommand]
    private void CancelImportLibrary()
    {
        IsImportLibraryDialogOpen = false;
        _pendingImportPath = null;
        _pendingImportData = null;
    }

    private async Task ImportLibraryCoreAsync(string? path, bool replace, LibraryBackupData? preloadedData = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            LoadingMessage = _loc["library.importing"];
            IsLoading = true;

            var data = preloadedData
                ?? await Task.Run(() => _libraryBackup.ReadBackup(path))
                ?? throw new InvalidOperationException(_loc["library.importInvalid"]);

            var stats = await Task.Run(() => _libraryBackup.Import(data, replace));

            // Recrear las portadas desde los ficheros originales.
            LoadingMessage = _loc["library.regenCovers"];
            var paths = replace ? data.Items.Select(i => i.FilePath).ToList() : stats.AddedPaths;
            await _libraryBackup.RegenerateCoversAsync(paths);

            Library.Refresh();
            ShowAlert(_loc.Translate("library.importDone", ("added", stats.Added), ("skipped", stats.Skipped)));
        }
        catch (Exception ex)
        {
            _logService.Error("LibraryBackup", $"Error al cargar la librería desde '{path}'", ex);
            ShowAlert(_loc.Translate("err.open", ("error", ex.Message)));
        }
        finally
        {
            IsLoading = false;
            _pendingImportPath = null;
            _pendingImportData = null;
        }
    }

    private string? _pendingImportPath;
    private LibraryBackupData? _pendingImportData;

    [RelayCommand]
    private void ConfirmRemoveMissing()
    {
        IsMissingFileDialogOpen = false;
        var path = _pendingMissingFilePath;
        _pendingMissingFilePath = null;
        if (!string.IsNullOrEmpty(path))
            Library.RemoveByPath(path);
    }

    [RelayCommand]
    private void CancelRemoveMissing()
    {
        IsMissingFileDialogOpen = false;
        _pendingMissingFilePath = null;
    }

    public void ShowAlert(string message)
    {
        Dispatcher.UIThread.Post(() =>
        {
            AlertText = message;
            IsAlertOpen = true;
        });
    }

    /// <summary>Toast global no modal (abajo-centro) con auto-oculto a los 3 s.</summary>
    public void ShowToast(string message)
    {
        Dispatcher.UIThread.Post(() =>
        {
            ToastMessage = message;
            IsToastVisible = true;

            _toastCts?.Cancel();
            _toastCts?.Dispose();
            _toastCts = new CancellationTokenSource();
            var ct = _toastCts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(3000, ct).ConfigureAwait(false);
                    Dispatcher.UIThread.Post(() => IsToastVisible = false);
                }
                catch (OperationCanceledException) { }
            }, ct);
        });
    }

    public void PersistSession()
    {
        if (_isRestoringSession) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(PersistSession);
            return;
        }
        var list = new List<SessionTabEntry>();
        int order = 0;
        bool savedLibrary = false;
        bool anyLibraryActive = Tabs.Any(x => !x.IsAnyReaderMode && ReferenceEquals(x, ActiveTab));
        foreach (var t in Tabs)
        {
            if (!t.IsAnyReaderMode)
            {
                if (!savedLibrary)
                {
                    savedLibrary = true;
                    list.Add(new SessionTabEntry
                    {
                        OrderIndex = order++,
                        FilePath = "library://",
                        CurrentPage = 0,
                        IsActive = anyLibraryActive
                    });
                }
            }
            else if (t.IsPending && !string.IsNullOrWhiteSpace(t.PendingPath))
            {
                list.Add(new SessionTabEntry
                {
                    OrderIndex = order++,
                    FilePath = t.PendingPath!,
                    CurrentPage = t.PendingPage,
                    IsActive = ReferenceEquals(t, ActiveTab),
                    AddToLibrary = t.PendingAddToLibrary
                });
            }
            else if (t.IsReaderMode && t.Reader is not null)
            {
                // Las pestañas de portapapeles son efímeras: no se restauran entre sesiones.
                if (t.Reader.IsFromClipboard)
                    continue;

                list.Add(new SessionTabEntry
                {
                    OrderIndex = order++,
                    FilePath = t.Reader.ComicPath,
                    CurrentPage = t.Reader.CurrentIndex,
                    IsActive = ReferenceEquals(t, ActiveTab),
                    AddToLibrary = !t.Reader.IsNotInLibrary
                });
            }
            else if (t.IsEpubMode && t.EpubReader is not null)
            {
                list.Add(new SessionTabEntry
                {
                    OrderIndex = order++,
                    FilePath = t.EpubReader.BookPath,
                    CurrentPage = t.EpubReader.CurrentChapterIndex,
                    IsActive = ReferenceEquals(t, ActiveTab),
                    AddToLibrary = !t.EpubReader.IsNotInLibrary
                });
            }
            else if (t.IsExplorerMode && t.Explorer is not null)
            {
                list.Add(new SessionTabEntry
                {
                    OrderIndex = order++,
                    FilePath = "explorer://" + t.Explorer.CurrentPath,
                    CurrentPage = 0,
                    IsActive = ReferenceEquals(t, ActiveTab)
                });
            }
        }
        _sessionRepo.SaveTabs(list);
    }

    public void SaveAllOnShutdown()
    {
        foreach (var t in Tabs)
        {
            t.Reader?.SaveProgressNow();
            t.EpubReader?.SaveProgressNow();
        }
        PersistSession();
        _settingsRepo.SaveAll(_settings);
    }
}
