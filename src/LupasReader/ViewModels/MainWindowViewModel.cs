using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Sources;

namespace LupasReader.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly SettingsRepository _settingsRepo;
    private readonly LibraryRepository _libraryRepo;
    private readonly ThumbnailCacheRepository _thumbCacheRepo;
    private readonly SessionRepository _sessionRepo;
    private readonly EbookAnnotationRepository _annotationRepo;
    private readonly EffectPresetRepository _presetRepo;
    private readonly ImageProcessingService _imgProc;
    private readonly LogService _logService;
    private readonly ITtsService _ttsService;
    private readonly LocalizationService _loc;
    private readonly AppSettings _settings;

    private bool _isRestoringSession;
    private int _continueSavedPage;
    private ReaderViewModel? _pendingContinueReader;
    private EpubReaderViewModel? _pendingContinueEpub;

    public LocalizationService Loc => _loc;
    public AppSettings Settings => _settings;
    public LibraryViewModel Library { get; }
    public ExplorerViewModel Explorer { get; }
    public SettingsViewModel SettingsVm { get; }
    public HelpDialogViewModel HelpVm { get; }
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

    [ObservableProperty] private bool _isClearLibraryDialogOpen;

    [ObservableProperty] private bool _isMissingFileDialogOpen;
    [ObservableProperty] private string _missingFilePromptText = "";
    private string? _pendingMissingFilePath;

    [ObservableProperty] private bool _nightFilterEnabled;
    [ObservableProperty] private double _nightOverlayOpacity = 0.25;

    public bool IsReaderActive => ActiveTab?.IsReaderMode == true;
    public bool IsEpubActive => ActiveTab?.IsEpubMode == true;
    public bool IsExplorerActive => ActiveTab?.IsExplorerMode == true;
    public bool IsAnyReaderActive => ActiveTab?.IsAnyReaderMode == true;
    public bool ShowTabsBar => !IsFullscreen;

    public Func<Task<string?>>? RequestOpenFilePathAsync { get; set; }
    public Func<Task<string?>>? RequestOpenFolderPathAsync { get; set; }
    public Action<string>? CopyTextToClipboard { get; set; }
    public event Action<string>? ThemeApplyRequested;
    public event Action? FullscreenToggleRequested;
    public event Action? MinimizeRequested;
    public event Action? MaximizeRestoreRequested;
    public event Action? CloseWindowRequested;

    public MainWindowViewModel(
        SettingsRepository settingsRepo,
        LibraryRepository libraryRepo,
        ThumbnailCacheRepository thumbCacheRepo,
        SessionRepository sessionRepo,
        EbookAnnotationRepository annotationRepo,
        EffectPresetRepository presetRepo,
        ImageProcessingService imgProc,
        LogService logService,
        ITtsService ttsService,
        LocalizationService loc,
        AppSettings settings,
        LibraryViewModel library,
        ExplorerViewModel explorer,
        SettingsViewModel settingsVm,
        HelpDialogViewModel helpVm,
        ExportDialogViewModel exportVm,
        BatchExportViewModel batchExportVm)
    {
        _settingsRepo = settingsRepo;
        _libraryRepo = libraryRepo;
        _thumbCacheRepo = thumbCacheRepo;
        _sessionRepo = sessionRepo;
        _annotationRepo = annotationRepo;
        _presetRepo = presetRepo;
        _imgProc = imgProc;
        _logService = logService;
        _ttsService = ttsService;
        _loc = loc;
        _settings = settings;
        Library = library;
        Explorer = explorer;
        SettingsVm = settingsVm;
        HelpVm = helpVm;
        ExportVm = exportVm;
        BatchExportVm = batchExportVm;

        _loc.SetLanguage(_settings.Language);
        UpdateNightOverlay();

        Library.ComicOpenRequested += fp => _ = OpenComicAsync(fp);
        Explorer.FileOpenRequested += fp => _ = OpenComicAsync(fp, openInNewTabIfReading: true);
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
        ExportVm.ShowNotification = ShowAlert;

        var firstTab = new TabViewModel(_loc) { IsActive = true };
        Tabs.Add(firstTab);
        ActiveTab = firstTab;
        Library.Refresh();
    }

    private void UpdateNightOverlay()
    {
        NightFilterEnabled = _settings.NightFilter;
        NightOverlayOpacity = Math.Clamp(_settings.NightFilterIntensity / 100.0 * 0.65, 0.03, 0.55);
    }

    public async Task InitializeSessionAsync(string? initialCliFile)
    {
        var savedTabs = _sessionRepo.GetTabs();
        if (savedTabs.Count > 0)
        {
            _isRestoringSession = true;
            try
            {
                bool firstUsed = false;
                TabViewModel? targetActive = null;

                foreach (var st in savedTabs)
                {
                    if (string.Equals(st.FilePath, "library://", StringComparison.OrdinalIgnoreCase))
                    {
                        TabViewModel libTab;
                        if (!firstUsed)
                        {
                            libTab = Tabs[0];
                            firstUsed = true;
                        }
                        else
                        {
                            libTab = new TabViewModel(_loc);
                            Tabs.Add(libTab);
                        }

                        libTab.ResetToLibrary();
                        if (st.IsActive)
                            targetActive = libTab;
                        continue;
                    }

                    if (st.FilePath.StartsWith("explorer://", StringComparison.OrdinalIgnoreCase))
                    {
                        string targetDir = st.FilePath["explorer://".Length..];
                        TabViewModel expTab;
                        if (!firstUsed)
                        {
                            expTab = Tabs[0];
                            firstUsed = true;
                        }
                        else
                        {
                            expTab = new TabViewModel(_loc);
                            Tabs.Add(expTab);
                        }

                        expTab.SetExplorer(Explorer);
                        if (!Explorer.RestoreSessionFolder(targetDir) && !string.IsNullOrWhiteSpace(targetDir))
                            ShowAlert(_loc.Translate("explorer.sessionDirUnavailable", ("path", targetDir)));

                        if (st.IsActive)
                            targetActive = expTab;
                        continue;
                    }

                    if (!File.Exists(st.FilePath) && !Directory.Exists(st.FilePath)) continue;
                    TabViewModel tab;
                    if (!firstUsed)
                    {
                        tab = Tabs[0];
                        firstUsed = true;
                    }
                    else
                    {
                        tab = new TabViewModel(_loc);
                        Tabs.Add(tab);
                    }

                    bool ok = await OpenComicInTabAsync(st.FilePath, tab, forcePage: st.CurrentPage, silentErrors: true, activate: false);
                    if (ok && st.IsActive)
                        targetActive = tab;
                    else if (!ok && Tabs.Count > 1)
                        Tabs.Remove(tab);
                }

                if (targetActive is not null)
                {
                    if (ReferenceEquals(ActiveTab, targetActive))
                        RefreshActiveTabView();
                    else
                        ActivateTab(targetActive);
                }
                else if (Tabs.Count > 0)
                {
                    if (ReferenceEquals(ActiveTab, Tabs[0]))
                        RefreshActiveTabView();
                    else
                        ActivateTab(Tabs[0]);
                }
            }
            finally
            {
                _isRestoringSession = false;
                PersistSession();
            }
        }

        if (!string.IsNullOrWhiteSpace(initialCliFile) && (File.Exists(initialCliFile) || Directory.Exists(initialCliFile)))
        {
            var existing = Tabs.FirstOrDefault(t => t.IsReaderMode && string.Equals(t.Reader?.ComicPath, initialCliFile, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                ActivateTab(existing);
            }
            else
            {
                if (ActiveTab?.IsReaderMode == true)
                    NewTab();
                await OpenComicAsync(initialCliFile);
            }
        }
    }

    partial void OnActiveTabChanged(TabViewModel? value)
    {
        foreach (var t in Tabs)
            t.IsActive = ReferenceEquals(t, value);

        RefreshActiveTabView();
    }

    private void RefreshActiveTabView()
    {
        var value = ActiveTab;
        SettingsVm.AttachReader(value?.Reader);
        if (value?.Reader is not null)
        {
            value.Reader.SetWindowVisualState(IsFullscreen, BarsHidden);
            _ = value.Reader.RenderCurrentPageAsync();
        }
        else if (value?.EpubReader is not null)
        {
            value.EpubReader.SetWindowVisualState(IsFullscreen, BarsHidden);
        }
        OnPropertyChanged(nameof(IsReaderActive));
        OnPropertyChanged(nameof(IsEpubActive));
        OnPropertyChanged(nameof(IsExplorerActive));
        OnPropertyChanged(nameof(IsAnyReaderActive));
        if (value?.IsExplorerMode == true)
            Explorer.RefreshLibraryBadges();
    }

    public void ActivateTab(TabViewModel tab)
    {
        if (ReferenceEquals(ActiveTab, tab)) return;
        ActiveTab?.Reader?.SaveProgressNow();
        ActiveTab?.EpubReader?.SaveProgressNow();
        ActiveTab = tab;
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

    [RelayCommand]
    public void CloseTab(TabViewModel? tab)
    {
        tab ??= ActiveTab;
        if (tab is null) return;

        int idx = Tabs.IndexOf(tab);
        if (idx < 0) return;

        bool closingActive = ReferenceEquals(tab, ActiveTab);
        Tabs.Remove(tab);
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
            var next = Tabs[Math.Min(idx, Tabs.Count - 1)];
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

    [RelayCommand]
    public async Task OpenFileDialogAsync()
    {
        if (RequestOpenFilePathAsync is null) return;
        string? fp = await RequestOpenFilePathAsync();
        if (!string.IsNullOrWhiteSpace(fp))
            await OpenComicAsync(fp);
    }

    [RelayCommand]
    public async Task OpenFolderDialogAsync()
    {
        if (RequestOpenFolderPathAsync is null) return;
        string? folder = await RequestOpenFolderPathAsync();
        if (!string.IsNullOrWhiteSpace(folder))
            await OpenComicAsync(folder);
    }

    public async Task OpenAdjacentComicAsync(int delta)
    {
        if (ActiveTab?.Reader is not { } reader) return;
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

    public async Task<bool> OpenComicAsync(string filePath, bool openInNewTabIfReading = false)
    {
        var existing = Tabs.FirstOrDefault(t =>
            (t.IsReaderMode && string.Equals(t.Reader?.ComicPath, filePath, StringComparison.OrdinalIgnoreCase)) ||
            (t.IsEpubMode && string.Equals(t.EpubReader?.BookPath, filePath, StringComparison.OrdinalIgnoreCase)));
        if (existing is not null)
        {
            ActivateTab(existing);
            return true;
        }

        if (openInNewTabIfReading && ActiveTab?.IsAnyReaderMode == true)
            NewTab();

        var tab = ActiveTab ?? Tabs[0];
        return await OpenComicInTabAsync(filePath, tab);
    }

    private async Task<bool> OpenComicInTabAsync(
        string filePath,
        TabViewModel targetTab,
        int? forcePage = null,
        bool silentErrors = false,
        bool activate = true)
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
            return OpenEpubInTab(epubBook, filePath, targetTab, forcePage, activate);

        var existingLib = _libraryRepo.GetByPath(filePath);
        int savedPage = forcePage ?? existingLib?.CurrentPage ?? 0;
        var comicImg = existingLib?.ImageSettings?.Clone() ?? ComicImageSettings.FromDefaults(_settings);

        _libraryRepo.TouchOpened(filePath, source!.Pages.Count, comicImg, source.Metadata);
        Library.Refresh();

        int initialIdx = forcePage.HasValue
            ? Math.Clamp(savedPage, 0, source.Pages.Count - 1)
            : (_settings.ContinuePrevious == ContinueBehavior.Auto ? Math.Clamp(savedPage, 0, source.Pages.Count - 1) : 0);

        var reader = new ReaderViewModel(
            source,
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
            _presetRepo);

        reader.ExportRequested += () =>
        {
            if (ActiveTab?.Reader is { } r)
                ExportVm.OpenForComic(r.Source, r.ComicTitle, r.ComicImage);
        };
        reader.SettingsRequested += () => SettingsVm.Toggle();
        reader.HelpRequested += () => HelpVm.Open();
        reader.FullscreenRequested += ToggleFullscreen;
        reader.ThumbSettingsChanged += () =>
        {
            _settingsRepo.Set(nameof(AppSettings.ThumbSize), _settings.ThumbSize);
            _settingsRepo.Set(nameof(AppSettings.ThumbPanelWidth), _settings.ThumbPanelWidth);
            SettingsVm.LoadFromAppSettings();
        };
        reader.BoundaryReached += delta => HandleComicBoundary(reader, delta);

        targetTab.SetReader(reader);
        PersistSession();

        if (!activate)
            return true;

        if (ReferenceEquals(ActiveTab, targetTab))
        {
            SettingsVm.AttachReader(reader);
            reader.SetWindowVisualState(IsFullscreen, BarsHidden);
            OnPropertyChanged(nameof(IsReaderActive));
            OnPropertyChanged(nameof(IsEpubActive));
            OnPropertyChanged(nameof(IsAnyReaderActive));
        }
        else
        {
            ActivateTab(targetTab);
        }

        if (!forcePage.HasValue && savedPage > 0 && _settings.ContinuePrevious == ContinueBehavior.Ask)
        {
            _continueSavedPage = Math.Clamp(savedPage, 0, source.Pages.Count - 1);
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
        bool activate)
    {
        var existingLib = _libraryRepo.GetByPath(filePath);
        int savedChapter = forceChapter ?? existingLib?.CurrentPage ?? 0;
        var comicImg = existingLib?.ImageSettings?.Clone() ?? ComicImageSettings.FromDefaults(_settings);

        _libraryRepo.TouchOpened(filePath, book.Chapters.Count, comicImg, book.Metadata);
        if (existingLib?.CoverBytes is not { Length: > 0 } && book.CoverBytes is { Length: > 0 })
            _libraryRepo.UpdateCoverIfMissing(filePath, book.CoverBytes);
        Library.Refresh();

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
            _ttsService);

        epubVm.SettingsRequested += () => SettingsVm.Toggle();
        epubVm.HelpRequested += () => HelpVm.Open();
        epubVm.FullscreenRequested += ToggleFullscreen;

        targetTab.SetEpubReader(epubVm);
        PersistSession();

        if (!activate)
            return true;

        if (ReferenceEquals(ActiveTab, targetTab))
        {
            SettingsVm.AttachReader(null);
            epubVm.SetWindowVisualState(IsFullscreen, BarsHidden);
            OnPropertyChanged(nameof(IsReaderActive));
            OnPropertyChanged(nameof(IsEpubActive));
            OnPropertyChanged(nameof(IsAnyReaderActive));
        }
        else
        {
            ActivateTab(targetTab);
        }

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
            _ = OpenComicAsync(sibling);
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
            await OpenComicAsync(path);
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
        if (!IsAnyReaderActive || IsFullscreen) return;
        BarsHidden = !BarsHidden;
        ActiveTab?.Reader?.SetWindowVisualState(IsFullscreen, BarsHidden);
        ActiveTab?.Reader?.ShowHud(_loc[BarsHidden ? "hud.barsHidden" : "hud.barsShown"], force: true);
        ActiveTab?.EpubReader?.SetWindowVisualState(IsFullscreen, BarsHidden);
        ActiveTab?.EpubReader?.ShowHud(_loc[BarsHidden ? "hud.barsHidden" : "hud.barsShown"], force: true);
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
        var existing = Tabs.FirstOrDefault(t => t.IsExplorerMode);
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

    public void PersistSession()
    {
        if (_isRestoringSession) return;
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
            else if (t.IsReaderMode && t.Reader is not null)
            {
                list.Add(new SessionTabEntry
                {
                    OrderIndex = order++,
                    FilePath = t.Reader.ComicPath,
                    CurrentPage = t.Reader.CurrentIndex,
                    IsActive = ReferenceEquals(t, ActiveTab)
                });
            }
            else if (t.IsEpubMode && t.EpubReader is not null)
            {
                list.Add(new SessionTabEntry
                {
                    OrderIndex = order++,
                    FilePath = t.EpubReader.BookPath,
                    CurrentPage = t.EpubReader.CurrentChapterIndex,
                    IsActive = ReferenceEquals(t, ActiveTab)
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
