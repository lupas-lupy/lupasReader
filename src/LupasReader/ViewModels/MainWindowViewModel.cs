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

public sealed partial class MainWindowViewModel : ViewModelBase, IDisposable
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
    private readonly bool _ownsOcrService;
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
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MaximizeRestoreGlyph))]
    [NotifyPropertyChangedFor(nameof(MaximizeRestoreToolTip))]
    private bool _isMaximized;
    [ObservableProperty] private bool _isLoading;

    public string MaximizeRestoreGlyph => IsMaximized ? "❐" : "☐";
    public string MaximizeRestoreToolTip => _loc[IsMaximized ? "win.restore" : "win.maximize"];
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

    [ObservableProperty] private bool _isDisableMultiExplorerDialogOpen;
    [ObservableProperty] private string _disableMultiExplorerPromptText = "";

    [ObservableProperty] private bool _isImportLibraryDialogOpen;

    [ObservableProperty] private bool _isMissingFileDialogOpen;
    [ObservableProperty] private string _missingFilePromptText = "";
    private string? _pendingMissingFilePath;

    [ObservableProperty] private bool _nightFilterEnabled;
    [ObservableProperty] private double _nightOverlayOpacity = 0.25;

    private EpubReaderViewModel? _observedEpubVm;
    private bool _libraryLoadedOnce;
    private readonly HashSet<TabViewModel> _materializingTabs = [];

    private sealed record ExplorerEventSubscription(
        System.ComponentModel.PropertyChangedEventHandler PropertyChanged,
        Action<string> FileOpenRequested,
        Action<IReadOnlyList<string>> SendToBatchExportRequested,
        Action<IReadOnlyList<string>> SendFoldersToBatchExportRequested,
        Action LibraryChanged,
        Action BookmarksChanged,
        Action<string> AlertRequested,
        Action<string> CopyTextRequested,
        Action SettingsRequested,
        Action BatchExportRequested);

    private readonly Dictionary<ExplorerViewModel, ExplorerEventSubscription> _attachedExplorers =
        new(ReferenceEqualityComparer.Instance);

    private ExplorerViewModel? _activeExplorer;
    public ExplorerViewModel ActiveExplorer => _activeExplorer ?? Explorer;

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
                var exp = ActiveTab.Explorer ?? Explorer;
                string path = !string.IsNullOrWhiteSpace(exp.CurrentPath)
                    ? exp.CurrentPath
                    : _loc["tabs.explorer"];
                return $"LupasReader - {path}";
            }
            return $"LupasReader - {_loc["tabs.library"]}";
        }
    }

    public bool IsReaderActive => ActiveTab?.IsReaderMode == true;
    public bool IsEpubActive => ActiveTab?.IsEpubMode == true;
    public bool IsDocumentReaderActive => IsReaderActive || IsEpubActive;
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
        _ownsOcrService = ocrService is null;
        _translationService = translationService;
        _loc = loc;
        _settings = settings;
        Library = library;
        Explorer = explorer;
        _activeExplorer = explorer;
        SettingsVm = settingsVm;
        HelpVm = helpVm;
        Shortcuts = shortcuts;
        ExportVm = exportVm;
        BatchExportVm = batchExportVm;

        _loc.SetLanguage(_settings.Language);
        _loc.PropertyChanged += OnLocalizationChanged;
        AttachExplorer(Explorer);
        UpdateNightOverlay();

        Library.ComicOpenRequested += fp => FireAndForget(OpenComicAsync(fp), "OpenComicFromLibrary", alertOnError: true);
        Library.ToastRequested += ShowToast;
        Library.OpenInExplorerRequested += ShowFolderInExplorer;
        Library.CopyPathRequested += fp => CopyTextToClipboard?.Invoke(fp);
        Library.SendToBatchExportRequested += paths =>
        {
            if (BatchExportVm.IsProgressModalOpen || BatchExportVm.IsConverting) return;
            BatchExportVm.Open();
            BatchExportVm.AddFiles(paths);
        };
        Library.LibraryRefreshed += () =>
        {
            foreach (var exp in GetAllExplorers())
                exp.InvalidateLibraryCache();
        };
        BatchExportVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BatchExportViewModel.IsProgressModalOpen))
            {
                foreach (var exp in GetAllExplorers())
                    exp.IsBatchExportBusy = BatchExportVm.IsProgressModalOpen;
            }
        };
        SettingsVm.ShouldConfirmDisableMultipleExplorers = () =>
            Tabs.Count(t => t.IsExplorerMode || t.IsPendingExplorer) > 1;
        SettingsVm.DisableMultipleExplorersRequested += () =>
        {
            int count = Tabs.Count(t => t.IsExplorerMode || t.IsPendingExplorer);
            DisableMultiExplorerPromptText = _loc.Translate("settings.explorerDisableMultiConfirm", ("count", count));
            IsDisableMultiExplorerDialogOpen = true;
        };

        SettingsVm.ThemeChanged += theme =>
        {
            ThemeApplyRequested?.Invoke(theme);
            foreach (var t in Tabs)
                t.Reader?.ApplyReaderBackground();
        };
        SettingsVm.ReaderBackgroundChanged += () =>
        {
            foreach (var t in Tabs)
                t.Reader?.ApplyReaderBackground();
        };
        SettingsVm.LibraryCardScaleChanged += idx => Library.SetCardScaleIndex(idx, persist: false);
        Library.CardScaleChanged += () => SettingsVm.LoadFromAppSettings();
        SettingsVm.NightFilterChanged += () =>
        {
            UpdateNightOverlay();
            foreach (var t in Tabs)
            {
                if (t.Reader is { } r)
                    r.NightFilter = _settings.NightFilter;
            }
        };
        SettingsVm.MangaModeChanged += manga =>
        {
            foreach (var t in Tabs)
            {
                if (t.Reader is { } r)
                {
                    r.MangaMode = manga;
                    if (ReferenceEquals(t, ActiveTab))
                        FireAndForget(r.RenderCurrentPageAsync(), "RenderMangaMode");
                }
            }
        };
        SettingsVm.DoubleCoverOffsetChanged += () =>
        {
            if (ActiveTab?.Reader is { } r)
                FireAndForget(r.RenderCurrentPageAsync(), "RenderDoubleCoverOffset");
        };
        SettingsVm.ThumbSizeChanged += () =>
        {
            foreach (var t in Tabs)
                t.Reader?.ApplyThumbSizeLayout(adaptFromCurrentWidth: true);
        };
        SettingsVm.MagnifierSettingsChanged += () =>
        {
            foreach (var t in Tabs)
            {
                if (t.Reader is { } r)
                {
                    r.MagnifierSize = _settings.MagnifierSize;
                    r.MagnifierZoom = _settings.MagnifierZoom;
                }
            }
        };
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
                t.EpubReader?.RefreshPlugins();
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

    private int _loadingCount;
    private readonly Dictionary<string, TabViewModel> _openingTabsByPath =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    internal void FireAndForget(Task? task, string context, bool alertOnError = false)
    {
        if (task is null) return;
        _ = ObserveAsync(task, context, alertOnError);
    }

    private async Task ObserveAsync(Task task, string context, bool alertOnError)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logService.Error(context, ex.Message, ex);
            if (alertOnError && !_disposed)
                ShowAlert(_loc.Translate("err.open", ("error", ex.Message)));
        }
    }

    private void BeginLoading(string message)
    {
        LoadingMessage = message;
        if (Interlocked.Increment(ref _loadingCount) >= 1)
            IsLoading = true;
    }

    private void EndLoading()
    {
        if (Interlocked.Decrement(ref _loadingCount) <= 0)
        {
            Interlocked.Exchange(ref _loadingCount, 0);
            IsLoading = false;
        }
    }

    public async Task InitializeSessionAsync(string? initialCliFile)
    {
        bool hasCliFile = !string.IsNullOrWhiteSpace(initialCliFile) &&
                          (File.Exists(initialCliFile) || Directory.Exists(initialCliFile));

        var savedTabs = await Task.Run(() =>
        {
            var raw = _sessionRepo.GetTabs();
            var valid = new List<SessionTabEntry>(raw.Count);
            foreach (var st in raw)
            {
                if (string.Equals(st.FilePath, "library://", StringComparison.OrdinalIgnoreCase) ||
                    st.FilePath.StartsWith("explorer://", StringComparison.OrdinalIgnoreCase) ||
                    File.Exists(st.FilePath) ||
                    Directory.Exists(st.FilePath))
                {
                    valid.Add(st);
                }
            }
            return valid;
        });

        // CONC-04: cerrar la app durante el arranque disposed el VM; no seguir.
        if (_disposed) return;

        if (savedTabs.Count > 0)
        {
            _isRestoringSession = true;
            TabViewModel? targetActive = null;
            try
            {
                bool firstUsed = false;
                bool explorerTabRestored = false;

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
                        if (!_settings.ExplorerAllowMultipleTabs && explorerTabRestored)
                            continue;
                        explorerTabRestored = true;
                        var expTab = AcquireInitTab(ref firstUsed);
                        expTab.SetPending(st.FilePath, 0);
                        if (st.IsActive)
                            targetActive = expTab;
                        continue;
                    }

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
                () => { if (!_disposed) _ = Library.RefreshAsync(); },
                Avalonia.Threading.DispatcherPriority.Background);
        }

        if (hasCliFile)
        {
            if (_disposed) return;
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
                var (exp, owns) = AcquireExplorerForTab();
                tab.SetExplorer(exp, owns);
                if (!exp.RestoreSessionFolder(targetDir) && !string.IsNullOrWhiteSpace(targetDir))
                    ShowAlert(_loc.Translate("explorer.sessionDirUnavailable", ("path", targetDir)));
                tab.UpdateExplorerTitle(exp.CurrentPath);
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

        if (value?.Reader is not null)
        {
            value.Reader.SetWindowVisualState(IsFullscreen, false);
            if (renderComic)
                FireAndForget(value.Reader.RenderCurrentPageAsync(), "RenderActiveComic");
        }
        else if (value?.EpubReader is not null)
        {
            _observedEpubVm = value.EpubReader;
            _observedEpubVm.PropertyChanged += OnObservedEpubPropertyChanged;
            value.EpubReader.SetWindowVisualState(IsFullscreen, false);
        }
        if (value?.IsExplorerMode == true && value.Explorer is { } activeExp && !ReferenceEquals(_activeExplorer, activeExp))
        {
            _activeExplorer = activeExp;
            OnPropertyChanged(nameof(ActiveExplorer));
        }
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(IsReaderActive));
        OnPropertyChanged(nameof(IsEpubActive));
        OnPropertyChanged(nameof(IsDocumentReaderActive));
        OnPropertyChanged(nameof(IsExplorerActive));
        OnPropertyChanged(nameof(IsAnyReaderActive));
        if (value?.IsExplorerMode == true)
            _ = (value.Explorer ?? Explorer).RefreshLibraryBadgesAsync(); // PERF-08: I/O fuera de UI
        else if (value is not null && !value.IsAnyReaderMode && !_libraryLoadedOnce && !_isRestoringSession)
        {
            _libraryLoadedOnce = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(
                () => { if (!_disposed) _ = Library.RefreshAsync(); },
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
                FireAndForget(MaterializePendingTabAsync(tab), "MaterializePendingTab", alertOnError: true);
            return;
        }
        ActiveTab?.Reader?.SaveProgressNow();
        ActiveTab?.EpubReader?.SaveProgressNow();
        ActiveTab = tab;
        if (tab.IsPending && !_isRestoringSession)
            FireAndForget(MaterializePendingTabAsync(tab), "MaterializePendingTab", alertOnError: true);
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
        _ = Library.RefreshAsync();
    }

    [RelayCommand]
    public void SelectTab(TabViewModel tab) => ActivateTab(tab);

    public void MoveTab(TabViewModel tab, int targetIndex, bool persist = true)
    {
        int oldIndex = Tabs.IndexOf(tab);
        if (oldIndex < 0) return;
        int clamped = Math.Clamp(targetIndex, 0, Tabs.Count - 1);
        if (oldIndex == clamped) return;
        Tabs.Move(oldIndex, clamped);
        if (persist)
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
        if (tab.Reader is not null && ReferenceEquals(_pendingContinueReader, tab.Reader))
        {
            _pendingContinueReader = null;
            IsContinueDialogOpen = false;
        }
        if (tab.EpubReader is not null && ReferenceEquals(_pendingContinueEpub, tab.EpubReader))
        {
            _pendingContinueEpub = null;
            IsContinueDialogOpen = false;
        }
        // SHL-20: limpiar estado de diálogo adyacente y registros de apertura en vuelo al cerrar la pestaña.
        if (closingActive && IsAdjacentComicDialogOpen)
        {
            IsAdjacentComicDialogOpen = false;
            _pendingAdjacentComicPath = null;
        }
        foreach (var kv in _openingTabsByPath.Where(kv => ReferenceEquals(kv.Value, tab)).ToList())
            _openingTabsByPath.Remove(kv.Key);

        if (tab.Explorer is { } closingExp && !ReferenceEquals(closingExp, Explorer))
            DetachExplorer(closingExp);

        Tabs.Remove(tab);
        _tabHistory.Remove(tab);
        tab.Dispose();

        if (Tabs.Count == 0)
        {
            var fresh = new TabViewModel(_loc);
            Tabs.Add(fresh);
            ActivateTab(fresh);
            _ = Library.RefreshAsync();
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
    private int _clipboardOpenInFlight; // UI-05: 0 = libre, 1 = en progreso

    [RelayCommand]
    public async Task OpenClipboardComicAsync()
    {
        // UI-05: una pulsación duplicada (p. ej. Ctrl+V repetido) se ignora en
        // silencio; sin esta guarda, dos llamadas concurrentes creaban dos
        // pestañas efímeras (y dos alertas si no había imagen).
        if (Interlocked.CompareExchange(ref _clipboardOpenInFlight, 1, 0) != 0)
            return;
        try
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
        finally
        {
            Volatile.Write(ref _clipboardOpenInFlight, 0);
        }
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
        if (ActiveTab is not { Reader: { } reader } sourceTab) return;
        if (reader.IsFromClipboard) return;
        string comicPath = reader.ComicPath;
        bool addToLibrary = !reader.IsNotInLibrary;
        var nextPath = await Task.Run(() => ComicSourceHelpers.FindSiblingComic(comicPath, delta));
        if (string.IsNullOrEmpty(nextPath))
        {
            reader.ShowHud(_loc[delta > 0 ? "hud.noNextComic" : "hud.noPrevComic"], force: true);
            return;
        }

        // SHL-16: no sobrescribir una pestaña distinta si el usuario cambió durante el await.
        if (!Tabs.Contains(sourceTab) || !ReferenceEquals(sourceTab.Reader, reader))
            return;

        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var existing = Tabs.FirstOrDefault(t =>
            (t.IsReaderMode && string.Equals(t.Reader?.ComicPath, nextPath, cmp)) ||
            (t.IsEpubMode && string.Equals(t.EpubReader?.BookPath, nextPath, cmp)) ||
            (t.IsPending && !t.IsPendingExplorer && string.Equals(t.PendingPath, nextPath, cmp)));
        if (existing is not null)
        {
            ActivateTab(existing);
            return;
        }

        await OpenComicInTabAsync(nextPath, sourceTab, addToLibrary: addToLibrary);
    }

    public async Task<bool> OpenComicAsync(string filePath, bool openInNewTabIfReading = true, bool? addToLibrary = null)
    {
        bool shouldAdd = addToLibrary ?? _settings.AddToLibraryFromExternal;
        // Si el elemento se abre desde una pestaña de Biblioteca, recordarla para poder
        // cerrarla después cuando existan más pestañas de tipo Biblioteca.
        TabViewModel? sourceLibraryTab = ActiveTab is { } active && !active.IsAnyReaderMode ? active : null;

        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var existing = Tabs.FirstOrDefault(t =>
            (t.IsReaderMode && string.Equals(t.Reader?.ComicPath, filePath, cmp)) ||
            (t.IsEpubMode && string.Equals(t.EpubReader?.BookPath, filePath, cmp)) ||
            (t.IsPending && !t.IsPendingExplorer && string.Equals(t.PendingPath, filePath, cmp)));
        if (existing is not null)
        {
            ActivateTab(existing);
            TryCloseRedundantLibraryTab(sourceLibraryTab, excludeTab: existing);
            return true;
        }

        // SHL-20: evitar pestañas duplicadas en doble clic rápido mientras se abre el mismo archivo.
        if (_openingTabsByPath.TryGetValue(filePath, out var inFlightTab) && Tabs.Contains(inFlightTab))
        {
            ActivateTab(inFlightTab);
            TryCloseRedundantLibraryTab(sourceLibraryTab, excludeTab: inFlightTab);
            return true;
        }

        bool createdNewTab = false;
        if (openInNewTabIfReading && ActiveTab is not null)
        {
            NewTab();
            createdNewTab = true;
        }

        var tab = ActiveTab ?? Tabs[0];
        _openingTabsByPath[filePath] = tab;
        bool ok;
        try
        {
            ok = await OpenComicInTabAsync(filePath, tab, addToLibrary: shouldAdd);
        }
        finally
        {
            if (_openingTabsByPath.TryGetValue(filePath, out var mapped) && ReferenceEquals(mapped, tab))
                _openingTabsByPath.Remove(filePath);
        }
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
        reader.CoverUpdated += () => _ = Library.RefreshAsync();
        reader.AddedToLibrary += () =>
        {
            if (_libraryLoadedOnce) _ = Library.RefreshAsync();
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

        BeginLoading(_loc["loading.extracting"]);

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
            _logService.Error("OpenFile", $"Error al abrir '{filePath}'", ex);
            if (!silentErrors)
                ShowAlert(_loc.Translate("err.open", ("error", ex.Message)));
            return false;
        }
        finally
        {
            EndLoading();
        }

        if (!Tabs.Contains(targetTab))
        {
            source?.Dispose();
            epubBook?.Dispose();
            return false;
        }

        if (epubBook is not null)
            return await OpenEpubInTabAsync(epubBook, filePath, targetTab, forcePage, activate, addToLibrary);

        var existingLib = _libraryRepo.GetByPath(filePath);
        bool isNotInLibrary = !addToLibrary && existingLib is null;
        int savedPage = forcePage ?? existingLib?.CurrentPage ?? 0;
        var comicImg = existingLib?.ImageSettings?.Clone() ?? ComicImageSettings.FromDefaults(_settings);

        if (!isNotInLibrary)
        {
            _libraryRepo.TouchOpened(filePath, source!.Pages.Count, comicImg, source.Metadata);
            if (_libraryLoadedOnce) _ = Library.RefreshAsync();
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
            FireAndForget(reader.EnsureCoverIfMissingAsync(), "EnsureComicCover");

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

    private async Task<bool> OpenEpubInTabAsync(
        EpubBook book,
        string filePath,
        TabViewModel targetTab,
        int? forceChapter,
        bool activate,
        bool addToLibrary = true)
    {
        var prep = await Task.Run(() =>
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
            }

            return (isNotInLibrary, savedChapter, ebookSettings);
        });

        if (!Tabs.Contains(targetTab))
        {
            book.Dispose();
            return false;
        }

        bool isNotInLibrary = prep.isNotInLibrary;
        int savedChapter = prep.savedChapter;
        var ebookSettings = prep.ebookSettings;

        if (!isNotInLibrary && _libraryLoadedOnce)
            _ = Library.RefreshAsync();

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
            isNotInLibrary,
            _logService);

        epubVm.SettingsRequested += () => SettingsVm.Toggle();
        epubVm.HelpRequested += () => HelpVm.Open();
        epubVm.FullscreenRequested += ToggleFullscreen;
        epubVm.OpenFolderInExplorerRequested += ShowFolderInExplorer;
        epubVm.AddedToLibrary += () =>
        {
            if (_libraryLoadedOnce) _ = Library.RefreshAsync();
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
        => FireAndForget(HandleComicBoundaryAsync(reader, delta), "HandleComicBoundary");

    private async Task HandleComicBoundaryAsync(ReaderViewModel reader, int delta)
    {
        if (reader.IsFromClipboard) return;
        if (_settings.EndOfComicAction == EndOfComicBehavior.None)
            return;
        if (IsAdjacentComicDialogOpen || IsContinueDialogOpen || IsAlertOpen || IsLoading)
            return;

        string comicPath = reader.ComicPath;
        bool isNotInLibrary = reader.IsNotInLibrary;
        var sibling = await Task.Run(() => ComicSourceHelpers.FindSiblingComic(comicPath, delta));
        if (_disposed || !ReferenceEquals(ActiveTab?.Reader, reader)) return;
        if (IsAdjacentComicDialogOpen || IsContinueDialogOpen || IsAlertOpen || IsLoading) return;

        if (sibling is null)
        {
            reader.ShowHud(_loc[delta > 0 ? "hud.noNextComic" : "hud.noPrevComic"], force: true);
            return;
        }

        if (_settings.EndOfComicAction == EndOfComicBehavior.Auto)
        {
            await OpenComicAsync(sibling, openInNewTabIfReading: false, addToLibrary: !isNotInLibrary);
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
        foreach (var t in Tabs)
            t.Reader?.ApplyReaderBackground();
    }

    [RelayCommand]
    public void ToggleNightFilter()
    {
        _settings.NightFilter = !_settings.NightFilter;
        _settingsRepo.Set(nameof(AppSettings.NightFilter), _settings.NightFilter);
        foreach (var t in Tabs)
        {
            if (t.Reader is { } r)
                r.NightFilter = _settings.NightFilter;
        }
        SettingsVm.LoadFromAppSettings();
        UpdateNightOverlay();
    }

    [RelayCommand]
    public void ToggleFullscreen() => FullscreenToggleRequested?.Invoke();

    public void OnWindowFullscreenChanged(bool isFullscreen)
    {
        IsFullscreen = isFullscreen;
        OnPropertyChanged(nameof(ShowTabsBar));
        ActiveTab?.Reader?.SetWindowVisualState(IsFullscreen, false);
        ActiveTab?.EpubReader?.SetWindowVisualState(IsFullscreen, false);
        if (isFullscreen && IsReaderActive)
            ActiveTab?.Reader?.ShowHud(_loc["hud.fullscreen"]);
        else if (isFullscreen && IsEpubActive)
            ActiveTab?.EpubReader?.ShowHud(_loc["hud.fullscreen"]);
    }

    public void ReturnActiveTabToLibrary()
    {
        if (ActiveTab is null || !ActiveTab.IsAnyReaderMode) return;
        if (ActiveTab.Explorer is { } oldExp && !ReferenceEquals(oldExp, Explorer))
            DetachExplorer(oldExp);
        ActiveTab.ResetToLibrary();
        RefreshActiveTabView(renderComic: false);
        _ = Library.RefreshAsync();
        foreach (var exp in GetAllExplorers())
            _ = exp.RefreshLibraryBadgesAsync(); // PERF-08: I/O fuera de UI
        PersistSession();
    }

    private IEnumerable<ExplorerViewModel> GetAllExplorers()
    {
        var seen = new HashSet<ExplorerViewModel>(ReferenceEqualityComparer.Instance) { Explorer };
        yield return Explorer;
        foreach (var t in Tabs)
        {
            if (t.Explorer is { } exp && seen.Add(exp))
                yield return exp;
        }
    }

    private void AttachExplorer(ExplorerViewModel exp)
    {
        if (_attachedExplorers.ContainsKey(exp))
            return;

        System.ComponentModel.PropertyChangedEventHandler onPropChanged = (_, e) =>
        {
            if (e.PropertyName != nameof(ExplorerViewModel.CurrentPath))
                return;

            bool hostedInTab = false;
            foreach (var t in Tabs)
            {
                if (ReferenceEquals(t.Explorer, exp))
                {
                    hostedInTab = true;
                    t.UpdateExplorerTitle(exp.CurrentPath);
                }
            }

            if (ActiveTab?.IsExplorerMode == true && ReferenceEquals(ActiveTab.Explorer ?? Explorer, exp))
                OnPropertyChanged(nameof(WindowTitle));

            if (hostedInTab && !_isRestoringSession)
                PersistSession();
        };

        Action<string> onFileOpen = fp =>
            FireAndForget(OpenComicAsync(fp, openInNewTabIfReading: true, addToLibrary: _settings.AddToLibraryFromExplorer), "OpenComicFromExplorer", alertOnError: true);

        Action<IReadOnlyList<string>> onSendToBatch = paths =>
        {
            if (BatchExportVm.IsProgressModalOpen || BatchExportVm.IsConverting) return;
            BatchExportVm.Open();
            BatchExportVm.AddFiles(paths);
        };

        Action<IReadOnlyList<string>> onSendFoldersToBatch = folders =>
        {
            if (BatchExportVm.IsProgressModalOpen || BatchExportVm.IsConverting) return;
            BatchExportVm.Open();
            BatchExportVm.AddFolders(folders, recursive: true);
        };

        Action onLibraryChanged = () => _ = Library.RefreshAsync();

        Action onBookmarksChanged = () =>
        {
            foreach (var other in GetAllExplorers())
            {
                if (!ReferenceEquals(other, exp))
                    other.RefreshBookmarks();
            }
        };

        Action<string> onAlert = ShowAlert;
        Action<string> onCopyText = text => CopyTextToClipboard?.Invoke(text);
        Action onSettings = () => SettingsVm.Toggle();
        Action onBatchExport = OpenBatchExport;

        exp.PropertyChanged += onPropChanged;
        exp.FileOpenRequested += onFileOpen;
        exp.SendToBatchExportRequested += onSendToBatch;
        exp.SendFoldersToBatchExportRequested += onSendFoldersToBatch;
        exp.LibraryChanged += onLibraryChanged;
        exp.BookmarksChanged += onBookmarksChanged;
        exp.AlertRequested += onAlert;
        exp.CopyTextRequested += onCopyText;
        exp.SettingsRequested += onSettings;
        exp.BatchExportRequested += onBatchExport;
        exp.IsBatchExportBusy = BatchExportVm.IsProgressModalOpen;

        _attachedExplorers[exp] = new ExplorerEventSubscription(
            onPropChanged,
            onFileOpen,
            onSendToBatch,
            onSendFoldersToBatch,
            onLibraryChanged,
            onBookmarksChanged,
            onAlert,
            onCopyText,
            onSettings,
            onBatchExport);
    }

    private void DetachExplorer(ExplorerViewModel exp)
    {
        if (!_attachedExplorers.Remove(exp, out var sub))
            return;

        exp.PropertyChanged -= sub.PropertyChanged;
        exp.FileOpenRequested -= sub.FileOpenRequested;
        exp.SendToBatchExportRequested -= sub.SendToBatchExportRequested;
        exp.SendFoldersToBatchExportRequested -= sub.SendFoldersToBatchExportRequested;
        exp.LibraryChanged -= sub.LibraryChanged;
        exp.BookmarksChanged -= sub.BookmarksChanged;
        exp.AlertRequested -= sub.AlertRequested;
        exp.CopyTextRequested -= sub.CopyTextRequested;
        exp.SettingsRequested -= sub.SettingsRequested;
        exp.BatchExportRequested -= sub.BatchExportRequested;

        if (ReferenceEquals(_activeExplorer, exp))
        {
            _activeExplorer = Explorer;
            OnPropertyChanged(nameof(ActiveExplorer));
        }
    }

    private (ExplorerViewModel Explorer, bool OwnsInstance) AcquireExplorerForTab()
    {
        if (!Tabs.Any(t => ReferenceEquals(t.Explorer, Explorer)))
            return (Explorer, false);

        var extra = Explorer.CreateNewInstance();
        AttachExplorer(extra);
        return (extra, true);
    }

    [RelayCommand]
    public void OpenExplorerTab()
    {
        if (!_settings.ExplorerAllowMultipleTabs)
        {
            var existing = Tabs.FirstOrDefault(t => t.IsExplorerMode || t.IsPendingExplorer);
            if (existing is not null)
            {
                ActivateTab(existing);
                return;
            }
        }

        ActiveTab?.Reader?.SaveProgressNow();
        ActiveTab?.EpubReader?.SaveProgressNow();
        var (exp, owns) = AcquireExplorerForTab();
        var tab = new TabViewModel(_loc);
        tab.SetExplorer(exp, owns);
        Tabs.Add(tab);
        ActivateTab(tab);
        PersistSession();
    }

    public void ShowFolderInExplorer(string path)
    {
        string? folder = File.Exists(path)
            ? Path.GetDirectoryName(path)
            : (Directory.Exists(path)
                ? Path.GetDirectoryName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? path
                : Path.GetDirectoryName(path));
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            return;

        if (!_settings.ExplorerAllowMultipleTabs)
        {
            var existing = Tabs.FirstOrDefault(t => t.IsExplorerMode || t.IsPendingExplorer);
            if (existing is not null)
            {
                if (existing.IsPendingExplorer)
                {
                    var (exp, owns) = AcquireExplorerForTab();
                    existing.SetExplorer(exp, owns);
                }
                ActivateTab(existing);
                (existing.Explorer ?? Explorer).NavigateTo(folder);
                PersistSession();
                return;
            }
        }

        OpenExplorerTab();
        ActiveExplorer.NavigateTo(folder);
        PersistSession();
    }

    [RelayCommand]
    private void ConfirmDisableMultiExplorer()
    {
        IsDisableMultiExplorerDialogOpen = false;
        SettingsVm.ApplyExplorerAllowMultipleTabsFromHost(false, persist: true);

        var explorerTabs = Tabs.Where(t => t.IsExplorerMode || t.IsPendingExplorer).ToList();
        if (explorerTabs.Count > 1)
        {
            var keep = ActiveTab is not null && (ActiveTab.IsExplorerMode || ActiveTab.IsPendingExplorer)
                ? ActiveTab
                : explorerTabs[0];

            foreach (var tab in explorerTabs)
            {
                if (ReferenceEquals(tab, keep))
                    continue;
                if (tab.Explorer is { } exp && !ReferenceEquals(exp, Explorer))
                    DetachExplorer(exp);
                Tabs.Remove(tab);
                _tabHistory.Remove(tab);
                tab.Dispose();
            }

            if (!ReferenceEquals(ActiveTab, keep) && ActiveTab is not null && !Tabs.Contains(ActiveTab))
                ActiveTab = keep;
            else
                RefreshActiveTabView(renderComic: false);
        }

        PersistSession();
    }

    [RelayCommand]
    private void CancelDisableMultiExplorer()
    {
        IsDisableMultiExplorerDialogOpen = false;
        SettingsVm.ApplyExplorerAllowMultipleTabsFromHost(true, persist: false);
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
            BeginLoading(_loc["library.exporting"]);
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
            EndLoading();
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
            BeginLoading(_loc["library.importing"]);

            var data = preloadedData
                ?? await Task.Run(() => _libraryBackup.ReadBackup(path))
                ?? throw new InvalidOperationException(_loc["library.importInvalid"]);

            var stats = await Task.Run(() => _libraryBackup.Import(data, replace));

            // Recrear las portadas desde los ficheros originales.
            LoadingMessage = _loc["library.regenCovers"];
            var paths = replace ? data.Items.Select(i => i.FilePath).ToList() : stats.AddedPaths;
            await _libraryBackup.RegenerateCoversAsync(paths);

            await Library.RefreshAsync();
            ShowAlert(_loc.Translate("library.importDone", ("added", stats.Added), ("skipped", stats.Skipped)));
        }
        catch (Exception ex)
        {
            _logService.Error("LibraryBackup", $"Error al cargar la librería desde '{path}'", ex);
            ShowAlert(_loc.Translate("err.open", ("error", ex.Message)));
        }
        finally
        {
            EndLoading();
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
            var localCts = new CancellationTokenSource();
            _toastCts = localCts;
            var ct = localCts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(3000, ct).ConfigureAwait(false);
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!_disposed && ReferenceEquals(_toastCts, localCts) && !ct.IsCancellationRequested)
                            IsToastVisible = false;
                    });
                }
                catch (OperationCanceledException) { }
            }, ct);
        });
    }

    public void PersistSession()
    {
        if (_isRestoringSession || _disposed || _shutdownSaved) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(PersistSession);
            return;
        }

        // PERF-01/PERF-02/SHL-01: el snapshot se construye en UI (solo memoria) y el
        // guardado SQLite ocurre en background bajo _sessionSaveGate con coalescing
        // "último gana" y un único worker activo.
        var snapshot = BuildSessionSnapshot();
        lock (_sessionSaveGate)
        {
            if (_disposed || _shutdownSaved) return;
            _pendingSessionSnapshot = snapshot;
            if (!_sessionSaveWorkerRunning)
            {
                _sessionSaveWorkerRunning = true;
                _sessionSaveTask = Task.Run(SessionSaveLoop);
            }
        }
    }

    private readonly object _sessionSaveGate = new();
    private readonly object _sessionWriteLock = new();
    private List<SessionTabEntry>? _pendingSessionSnapshot;
    private bool _sessionSaveWorkerRunning;
    private Task? _sessionSaveTask;

    private void SessionSaveLoop()
    {
        while (true)
        {
            List<SessionTabEntry>? snapshot;
            lock (_sessionSaveGate)
            {
                if (_shutdownSaved || _pendingSessionSnapshot is null)
                {
                    _sessionSaveWorkerRunning = false;
                    return;
                }
                snapshot = _pendingSessionSnapshot;
                _pendingSessionSnapshot = null;
            }
            try
            {
                lock (_sessionWriteLock)
                {
                    if (_shutdownSaved) return;
                    _sessionRepo.SaveTabs(snapshot);
                }
            }
            catch (Exception ex)
            {
                _logService.Warn("Session", "Error guardando sesión en background", ex);
            }
        }
    }

    private void WaitForPendingSessionSave()
    {
        Task? task;
        lock (_sessionSaveGate) task = _sessionSaveTask;
        try { task?.Wait(2000); } catch { }
    }

    private List<SessionTabEntry> BuildSessionSnapshot()
    {
        var list = new List<SessionTabEntry>();
        int order = 0;
        bool savedLibrary = false;
        bool anyLibraryActive = Tabs.Any(x => !x.IsAnyReaderMode && ReferenceEquals(x, ActiveTab));
        bool activeAssigned = false;
        foreach (var t in Tabs)
        {
            if (!t.IsAnyReaderMode)
            {
                if (!savedLibrary)
                {
                    savedLibrary = true;
                    bool isActive = !activeAssigned && anyLibraryActive;
                    if (isActive) activeAssigned = true;
                    list.Add(new SessionTabEntry
                    {
                        OrderIndex = order++,
                        FilePath = "library://",
                        CurrentPage = 0,
                        IsActive = isActive
                    });
                }
            }
            else if (t.IsPending && !string.IsNullOrWhiteSpace(t.PendingPath))
            {
                bool isActive = !activeAssigned && ReferenceEquals(t, ActiveTab);
                if (isActive) activeAssigned = true;
                list.Add(new SessionTabEntry
                {
                    OrderIndex = order++,
                    FilePath = t.PendingPath!,
                    CurrentPage = t.PendingPage,
                    IsActive = isActive,
                    AddToLibrary = t.PendingAddToLibrary
                });
            }
            else if (t.IsReaderMode && t.Reader is not null)
            {
                // Las pestañas de portapapeles son efímeras: no se restauran entre sesiones.
                if (t.Reader.IsFromClipboard)
                    continue;

                bool isActive = !activeAssigned && ReferenceEquals(t, ActiveTab);
                if (isActive) activeAssigned = true;
                list.Add(new SessionTabEntry
                {
                    OrderIndex = order++,
                    FilePath = t.Reader.ComicPath,
                    CurrentPage = t.Reader.CurrentIndex,
                    IsActive = isActive,
                    AddToLibrary = !t.Reader.IsNotInLibrary
                });
            }
            else if (t.IsEpubMode && t.EpubReader is not null)
            {
                bool isActive = !activeAssigned && ReferenceEquals(t, ActiveTab);
                if (isActive) activeAssigned = true;
                list.Add(new SessionTabEntry
                {
                    OrderIndex = order++,
                    FilePath = t.EpubReader.BookPath,
                    CurrentPage = t.EpubReader.CurrentChapterIndex,
                    IsActive = isActive,
                    AddToLibrary = !t.EpubReader.IsNotInLibrary
                });
            }
            else if (t.IsExplorerMode && t.Explorer is not null)
            {
                bool isActive = !activeAssigned && ReferenceEquals(t, ActiveTab);
                if (isActive) activeAssigned = true;
                list.Add(new SessionTabEntry
                {
                    OrderIndex = order++,
                    FilePath = "explorer://" + t.Explorer.CurrentPath,
                    CurrentPage = 0,
                    IsActive = isActive
                });
            }
        }

        // DAT-18: garantizar exactamente una pestaña activa si la lista no está vacía
        // (p. ej. cuando la pestaña activa era efímera de portapapeles).
        if (list.Count > 0 && !activeAssigned)
        {
            var fallback = list.FirstOrDefault(x => x.FilePath == "library://") ?? list[0];
            fallback.IsActive = true;
        }

        return list;
    }

    private bool _disposed;
    private bool _shutdownSaved;

    public void SaveAllOnShutdown()
    {
        lock (_sessionSaveGate)
        {
            if (_disposed || _shutdownSaved) return;
            _shutdownSaved = true;
            _pendingSessionSnapshot = null;
        }

        foreach (var t in Tabs)
        {
            t.Reader?.SaveProgressNow();
            t.EpubReader?.SaveProgressNow();
        }
        WaitForPendingSessionSave();
        var finalSnapshot = BuildSessionSnapshot();
        lock (_sessionWriteLock)
        {
            _sessionRepo.SaveTabs(finalSnapshot);
        }
        _settingsRepo.SaveAll(_settings);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        var toastCts = _toastCts;
        _toastCts = null;
        if (toastCts is not null)
        {
            try { toastCts.Cancel(); } catch { }
            try { toastCts.Dispose(); } catch { }
        }

        _pendingContinueReader = null;
        _pendingContinueEpub = null;
        _observedEpubVm = null;

        try { BatchExportVm.Dispose(); } catch { }
        try { ExportVm.Dispose(); } catch { }
        try { SettingsVm.Dispose(); } catch { }

        var tabsSnapshot = Tabs.ToList();
        Tabs.Clear();
        _tabHistory.Clear();
        ActiveTab = null;

        foreach (var tab in tabsSnapshot)
        {
            try
            {
                if (tab.Explorer is { } exp && !ReferenceEquals(exp, Explorer))
                    DetachExplorer(exp);
                tab.Dispose();
            }
            catch (Exception ex)
            {
                _logService.Warn("Shutdown", "Error disposing tab", ex);
            }
        }

        DetachExplorer(Explorer);
        _loc.PropertyChanged -= OnLocalizationChanged;
        if (_ownsOcrService)
            (_ocrService as IDisposable)?.Dispose();
    }

    private void OnLocalizationChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_disposed) return;
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(MaximizeRestoreToolTip));
    }
}
