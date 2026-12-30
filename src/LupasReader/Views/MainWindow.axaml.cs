using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Sources;
using LupasReader.ViewModels;
using LupasReader.Controls;

namespace LupasReader.Views;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _vm = null!;
    private readonly AppSettings _settings = null!;
    private WindowState _preFullscreenState = WindowState.Normal;
    private PixelPoint _lastNormalPosition;
    private double _lastNormalWidth;
    private double _lastNormalHeight;
    private bool _hasNormalBounds;
    private readonly Dictionary<EpubReaderViewModel, EpubReaderView> _epubViews = new();
    private readonly Avalonia.Media.TranslateTransform _batchProgressTransform = new(24, 60);
    private bool _isDraggingBatchProgress;
    private Point _batchDragStartPointer;
    private Point _batchDragStartOffset;
    private bool _isResizingBatchProgress;
    private bool _batchResizeHoriz;
    private bool _batchResizeVert;
    private Point _batchResizeStartPos;
    private double _batchResizeStartWidth;
    private double _batchResizeStartHeight;

    public MainWindow()
    {
        InitializeComponent();
    }

    public MainWindow(MainWindowViewModel vm, AppSettings settings)
    {
        InitializeComponent();
        BatchProgressPanel.RenderTransform = _batchProgressTransform;
        _vm = vm;
        _settings = settings;
        DataContext = vm;

        Width = Math.Max(900, settings.WindowWidth);
        Height = Math.Max(600, settings.WindowHeight);
        _lastNormalWidth = Width;
        _lastNormalHeight = Height;
        if (settings.WindowX.HasValue && settings.WindowY.HasValue)
        {
            var candidate = new PixelPoint(settings.WindowX.Value, settings.WindowY.Value);
            var workingAreas = Screens?.All.Select(s => s.WorkingArea).ToList();
            if (workingAreas is null || workingAreas.Count == 0 ||
                IsPositionOnAnyScreen(candidate, (int)Width, (int)Height, workingAreas))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = candidate;
                _lastNormalPosition = Position;
                _hasNormalBounds = true;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
        }
        if (settings.WindowFullscreen)
        {
            _preFullscreenState = settings.WindowMaximized ? WindowState.Maximized : WindowState.Normal;
            WindowState = WindowState.FullScreen;
            _vm.OnWindowFullscreenChanged(true);
        }
        else if (settings.WindowMaximized)
        {
            WindowState = WindowState.Maximized;
        }
        _vm.IsMaximized = WindowState == WindowState.Maximized;

        WireWindowEvents();
    }

    private void WireWindowEvents()
    {
        _vm.RequestOpenFilePathAsync = PickComicFileAsync;
        _vm.RequestOpenFolderPathAsync = PickComicFolderAsync;
        _vm.RequestSaveLibraryFileAsync = PickLibrarySaveFileAsync;
        _vm.RequestOpenLibraryFileAsync = PickLibraryOpenFileAsync;
        _vm.ExportVm.RequestSaveFilePathAsync = PickSaveComicFileAsync;
        _vm.SettingsVm.RequestPickExportFolderAsync = () => PickExportFolderAsync();
        _vm.SettingsVm.RequestPickLogFileAsync = PickLogFileAsync;
        _vm.BatchExportVm.RequestPickFilesAsync = PickMultipleComicFilesAsync;
        _vm.BatchExportVm.RequestPickFolderAsync = PickComicFolderAsync;
        _vm.BatchExportVm.RequestPickOutputFolderAsync = current => PickExportFolderAsync(current);

        _vm.BatchExportVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BatchExportViewModel.IsProgressModalOpen) && _vm.BatchExportVm.IsProgressModalOpen)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    double rootW = Bounds.Width > 0 ? Bounds.Width : 900;
                    double rootH = Bounds.Height > 0 ? Bounds.Height : 600;
                    double panelW = BatchProgressPanel.Bounds.Width > 0 ? BatchProgressPanel.Bounds.Width : 430;
                    double panelH = BatchProgressPanel.Bounds.Height > 0 ? BatchProgressPanel.Bounds.Height : 200;
                    SetClampedBatchProgressPosition((rootW - panelW) / 2.0, (rootH - panelH) / 2.0);
                }, DispatcherPriority.Loaded);
            }
        };

        _vm.MinimizeRequested += () => WindowState = WindowState.Minimized;
        _vm.MaximizeRestoreRequested += ToggleMaximizeRestore;
        _vm.CloseWindowRequested += Close;
        _vm.FullscreenToggleRequested += ToggleFullscreen;
        _vm.CopyTextToClipboard = text => _vm.FireAndForget(TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(text), "CopyTextToClipboard");
        _vm.RequestClipboardImageAsync = () => PlatformService.GetClipboardImagePngAsync(TopLevel.GetTopLevel(this));

        PositionChanged += (_, _) => TrackNormalBounds();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty)
            {
                _vm.IsMaximized = WindowState == WindowState.Maximized;
                // SHL-18: mantener IsFullscreen sincronizado si el SO sale de pantalla completa.
                bool isFs = WindowState == WindowState.FullScreen;
                if (_vm.IsFullscreen != isFs)
                    _vm.OnWindowFullscreenChanged(isFs);
            }
        };
        SizeChanged += (_, _) =>
        {
            TrackNormalBounds();
            if (BatchProgressPanel.IsVisible)
                SetClampedBatchProgressPosition(_batchProgressTransform.X, _batchProgressTransform.Y);
        };

        Closing += (_, _) =>
        {
            TrackNormalBounds();
            if (_hasNormalBounds)
            {
                _settings.WindowWidth = Math.Max(900, _lastNormalWidth);
                _settings.WindowHeight = Math.Max(600, _lastNormalHeight);
                _settings.WindowX = _lastNormalPosition.X;
                _settings.WindowY = _lastNormalPosition.Y;
            }
            bool isFs = WindowState == WindowState.FullScreen;
            _settings.WindowFullscreen = isFs;
            _settings.WindowMaximized = isFs
                ? (_preFullscreenState == WindowState.Maximized)
                : (WindowState == WindowState.Maximized);
            _vm.SaveAllOnShutdown();
        };

        Deactivated += (_, _) =>
        {
            if (_vm.ActiveTab?.Reader is { } reader)
                reader.MagnifierActive = false;
        };

        HiddenControlFocusGuard.RegisterRestoreHandler(this, FocusActiveView);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            // SHL-02: capturar atajos en fase Tunnel para que Space/Enter/Tab/flechas/PgUp/PgDn/Home/End
            // no sean consumidos antes por el control con foco.
            if (_vm.HelpVm.IsOpen && _vm.HelpVm.IsCapturingShortcut)
            {
                _vm.HelpVm.HandleCapturedKey(e);
                e.Handled = true;
                return;
            }
            if (_vm.HelpVm.IsOpen && _vm.HelpVm.HasConflict)
            {
                if (e.Key == Key.Escape)
                    _vm.HelpVm.CancelConflictCommand.Execute(null);
                e.Handled = true;
                return;
            }

            if (HiddenControlFocusGuard.IsFocusTrappedInHiddenControl(this))
            {
                FocusManager?.ClearFocus();
                FocusActiveView();
            }
        }, RoutingStrategies.Tunnel);

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);

        _vm.SettingsVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(SettingsViewModel.IsOpen)) return;
            if (_vm.SettingsVm.IsOpen)
                Dispatcher.UIThread.Post(() => FocusFirstFocusableIn(SettingsModalOverlay), DispatcherPriority.Input);
            else
                Dispatcher.UIThread.Post(FocusActiveView, DispatcherPriority.Input);
        };
        _vm.HelpVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(HelpDialogViewModel.IsOpen)) return;
            if (_vm.HelpVm.IsOpen)
                Dispatcher.UIThread.Post(() => FocusFirstFocusableIn(HelpDialogOverlay), DispatcherPriority.Input);
            else
                Dispatcher.UIThread.Post(FocusActiveView, DispatcherPriority.Input);
        };
        _vm.ExportVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(ExportDialogViewModel.IsOpen)) return;
            if (_vm.ExportVm.IsOpen)
                Dispatcher.UIThread.Post(() => FocusFirstFocusableIn(ExportDialogOverlay), DispatcherPriority.Input);
            else
                Dispatcher.UIThread.Post(FocusActiveView, DispatcherPriority.Input);
        };
        _vm.BatchExportVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BatchExportViewModel.IsOpen))
            {
                if (_vm.BatchExportVm.IsOpen)
                    Dispatcher.UIThread.Post(() => FocusFirstFocusableIn(BatchExportDialogOverlay), DispatcherPriority.Input);
                else
                    Dispatcher.UIThread.Post(FocusActiveView, DispatcherPriority.Input);
            }
            else if (e.PropertyName == nameof(BatchExportViewModel.IsProgressModalOpen) && !_vm.BatchExportVm.IsProgressModalOpen)
            {
                Dispatcher.UIThread.Post(FocusActiveView, DispatcherPriority.Input);
            }
        };

        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.IsAdjacentComicDialogOpen))
            {
                if (_vm.IsAdjacentComicDialogOpen)
                    Dispatcher.UIThread.Post(() => AdjacentContinueBtn.Focus(), DispatcherPriority.Input);
                else
                    Dispatcher.UIThread.Post(FocusActiveView, DispatcherPriority.Input);
            }
            else if (e.PropertyName == nameof(MainWindowViewModel.IsContinueDialogOpen))
            {
                if (_vm.IsContinueDialogOpen)
                    Dispatcher.UIThread.Post(() => ContinueYesBtn.Focus(), DispatcherPriority.Input);
                else
                    Dispatcher.UIThread.Post(FocusActiveView, DispatcherPriority.Input);
            }
            else if (e.PropertyName == nameof(MainWindowViewModel.IsAlertOpen))
            {
                if (_vm.IsAlertOpen)
                    Dispatcher.UIThread.Post(() => AlertCloseBtn.Focus(), DispatcherPriority.Input);
                else
                    Dispatcher.UIThread.Post(FocusActiveView, DispatcherPriority.Input);
            }
            else if (e.PropertyName == nameof(MainWindowViewModel.IsClearLibraryDialogOpen))
            {
                if (_vm.IsClearLibraryDialogOpen)
                    Dispatcher.UIThread.Post(() => ClearLibCancelBtn.Focus(), DispatcherPriority.Input);
                else
                    Dispatcher.UIThread.Post(FocusActiveView, DispatcherPriority.Input);
            }
            else if (e.PropertyName == nameof(MainWindowViewModel.IsDisableMultiExplorerDialogOpen))
            {
                if (_vm.IsDisableMultiExplorerDialogOpen)
                    Dispatcher.UIThread.Post(() => DisableMultiExplorerCancelBtn.Focus(), DispatcherPriority.Input);
                else
                    Dispatcher.UIThread.Post(FocusActiveView, DispatcherPriority.Input);
            }
            else if (e.PropertyName == nameof(MainWindowViewModel.IsMissingFileDialogOpen))
            {
                if (_vm.IsMissingFileDialogOpen)
                    Dispatcher.UIThread.Post(() => MissingRemoveYesBtn.Focus(), DispatcherPriority.Input);
                else
                    Dispatcher.UIThread.Post(FocusActiveView, DispatcherPriority.Input);
            }
            else if (e.PropertyName == nameof(MainWindowViewModel.IsImportLibraryDialogOpen))
            {
                if (_vm.IsImportLibraryDialogOpen)
                    Dispatcher.UIThread.Post(() => ImportCancelBtn.Focus(), DispatcherPriority.Input);
                else
                    Dispatcher.UIThread.Post(FocusActiveView, DispatcherPriority.Input);
            }
            else if (e.PropertyName is nameof(MainWindowViewModel.ActiveTab) or nameof(MainWindowViewModel.IsEpubActive))
            {
                SyncActiveEpubView();
            }
        };

        _vm.Tabs.CollectionChanged += (_, _) => SyncActiveEpubView();
        SyncActiveEpubView();
    }

    public void FocusActiveView()
    {
        if (_vm is null) return;

        if (_vm.IsAlertOpen && AlertCloseBtn.IsEffectivelyVisible)
        {
            AlertCloseBtn.Focus();
            return;
        }
        if (_vm.IsImportLibraryDialogOpen && ImportCancelBtn.IsEffectivelyVisible)
        {
            ImportCancelBtn.Focus();
            return;
        }
        if (_vm.IsContinueDialogOpen && ContinueYesBtn.IsEffectivelyVisible)
        {
            ContinueYesBtn.Focus();
            return;
        }
        if (_vm.IsClearLibraryDialogOpen && ClearLibCancelBtn.IsEffectivelyVisible)
        {
            ClearLibCancelBtn.Focus();
            return;
        }
        if (_vm.IsDisableMultiExplorerDialogOpen && DisableMultiExplorerCancelBtn.IsEffectivelyVisible)
        {
            DisableMultiExplorerCancelBtn.Focus();
            return;
        }
        if (_vm.IsMissingFileDialogOpen && MissingRemoveYesBtn.IsEffectivelyVisible)
        {
            MissingRemoveYesBtn.Focus();
            return;
        }
        if (_vm.IsAdjacentComicDialogOpen && AdjacentContinueBtn.IsEffectivelyVisible)
        {
            AdjacentContinueBtn.Focus();
            return;
        }
        if (_vm.HelpVm.IsOpen && this.FindDescendantOfType<HelpDialog>() is { IsEffectivelyVisible: true } helpDlg)
        {
            helpDlg.Focus();
            return;
        }
        if (_vm.SettingsVm.IsOpen && this.FindDescendantOfType<SettingsDrawerView>() is { IsEffectivelyVisible: true } settingsView)
        {
            settingsView.Focus();
            return;
        }
        if (_vm.ExportVm.IsOpen && this.FindDescendantOfType<ExportDialog>() is { IsEffectivelyVisible: true } exportDlg)
        {
            exportDlg.Focus();
            return;
        }
        if (_vm.BatchExportVm.IsOpen && this.FindDescendantOfType<BatchExportDialog>() is { IsEffectivelyVisible: true } batchDlg)
        {
            batchDlg.Focus();
            return;
        }

        if (_vm.IsReaderActive && this.FindDescendantOfType<ReaderView>() is { IsEffectivelyVisible: true } readerView)
        {
            readerView.FocusReadingSurface();
            return;
        }
        if (_vm.IsEpubActive && GetActiveEpubReaderView() is { IsEffectivelyVisible: true } epubView)
        {
            epubView.FocusReadingSurface();
            return;
        }
        if (_vm.IsExplorerActive && this.FindDescendantOfType<ExplorerView>() is { IsEffectivelyVisible: true } explorerView)
        {
            explorerView.Focus();
            return;
        }
        if (!_vm.IsAnyReaderActive && this.FindDescendantOfType<LibraryView>() is { IsEffectivelyVisible: true } libraryView)
        {
            libraryView.Focus();
            return;
        }

        Focus();
    }

    private void SyncActiveEpubView()
    {
        if (_vm is null || EpubViewsHost is null) return;

        var liveEpubs = new HashSet<EpubReaderViewModel>();
        foreach (var tab in _vm.Tabs)
        {
            if (tab.EpubReader is not null)
                liveEpubs.Add(tab.EpubReader);
        }

        foreach (var stale in _epubViews.Keys.Where(k => !liveEpubs.Contains(k)).ToList())
        {
            var view = _epubViews[stale];
            view.DataContext = null;
            EpubViewsHost.Children.Remove(view);
            _epubViews.Remove(stale);
        }

        var active = _vm.ActiveTab?.EpubReader;
        if (active is not null && !_epubViews.ContainsKey(active))
        {
            var view = new EpubReaderView { DataContext = active };
            _epubViews[active] = view;
            EpubViewsHost.Children.Add(view);
        }

        foreach (var kv in _epubViews)
            kv.Value.IsVisible = ReferenceEquals(kv.Key, active);
    }

    private EpubReaderView? GetActiveEpubReaderView()
    {
        var active = _vm?.ActiveTab?.EpubReader;
        return active is not null && _epubViews.TryGetValue(active, out var view) ? view : null;
    }

    private void TrackNormalBounds()
    {
        if (WindowState != WindowState.Normal) return;
        if (Width >= 900 && Height >= 600)
        {
            _lastNormalWidth = Width;
            _lastNormalHeight = Height;
            _lastNormalPosition = Position;
            _hasNormalBounds = true;
        }
    }

    private void ToggleMaximizeRestore()
    {
        if (WindowState == WindowState.FullScreen)
        {
            WindowState = _preFullscreenState;
            _vm.OnWindowFullscreenChanged(false);
        }

        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void ToggleFullscreen()
    {
        if (WindowState == WindowState.FullScreen)
        {
            WindowState = _preFullscreenState;
            _vm.OnWindowFullscreenChanged(false);
        }
        else
        {
            _preFullscreenState = WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
            WindowState = WindowState.FullScreen;
            _vm.OnWindowFullscreenChanged(true);
        }
    }

    private async Task<string?> PickComicFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = _vm.Loc["file.open"],
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(_vm.Loc["dialog.filterComics"])
                {
                    Patterns = ["*.cbz", "*.cbr", "*.cb7", "*.cbt", "*.zip", "*.rar", "*.7z", "*.tar", "*.pdf", "*.epub", "*.fb2", "*.fb2.zip", "*.md", "*.markdown", "*.txt"]
                },
                FilePickerFileTypes.All
            ]
        });

        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private async Task<IReadOnlyList<string>> PickMultipleComicFilesAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = _vm.Loc["batch.addFiles"],
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType(_vm.Loc["dialog.filterComics"])
                {
                    Patterns = ["*.cbz", "*.cbr", "*.cb7", "*.cbt", "*.zip", "*.rar", "*.7z", "*.tar", "*.pdf"]
                },
                FilePickerFileTypes.All
            ]
        });

        return files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrWhiteSpace(p)).Cast<string>().ToList();
    }

    private async Task<string?> PickComicFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = _vm.Loc["file.openFolder"],
            AllowMultiple = false
        });

        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private async Task<string?> PickSaveComicFileAsync(string defaultFileName, string extension)
    {
        IStorageFolder? startFolder = null;
        if (!string.IsNullOrWhiteSpace(_settings.ExportOutputFolder) && Directory.Exists(_settings.ExportOutputFolder))
        {
            try { startFolder = await StorageProvider.TryGetFolderFromPathAsync(_settings.ExportOutputFolder); }
            catch { }
        }

        FilePickerFileType[] fileTypeChoices = extension switch
        {
            "epub" => [new FilePickerFileType("EPUB") { Patterns = ["*.epub"] }],
            "pdf" => [new FilePickerFileType("PDF") { Patterns = ["*.pdf"] }],
            _ => [new FilePickerFileType("Comic Book Archive (CBZ)") { Patterns = ["*.cbz"] }]
        };

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = _vm.Loc["toolbar.export"],
            SuggestedFileName = defaultFileName,
            SuggestedStartLocation = startFolder,
            DefaultExtension = extension,
            FileTypeChoices = fileTypeChoices
        });

        return file?.TryGetLocalPath();
    }

    private async Task<string?> PickExportFolderAsync(string? initialPath = null)
    {
        string targetDir = !string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath)
            ? initialPath
            : Environment.CurrentDirectory;
        IStorageFolder? startFolder = null;
        try { startFolder = await StorageProvider.TryGetFolderFromPathAsync(targetDir); }
        catch { }

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = _vm.Loc["settings.exportDestFolder"],
            AllowMultiple = false,
            SuggestedStartLocation = startFolder
        });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private async Task<string?> PickLibrarySaveFileAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = _vm.Loc["library.saveTooltip"],
            SuggestedFileName = "lupasreader-library",
            DefaultExtension = "json",
            FileTypeChoices =
            [
                new FilePickerFileType("JSON") { Patterns = ["*.json"] }
            ]
        });

        return file?.TryGetLocalPath();
    }

    private async Task<string?> PickLibraryOpenFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = _vm.Loc["library.loadTooltip"],
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("JSON") { Patterns = ["*.json"] },
                FilePickerFileTypes.All
            ]
        });

        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private async Task<string?> PickLogFileAsync(string currentPath)
    {
        IStorageFolder? startFolder = null;
        var dir = Path.GetDirectoryName(currentPath);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
        {
            try { startFolder = await StorageProvider.TryGetFolderFromPathAsync(dir); }
            catch { }
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = _vm.Loc["settings.logPath"],
            SuggestedFileName = Path.GetFileName(currentPath),
            SuggestedStartLocation = startFolder,
            DefaultExtension = "log",
            FileTypeChoices =
            [
                new FilePickerFileType("Log files") { Patterns = ["*.log", "*.txt"] },
                FilePickerFileTypes.All
            ]
        });
        return file?.TryGetLocalPath();
    }

    private void Titlebar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private void Titlebar_DoubleTapped(object? sender, TappedEventArgs e)
    {
        ToggleMaximizeRestore();
    }

    private TabViewModel? _draggingTab;
    private Point _tabDragStartPoint;
    private bool _isDraggingTab;
    private bool _tabOrderChanged;

    private void Tab_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border border || border.DataContext is not TabViewModel tab) return;
        if (e.Source is Visual src && src.FindAncestorOfType<Button>() is not null) return;

        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsMiddleButtonPressed)
        {
            _vm.CloseTab(tab);
            e.Handled = true;
        }
        else if (props.IsLeftButtonPressed)
        {
            _vm.SelectTab(tab);
            _draggingTab = tab;
            _tabDragStartPoint = e.GetPosition(TabsItemsControl);
            _isDraggingTab = false;
            e.Pointer.Capture(TabsItemsControl);
        }
    }

    private void Tabs_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (_draggingTab is null) return;
        var pos = e.GetPosition(TabsItemsControl);
        if (!_isDraggingTab)
        {
            if (Math.Abs(pos.X - _tabDragStartPoint.X) < 6) return;
            _isDraggingTab = true;
        }

        int currentIdx = _vm.Tabs.IndexOf(_draggingTab);
        if (currentIdx < 0) return;

        for (int i = 0; i < currentIdx; i++)
        {
            var container = TabsItemsControl.ContainerFromIndex(i);
            if (container is not null && pos.X < container.Bounds.Center.X)
            {
                _vm.MoveTab(_draggingTab, i, persist: false);
                _tabOrderChanged = true;
                return;
            }
        }

        for (int i = _vm.Tabs.Count - 1; i > currentIdx; i--)
        {
            var container = TabsItemsControl.ContainerFromIndex(i);
            if (container is not null && pos.X > container.Bounds.Center.X)
            {
                _vm.MoveTab(_draggingTab, i, persist: false);
                _tabOrderChanged = true;
                return;
            }
        }
    }

    private void Tabs_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_draggingTab is null) return;
        _draggingTab = null;
        _isDraggingTab = false;
        if (_tabOrderChanged)
        {
            _tabOrderChanged = false;
            _vm.PersistSession();
        }
        if (e.Pointer.Captured == TabsItemsControl)
            e.Pointer.Capture(null);
    }

    private void Tabs_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _draggingTab = null;
        _isDraggingTab = false;
        if (_tabOrderChanged)
        {
            _tabOrderChanged = false;
            _vm.PersistSession();
        }
    }

    private void TabClose_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TabViewModel tab })
        {
            _vm.CloseTab(tab);
            e.Handled = true;
        }
    }

    private void SettingsBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _vm.SettingsVm.Close();
    }

    private static void FocusFirstFocusableIn(Control? root)
    {
        if (root is null || !root.IsVisible) return;
        var target = root.GetVisualDescendants()
            .OfType<InputElement>()
            .FirstOrDefault(c => c.Focusable && c.IsEffectivelyVisible && c.IsEffectivelyEnabled);
        target?.Focus();
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        // SHL-17: impedir drag & drop mientras haya un modal bloqueante o carga activa.
        if (_vm.BatchExportVm.IsOpen || HasBlockingModalOpen())
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }
        if (!e.Data.Contains(DataFormats.Files))
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }
        e.DragEffects = DragDropEffects.Copy;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (_vm.BatchExportVm.IsOpen || HasBlockingModalOpen()) return;
        if (!e.Data.Contains(DataFormats.Files)) return;

        try
        {
            var localPaths = e.Data.GetFiles()?
                .Select(item => item.TryGetLocalPath())
                .Where(p => !string.IsNullOrEmpty(p) &&
                            (ComicSourceHelpers.IsSupportedComicFile(p) || Directory.Exists(p)))
                .Select(p => p!)
                .ToList();
            if (localPaths is null || localPaths.Count == 0) return;

            foreach (var localPath in localPaths)
            {
                await _vm.OpenComicAsync(localPath, openInNewTabIfReading: true, addToLibrary: _vm.AddToLibraryFromExternal);
            }
        }
        catch (Exception ex)
        {
            _vm?.Log.Error("DragDrop", "Error al procesar archivos soltados", ex);
            _vm?.ShowAlert(_vm.Loc.Translate("err.open", ("error", ex.Message)));
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == OffScreenMarginProperty && RootPanel is not null)
            RootPanel.Margin = OffScreenMargin;
    }

    private bool HasBlockingModalOpen()
        => _vm is not null &&
           (_vm.IsLoading ||
            _vm.IsAlertOpen ||
            _vm.IsContinueDialogOpen ||
            _vm.IsClearLibraryDialogOpen ||
            _vm.IsDisableMultiExplorerDialogOpen ||
            _vm.IsMissingFileDialogOpen ||
            _vm.IsImportLibraryDialogOpen ||
            _vm.IsAdjacentComicDialogOpen ||
            _vm.ExportVm.IsOpen ||
            _vm.BatchExportVm.IsOpen ||
            _vm.SettingsVm.IsOpen ||
            _vm.HelpVm.IsOpen);

    internal void DispatchKeyDownForTest(KeyEventArgs e) => OnKeyDown(e);

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (e.Handled || _vm is null || HasBlockingModalOpen()) return;
        if (FocusManager?.GetFocusedElement() is TextBox) return;

        if (_vm.IsExplorerActive &&
            !_vm.SettingsVm.IsOpen && !_vm.HelpVm.IsOpen &&
            this.FindDescendantOfType<ExplorerView>() is { } explorerView &&
            explorerView.HandleExplorerTextInput(e))
        {
            e.Handled = true;
        }
    }

    internal static bool IsPositionOnAnyScreen(
        PixelPoint pos,
        int width,
        int height,
        IReadOnlyList<PixelRect> workingAreas)
    {
        var titleStrip = new PixelRect(pos.X, pos.Y, Math.Max(100, width), Math.Clamp(height, 40, 40));
        foreach (var area in workingAreas)
        {
            var overlap = titleStrip.Intersect(area);
            if (overlap.Width >= 50 && overlap.Height >= 20)
                return true;
        }
        return false;
    }

    private void NewTabFlyout_Opening(object? sender, EventArgs e)
        => _vm?.FireAndForget(_vm.RefreshClipboardImageStateAsync(), "RefreshClipboardImageState");

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;

        // Captura de atajo en el diálogo de ayuda (intercepta cualquier tecla antes de ejecutar comandos)
        if (_vm.HelpVm.IsOpen && _vm.HelpVm.IsCapturingShortcut)
        {
            _vm.HelpVm.HandleCapturedKey(e);
            e.Handled = true;
            return;
        }
        if (_vm.HelpVm.IsOpen && _vm.HelpVm.HasConflict)
        {
            if (e.Key == Key.Escape)
                _vm.HelpVm.CancelConflictCommand.Execute(null);
            e.Handled = true;
            return;
        }

        var sc = _vm.Shortcuts;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        // Prioridad estricta: bloqueantes globales y modales antes de cualquier atajo global o de lectura
        if (_vm.IsLoading)
        {
            e.Handled = true;
            return;
        }

        if (_vm.IsAlertOpen)
        {
            if (e.Key is Key.Enter or Key.Return or Key.Space or Key.Escape)
                _vm.CloseAlertCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (_vm.IsContinueDialogOpen)
        {
            if (e.Key is Key.Tab or Key.Left or Key.Right)
            {
                if (ContinueYesBtn.IsFocused)
                    ContinueNoBtn.Focus();
                else
                    ContinueYesBtn.Focus();
            }
            else if (e.Key is Key.Enter or Key.Return or Key.Space)
            {
                if (ContinueNoBtn.IsFocused)
                    _vm.ContinueFromBeginningCommand.Execute(null);
                else
                    _vm.ContinueFromSavedCommand.Execute(null);
            }
            else if (e.Key == Key.Escape)
            {
                _vm.ContinueFromBeginningCommand.Execute(null);
            }
            e.Handled = true;
            return;
        }

        if (_vm.IsClearLibraryDialogOpen)
        {
            if (e.Key is Key.Tab or Key.Left or Key.Right)
            {
                if (ClearLibConfirmBtn.IsFocused)
                    ClearLibCancelBtn.Focus();
                else
                    ClearLibConfirmBtn.Focus();
            }
            else if (e.Key is Key.Enter or Key.Return or Key.Space)
            {
                if (ClearLibConfirmBtn.IsFocused)
                    _vm.ConfirmClearLibraryCommand.Execute(null);
                else
                    _vm.CancelClearLibraryCommand.Execute(null);
            }
            else if (e.Key == Key.Escape)
            {
                _vm.CancelClearLibraryCommand.Execute(null);
            }
            e.Handled = true;
            return;
        }

        if (_vm.IsDisableMultiExplorerDialogOpen)
        {
            if (e.Key is Key.Tab or Key.Left or Key.Right)
            {
                if (DisableMultiExplorerConfirmBtn.IsFocused)
                    DisableMultiExplorerCancelBtn.Focus();
                else
                    DisableMultiExplorerConfirmBtn.Focus();
            }
            else if (e.Key is Key.Enter or Key.Return or Key.Space)
            {
                if (DisableMultiExplorerConfirmBtn.IsFocused)
                    _vm.ConfirmDisableMultiExplorerCommand.Execute(null);
                else
                    _vm.CancelDisableMultiExplorerCommand.Execute(null);
            }
            else if (e.Key == Key.Escape)
            {
                _vm.CancelDisableMultiExplorerCommand.Execute(null);
            }
            e.Handled = true;
            return;
        }

        if (_vm.IsMissingFileDialogOpen)
        {
            if (e.Key is Key.Tab or Key.Left or Key.Right)
            {
                if (MissingRemoveYesBtn.IsFocused)
                    MissingRemoveNoBtn.Focus();
                else
                    MissingRemoveYesBtn.Focus();
            }
            else if (e.Key is Key.Enter or Key.Return or Key.Space)
            {
                if (MissingRemoveNoBtn.IsFocused)
                    _vm.CancelRemoveMissingCommand.Execute(null);
                else
                    _vm.ConfirmRemoveMissingCommand.Execute(null);
            }
            else if (e.Key == Key.Escape)
            {
                _vm.CancelRemoveMissingCommand.Execute(null);
            }
            e.Handled = true;
            return;
        }

        if (_vm.IsImportLibraryDialogOpen)
        {
            if (e.Key is Key.Tab or Key.Left or Key.Right)
            {
                bool backward = e.Key == Key.Left || (e.Key == Key.Tab && shift);
                if (ImportKeepBtn.IsFocused)
                    (backward ? ImportCancelBtn : ImportReplaceBtn).Focus();
                else if (ImportReplaceBtn.IsFocused)
                    (backward ? ImportKeepBtn : ImportCancelBtn).Focus();
                else
                    (backward ? ImportReplaceBtn : ImportKeepBtn).Focus();
            }
            else if (e.Key is Key.Enter or Key.Return or Key.Space)
            {
                if (ImportKeepBtn.IsFocused)
                    _vm.ConfirmImportKeepLibraryCommand.Execute(null);
                else if (ImportReplaceBtn.IsFocused)
                    _vm.ConfirmImportReplaceLibraryCommand.Execute(null);
                else
                    _vm.CancelImportLibraryCommand.Execute(null);
            }
            else if (e.Key == Key.Escape)
            {
                _vm.CancelImportLibraryCommand.Execute(null);
            }
            e.Handled = true;
            return;
        }

        if (_vm.ExportVm.IsOpen)
        {
            if (e.Key == Key.Escape)
            {
                _vm.ExportVm.CancelOrCloseCommand.Execute(null);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Tab || FocusManager?.GetFocusedElement() is TextBox)
                return;
            e.Handled = true;
            return;
        }

        if (_vm.BatchExportVm.IsOpen)
        {
            if (e.Key == Key.Escape)
            {
                if (_vm.BatchExportVm.IsEffectsOpen)
                {
                    if (_vm.BatchExportVm.Effects.IsSavePresetOpen)
                        _vm.BatchExportVm.Effects.CancelSavePresetCommand.Execute(null);
                    else
                        _vm.BatchExportVm.IsEffectsOpen = false;
                }
                else if (_vm.BatchExportVm.IsExportOptionsOpen)
                    _vm.BatchExportVm.IsExportOptionsOpen = false;
                else if (_vm.BatchExportVm.IsRecursivePromptOpen)
                    _vm.BatchExportVm.CancelRecursiveFoldersCommand.Execute(null);
                else if (_vm.BatchExportVm.IsDeleteConfirmOpen)
                    _vm.BatchExportVm.CancelDeleteConfirmCommand.Execute(null);
                else if (!_vm.BatchExportVm.IsConverting)
                    _vm.BatchExportVm.IsOpen = false;
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Tab || FocusManager?.GetFocusedElement() is TextBox)
                return;
            e.Handled = true;
            return;
        }

        if (_vm.HelpVm.IsOpen)
        {
            if (e.Key == Key.Escape)
            {
                _vm.HelpVm.Close();
                e.Handled = true;
                return;
            }
            // SHL-03: no cerrar el cajón al escribir el atajo (p. ej. 's') dentro de un TextBox.
            if (FocusManager?.GetFocusedElement() is TextBox)
                return;
            if (sc.Matches(ShortcutAction.ToggleHelp, e))
            {
                _vm.HelpVm.Close();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Tab)
                return;
            e.Handled = true;
            return;
        }

        if (_vm.SettingsVm.IsOpen)
        {
            if (e.Key == Key.Escape)
            {
                _vm.SettingsVm.Close();
                e.Handled = true;
                return;
            }
            // SHL-03: escribir 's' dentro de un TextBox de Ajustes no debe cerrar el cajón.
            if (FocusManager?.GetFocusedElement() is TextBox)
                return;
            if (sc.Matches(ShortcutAction.ToggleSettings, e))
            {
                _vm.SettingsVm.Close();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Tab)
                return;
            e.Handled = true;
            return;
        }

        // SHL-21: diálogo modal "Siguiente cómic" tiene prioridad sobre overlays del lector.
        if (_vm.IsAdjacentComicDialogOpen)
        {
            if (e.Key is Key.Tab or Key.Left or Key.Right)
            {
                if (AdjacentContinueBtn.IsFocused)
                    AdjacentCancelBtn.Focus();
                else
                    AdjacentContinueBtn.Focus();
            }
            else if (e.Key is Key.Enter or Key.Return or Key.Space)
            {
                if (AdjacentCancelBtn.IsFocused)
                    _vm.CancelAdjacentComicCommand.Execute(null);
                else
                    _vm.ConfirmAdjacentComicCommand.Execute(null);
            }
            else if (e.Key == Key.Escape)
            {
                _vm.CancelAdjacentComicCommand.Execute(null);
            }
            e.Handled = true;
            return;
        }

        if (_vm.IsReaderActive && _vm.ActiveTab?.Reader is { IsEffectsOpen: true, Effects.IsSavePresetOpen: true } rPreset)
        {
            if (e.Key == Key.Escape)
            {
                rPreset.Effects.CancelSavePresetCommand.Execute(null);
                e.Handled = true;
                return;
            }
            if (FocusManager?.GetFocusedElement() is TextBox)
                return;
            e.Handled = true;
            return;
        }

        if (_vm.IsReaderActive && _vm.ActiveTab?.Reader is { IsOcrResultOpen: true } rOcr)
        {
            if (e.Key == Key.Escape)
            {
                rOcr.CloseOcrResult();
                e.Handled = true;
                return;
            }
            if (FocusManager?.GetFocusedElement() is TextBox)
                return;
            e.Handled = true;
            return;
        }

        if (_vm.IsReaderActive && _vm.ActiveTab?.Reader is { IsBookmarkDialogOpen: true } rBm)
        {
            if (e.Key == Key.Escape)
            {
                rBm.CancelBookmarkDialogCommand.Execute(null);
                e.Handled = true;
                return;
            }
            if (FocusManager?.GetFocusedElement() is TextBox)
                return;
            e.Handled = true;
            return;
        }

        if (_vm.IsEpubActive && GetActiveEpubReaderView() is { IsNoteModalOpen: true } evNote)
        {
            if (e.Key == Key.Escape)
            {
                evNote.CloseNoteModal();
                e.Handled = true;
                return;
            }
            if (FocusManager?.GetFocusedElement() is TextBox)
                return;
            e.Handled = true;
            return;
        }

        // Modales activos en Explorador o Biblioteca: bloquear atajos globales detrás del modal
        if (_vm.IsExplorerActive &&
            (_vm.ActiveExplorer.IsNewCollectionDialogOpen ||
             _vm.ActiveExplorer.IsCollectionExistsDialogOpen ||
             _vm.ActiveExplorer.IsBookmarkDialogOpen ||
             _vm.ActiveExplorer.IsMissingBookmarkDialogOpen ||
             _vm.ActiveExplorer.IsPropertiesDialogOpen))
        {
            if (this.FindDescendantOfType<ExplorerView>() is { } evModal)
            {
                evModal.HandleExplorerKeyDown(e, sc);
                return;
            }
            if (e.Key != Key.Escape && FocusManager?.GetFocusedElement() is TextBox)
                return;
            e.Handled = true;
            return;
        }

        if (!_vm.IsAnyReaderActive &&
            (_vm.Library.IsDeleteWithItemsDialogOpen ||
             _vm.Library.IsDeleteWithItemsFinalDialogOpen ||
             _vm.Library.IsDeleteCollectionDialogOpen ||
             _vm.Library.IsCollectionNameDialogOpen ||
             _vm.Library.IsTagsDialogOpen ||
             _vm.Library.IsCoverPickerOpen ||
             _vm.Library.IsMetadataOpen))
        {
            if (this.FindDescendantOfType<LibraryView>() is { } lvModal)
            {
                if (lvModal.HandleLibraryKeyDown(e))
                {
                    e.Handled = true;
                    return;
                }
                if (FocusManager?.GetFocusedElement() is TextBox)
                    return;
            }
            e.Handled = true;
            return;
        }

        // Ignorar atajos globales y de lectura si hay un TextBox con foco,
        // salvo Escape cuando hay un overlay transitorio de EPUB abierto (BOOK-21).
        if (FocusManager?.GetFocusedElement() is TextBox)
        {
            if (e.Key == Key.Escape && _vm.IsEpubActive && GetActiveEpubReaderView() is { } evTextEsc && evTextEsc.TryCloseTransientOverlay())
                e.Handled = true;
            return;
        }

        if (sc.Matches(ShortcutAction.OpenFile, e))
        {
            _vm.FireAndForget(_vm.OpenFileDialogAsync(), "OpenFileDialog", alertOnError: true);
            e.Handled = true;
            return;
        }
        if (sc.Matches(ShortcutAction.NewTab, e))
        {
            _vm.NewTab();
            e.Handled = true;
            return;
        }
        if (sc.Matches(ShortcutAction.CloseTab, e))
        {
            _vm.CloseTab(_vm.ActiveTab);
            e.Handled = true;
            return;
        }
        if (sc.Matches(ShortcutAction.SwitchTab, e, allowExtraShift: true))
        {
            _vm.SwitchRelativeTab(shift ? -1 : 1);
            e.Handled = true;
            return;
        }
        if (_vm.IsReaderActive && sc.Matches(ShortcutAction.NextComic, e))
        {
            _vm.FireAndForget(_vm.OpenAdjacentComicAsync(1), "OpenNextComic", alertOnError: true);
            e.Handled = true;
            return;
        }
        if (_vm.IsReaderActive && sc.Matches(ShortcutAction.PrevComic, e))
        {
            _vm.FireAndForget(_vm.OpenAdjacentComicAsync(-1), "OpenPrevComic", alertOnError: true);
            e.Handled = true;
            return;
        }
        if (sc.Matches(ShortcutAction.CopyEbookText, e) && _vm.IsEpubActive)
        {
            if (GetActiveEpubReaderView() is { } ev)
                _vm.FireAndForget(ev.TryCopySelectedTextAsync(), "CopyEbookText");
            e.Handled = true;
            return;
        }
        if (sc.Matches(ShortcutAction.SearchEbook, e) && _vm.IsEpubActive && _vm.ActiveTab?.EpubReader is { } epubSearch)
        {
            epubSearch.OpenSearchCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (sc.Matches(ShortcutAction.ToggleBookmark, e))
        {
            if (_vm.IsEpubActive && _vm.ActiveTab?.EpubReader is { } epubBm)
            {
                epubBm.ToggleBookmarkCurrentPageCommand.Execute(null);
                e.Handled = true;
                return;
            }
            if (_vm.IsReaderActive && _vm.ActiveTab?.Reader is { } comicBm)
            {
                comicBm.ToggleBookmarkCurrentPageCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }
        if (!_vm.IsDocumentReaderActive &&
            (_vm.IsExplorerActive || !_vm.IsAnyReaderActive) &&
            (sc.Matches(ShortcutAction.CardScaleUp, e) || sc.Matches(ShortcutAction.CardScaleDown, e)))
        {
            if (_vm.IsExplorerActive)
                _vm.ActiveExplorer.StepCardScale(sc.Matches(ShortcutAction.CardScaleUp, e) ? 1 : -1);
            else
                _vm.Library.StepCardScale(sc.Matches(ShortcutAction.CardScaleUp, e) ? 1 : -1);
            e.Handled = true;
            return;
        }

        var reader = _vm.ActiveTab?.Reader;
        var epub = _vm.ActiveTab?.EpubReader;

        if (sc.Matches(ShortcutAction.ToggleFullscreen, e))
        {
            ToggleFullscreen();
            e.Handled = true;
        }
        else if (sc.Matches(ShortcutAction.ToggleHelp, e))
        {
            if (_vm.HelpVm.IsOpen) _vm.HelpVm.Close();
            else _vm.HelpVm.OpenTab(_vm.IsDocumentReaderActive ? 0 : 4);
            e.Handled = true;
        }
        else if (sc.Matches(ShortcutAction.ToggleSettings, e) &&
                 (!_vm.IsExplorerActive || _vm.SettingsVm.IsOpen || _vm.HelpVm.IsOpen || e.KeyModifiers != KeyModifiers.None))
        {
            _vm.SettingsVm.Toggle();
            e.Handled = true;
        }
        else if (sc.Matches(ShortcutAction.OpenExplorer, e) && !_vm.IsExplorerActive)
        {
            _vm.OpenExplorerTab();
            e.Handled = true;
        }
        else if (sc.Matches(ShortcutAction.ExplorerRefresh, e) && _vm.IsExplorerActive)
        {
            _vm.ActiveExplorer.RefreshCommand.Execute(null);
            e.Handled = true;
        }

        if (!e.Handled && _vm.IsExplorerActive &&
            !_vm.SettingsVm.IsOpen && !_vm.HelpVm.IsOpen &&
            this.FindDescendantOfType<ExplorerView>() is { } explorerView &&
            explorerView.HandleExplorerKeyDown(e, sc))
        {
            return;
        }

        if (!e.Handled && !_vm.IsAnyReaderActive && !_vm.IsExplorerActive &&
            !_vm.SettingsVm.IsOpen && !_vm.HelpVm.IsOpen &&
            this.FindDescendantOfType<LibraryView>() is { } libraryView &&
            libraryView.HandleLibraryKeyDown(e))
        {
            e.Handled = true;
            return;
        }

        if (e.Handled) return;

        if (e.Key == Key.Escape)
        {
            if (this.FindDescendantOfType<ReaderView>() is { } rv && rv.TryCancelProgressScrub())
            {
            }
            else if (reader is not null && reader.IsOcrSelectionActive)
            {
                reader.CancelOcrSelection();
            }
            else if (reader is not null && reader.MagnifierActive)
            {
                reader.MagnifierActive = false;
            }
            else if (_vm.HelpVm.IsOpen) _vm.HelpVm.Close();
            else if (_vm.SettingsVm.IsOpen) _vm.SettingsVm.Close();
            else if (reader is not null && reader.IsMetadataOpen) reader.CloseMetadata();
            else if (reader is not null && reader.IsGuidedViewOptionsOpen) reader.IsGuidedViewOptionsOpen = false;
            else if (reader is not null && reader.IsEffectsOpen) reader.CloseEffects();
            else if (reader is not null && reader.ThumbsVisible) reader.ToggleThumbs();
            else if (_vm.IsEpubActive && GetActiveEpubReaderView()?.TryCloseTransientOverlay() == true) { }
            else if (_vm.IsFullscreen) ToggleFullscreen();
            else if (_vm.IsReaderActive) _vm.ReturnActiveTabToLibrary();
            e.Handled = true;
            return;
        }

        // Atajos con modificadores primero para evitar que coincidan con teclas simples
        if (sc.Matches(ShortcutAction.SelectAll, e) && _vm.IsExplorerActive)
        {
            _vm.ActiveExplorer.SelectAllFiles();
            e.Handled = true;
            return;
        }
        if (sc.Matches(ShortcutAction.ExplorerUp, e) && _vm.IsExplorerActive)
        {
            _vm.ActiveExplorer.GoUpCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (sc.Matches(ShortcutAction.ExplorerForward, e) && _vm.IsExplorerActive)
        {
            _vm.ActiveExplorer.GoForwardCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (sc.Matches(ShortcutAction.ExplorerBack, e) && _vm.IsExplorerActive)
        {
            _vm.ActiveExplorer.GoBackCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Left && e.KeyModifiers == KeyModifiers.Alt && _vm.IsEpubActive && epub is { CanJumpBack: true })
        {
            epub.JumpBackCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (sc.Matches(ShortcutAction.RotatePage, e) && reader is not null)
        {
            reader.RotatePage90();
            e.Handled = true;
            return;
        }

        // Resto de atajos configurables
        if (sc.Matches(ShortcutAction.ToggleBars, e) && _vm.IsDocumentReaderActive && !_vm.IsFullscreen)
        {
            if (reader is not null) reader.ToggleBarsVisibility();
            else if (epub is not null) epub.ToggleBarsVisibility();
            e.Handled = true;
        }
        else if (sc.Matches(ShortcutAction.ScrollDown, e) || sc.Matches(ShortcutAction.ScrollUp, e))
        {
            bool isDown = sc.Matches(ShortcutAction.ScrollDown, e);
            if (reader is { IsWebtoonMode: true })
            {
                this.FindDescendantOfType<ReaderView>()?.SmoothScrollWebtoonBy(isDown ? 180.0 : -180.0);
                e.Handled = true;
            }
            else if (reader is not null)
            {
                var canvas = this.FindDescendantOfType<ComicCanvasControl>();
                if (canvas is not null)
                {
                    canvas.NudgePan(0, isDown ? -30.0 : 30.0);
                    e.Handled = true;
                }
            }
        }
        else if (e.Key == Key.PageDown && e.KeyModifiers == KeyModifiers.None && reader is { IsWebtoonMode: true })
        {
            this.FindDescendantOfType<ReaderView>()?.SmoothScrollWebtoonByFraction(1);
            e.Handled = true;
        }
        else if (e.Key == Key.PageUp && e.KeyModifiers == KeyModifiers.None && reader is { IsWebtoonMode: true })
        {
            this.FindDescendantOfType<ReaderView>()?.SmoothScrollWebtoonByFraction(-1);
            e.Handled = true;
        }
        else if (sc.Matches(ShortcutAction.NextPage, e))
        {
            if (reader is not null)
            {
                if (reader.MangaMode) reader.PrevPage();
                else reader.NextPage();
                e.Handled = true;
            }
            else if (epub is not null)
            {
                epub.NextStep();
                e.Handled = true;
            }
        }
        else if (sc.Matches(ShortcutAction.PrevPage, e))
        {
            if (reader is not null)
            {
                if (reader.MangaMode) reader.NextPage();
                else reader.PrevPage();
                e.Handled = true;
            }
            else if (epub is not null)
            {
                epub.PrevStep();
                e.Handled = true;
            }
        }
        else if (sc.Matches(ShortcutAction.FirstPage, e))
        {
            if (reader is { IsWebtoonMode: true })
            {
                reader.FirstPage();
                this.FindDescendantOfType<ReaderView>()?.ScrollWebtoonToEdge(toEnd: false);
                e.Handled = true;
            }
            else if (reader is not null) { reader.FirstPage(); e.Handled = true; }
            else if (epub is not null) { epub.FirstChapter(); e.Handled = true; }
        }
        else if (sc.Matches(ShortcutAction.LastPage, e))
        {
            if (reader is { IsWebtoonMode: true })
            {
                reader.LastPage();
                this.FindDescendantOfType<ReaderView>()?.ScrollWebtoonToEdge(toEnd: true);
                e.Handled = true;
            }
            else if (reader is not null) { reader.LastPage(); e.Handled = true; }
            else if (epub is not null) { epub.LastChapter(); e.Handled = true; }
        }
        else if (sc.Matches(ShortcutAction.ToggleThumbsOrToc, e))
        {
            if (_vm.IsExplorerActive) { _vm.ActiveExplorer.ToggleSidebarCommand.Execute(null); e.Handled = true; }
            else if (reader is not null) { reader.ToggleThumbs(); e.Handled = true; }
            else if (epub is not null) { epub.ToggleToc(); e.Handled = true; }
        }
        else if (sc.Matches(ShortcutAction.MangaMode, e) && reader is not null)
        {
            reader.ToggleManga();
            e.Handled = true;
        }
        else if (sc.Matches(ShortcutAction.CycleViewMode, e) && reader is not null)
        {
            reader.CycleViewMode();
            e.Handled = true;
        }
        else if (sc.Matches(ShortcutAction.CycleFitMode, e) && reader is not null)
        {
            reader.CycleFitMode();
            e.Handled = true;
        }
        else if (sc.Matches(ShortcutAction.WebtoonMode, e) && reader is not null)
        {
            reader.SetViewModeCommand.Execute("Webtoon");
            reader.ShowHud(_vm.Loc["hud.viewWebtoon"]);
            e.Handled = true;
        }
        else if (sc.Matches(ShortcutAction.ToggleAutoLevels, e) && reader is not null)
        {
            reader.ToggleAutoLevels();
            e.Handled = true;
        }
        else if (sc.Matches(ShortcutAction.ToggleEffectsOrOptions, e))
        {
            if (reader is not null) { reader.ToggleEffects(); e.Handled = true; }
            else if (epub is not null) { epub.ToggleOptions(); e.Handled = true; }
        }
        else if (sc.Matches(ShortcutAction.ToggleEbookJustify, e) && epub is not null)
        {
            epub.ToggleJustify();
            e.Handled = true;
        }
        else if (sc.Matches(ShortcutAction.RotateComic, e) && reader is not null)
        {
            reader.Rotate90();
            e.Handled = true;
        }
        else if (sc.Matches(ShortcutAction.ToggleMetadata, e) && reader is not null)
        {
            reader.ToggleMetadata();
            e.Handled = true;
        }
        else if (sc.Matches(ShortcutAction.PreviewOriginal, e) && reader is not null)
        {
            reader.SetPreviewOriginal(true);
            e.Handled = true;
        }
        else if (sc.Matches(ShortcutAction.ZoomIn, e))
        {
            if (reader is not null) { reader.ZoomIn(); e.Handled = true; }
            else if (epub is not null) { epub.IncreaseFont(); e.Handled = true; }
        }
        else if (sc.Matches(ShortcutAction.ZoomOut, e))
        {
            if (reader is not null) { reader.ZoomOut(); e.Handled = true; }
            else if (epub is not null) { epub.DecreaseFont(); e.Handled = true; }
        }
        else if (sc.Matches(ShortcutAction.ZoomReset, e) && reader is not null)
        {
            reader.ResetZoom();
            e.Handled = true;
        }
        else if (sc.Matches(ShortcutAction.Magnifier, e) && reader is not null && !reader.MagnifierActive)
        {
            reader.MagnifierActive = true;
            e.Handled = true;
        }
        else if (sc.Matches(ShortcutAction.ToggleOcr, e) && reader is not null)
        {
            reader.ToggleOcrSelection();
            e.Handled = true;
        }
        else if (sc.Matches(ShortcutAction.ToggleGuidedView, e) && reader is not null)
        {
            reader.ToggleGuidedView();
            e.Handled = true;
        }
    }

    private void BatchProgressHeader_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _isDraggingBatchProgress = true;
        _batchDragStartPointer = e.GetPosition(this);
        _batchDragStartOffset = new Point(_batchProgressTransform.X, _batchProgressTransform.Y);
        e.Pointer.Capture(sender as IInputElement);
        e.Handled = true;
    }

    private void BatchProgressHeader_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDraggingBatchProgress) return;
        var pos = e.GetPosition(this);
        SetClampedBatchProgressPosition(
            _batchDragStartOffset.X + (pos.X - _batchDragStartPointer.X),
            _batchDragStartOffset.Y + (pos.Y - _batchDragStartPointer.Y));
    }

    private void BatchProgressHeader_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDraggingBatchProgress) return;
        _isDraggingBatchProgress = false;
        e.Pointer.Capture(null);
    }

    private void BatchProgressHeader_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _isDraggingBatchProgress = false;
    }

    private void BatchProgressResize_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        string mode = (sender as Control)?.Tag as string ?? "H";
        _batchResizeHoriz = mode.Contains('H');
        _batchResizeVert = mode.Contains('V');
        _isResizingBatchProgress = true;
        _batchResizeStartPos = e.GetPosition(this);
        _batchResizeStartWidth = BatchProgressPanel.Bounds.Width > 0 ? BatchProgressPanel.Bounds.Width : 460;
        _batchResizeStartHeight = BatchProgressPanel.Bounds.Height > 0 ? BatchProgressPanel.Bounds.Height : 320;
        e.Pointer.Capture(sender as IInputElement);
        e.Handled = true;
    }

    private void BatchProgressResize_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isResizingBatchProgress) return;
        var pos = e.GetPosition(this);
        if (_batchResizeHoriz)
        {
            double deltaX = pos.X - _batchResizeStartPos.X;
            double rootW = Bounds.Width > 0 ? Bounds.Width : 900;
            double maxW = Math.Max(430, rootW - _batchProgressTransform.X - 12);
            BatchProgressPanel.Width = Math.Clamp(_batchResizeStartWidth + deltaX, 430, maxW);
        }
        if (_batchResizeVert)
        {
            double deltaY = pos.Y - _batchResizeStartPos.Y;
            double rootH = Bounds.Height > 0 ? Bounds.Height : 600;
            double maxH = Math.Max(300, rootH - _batchProgressTransform.Y - 12);
            BatchProgressPanel.Height = Math.Clamp(_batchResizeStartHeight + deltaY, 300, maxH);
        }
    }

    private void BatchProgressResize_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isResizingBatchProgress) return;
        _isResizingBatchProgress = false;
        e.Pointer.Capture(null);
    }

    private void BatchProgressResize_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _isResizingBatchProgress = false;
    }

    private void SetClampedBatchProgressPosition(double x, double y)
    {
        const double margin = 12;
        double rootW = Bounds.Width > 0 ? Bounds.Width : 900;
        double rootH = Bounds.Height > 0 ? Bounds.Height : 600;
        double panelW = BatchProgressPanel.Bounds.Width > 0 ? BatchProgressPanel.Bounds.Width : 430;
        double panelH = BatchProgressPanel.Bounds.Height > 0 ? BatchProgressPanel.Bounds.Height : 200;

        _batchProgressTransform.X = Math.Clamp(x, margin, Math.Max(margin, rootW - panelW - margin));
        _batchProgressTransform.Y = Math.Clamp(y, margin, Math.Max(margin, rootH - panelH - margin));
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (_vm.ActiveTab?.Reader is { } reader)
        {
            if (_vm.Shortcuts.Matches(ShortcutAction.Magnifier, e))
                reader.MagnifierActive = false;
            else if (_vm.Shortcuts.Matches(ShortcutAction.PreviewOriginal, e))
                reader.SetPreviewOriginal(false);
        }
    }
}
