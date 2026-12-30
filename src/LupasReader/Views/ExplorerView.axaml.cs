using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.ViewModels;

namespace LupasReader.Views;

public partial class ExplorerView : UserControl
{
    private ExplorerViewModel? _vm;
    private bool _applyingDetailColLayout;

    public ExplorerView()
    {
        InitializeComponent();
        AddHandler(PointerWheelChangedEvent, OnExplorerPointerWheelChanged, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnExplorerPointerPressed, RoutingStrategies.Tunnel);
        SidebarSplitter.DragCompleted += (_, _) =>
        {
            if (_vm is null || !_vm.IsSidebarOpen) return;
            double w = ContentSplitGrid.ColumnDefinitions[0].ActualWidth;
            if (w >= 260)
                _vm.SidebarWidth = w;
        };
        ContentSplitGrid.SizeChanged += (_, _) =>
        {
            if (_vm is { IsSidebarOpen: true })
            {
                ContentSplitGrid.ColumnDefinitions[0].MaxWidth = ContentSplitGrid.Bounds.Width > 0
                    ? Math.Max(260, ContentSplitGrid.Bounds.Width - 260)
                    : double.PositiveInfinity;
            }
        };
        SidebarSplitGrid.SizeChanged += (_, _) => UpdateBookmarksRowMaxHeight();
        BookmarksSplitter.DragCompleted += (_, _) =>
        {
            if (_vm is null || !_vm.IsBookmarksPanelOpen) return;
            var row0 = SidebarSplitGrid.RowDefinitions[0];
            double h = row0.ActualHeight;
            if (double.IsFinite(row0.MaxHeight))
                h = Math.Min(h, row0.MaxHeight);
            if (h >= 110)
                _vm.BookmarksHeight = h;
        };

        DetailScroll.ScrollChanged += (_, _) =>
        {
            DetailHeaderScroll.Offset = new Vector(DetailScroll.Offset.X, 0);
        };

        ColHeaderImage.SizeChanged += (_, e) =>
        {
            if (!_applyingDetailColLayout && _vm is not null && _vm.IsDetailView && e.NewSize.Width >= 44)
                _vm.DetailColImageWidth = Math.Round(e.NewSize.Width);
        };
        ColHeaderName.SizeChanged += (_, e) =>
        {
            if (!_applyingDetailColLayout && _vm is not null && _vm.IsDetailView && e.NewSize.Width >= 140)
                _vm.DetailColNameWidth = Math.Round(e.NewSize.Width);
        };
        ColHeaderSize.SizeChanged += (_, e) =>
        {
            if (!_applyingDetailColLayout && _vm is not null && _vm.IsDetailView && e.NewSize.Width >= 70)
                _vm.DetailColSizeWidth = Math.Round(e.NewSize.Width);
        };
        ColHeaderDate.SizeChanged += (_, e) =>
        {
            if (!_applyingDetailColLayout && _vm is not null && _vm.IsDetailView && e.NewSize.Width >= 100)
                _vm.DetailColDateWidth = Math.Round(e.NewSize.Width);
        };

        ColSplitterImage.DragCompleted += (_, _) => _vm?.SaveDetailColumnWidths();
        ColSplitterName.DragCompleted += (_, _) => _vm?.SaveDetailColumnWidths();
        ColSplitterSize.DragCompleted += (_, _) => _vm?.SaveDetailColumnWidths();
        ColSplitterDate.DragCompleted += (_, _) => _vm?.SaveDetailColumnWidths();
    }

    private bool _gridRefreshPending;
    private bool _resetScrollPending;
    private bool _syncingDriveCombo;
    private bool _vmSubscribed;
    private bool _isAttached;

    private void SubscribeVmEvents()
    {
        if (_vm is null || _vmSubscribed || !_isAttached) return;
        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.DisplayItemsRebuilt += OnDisplayItemsRebuilt;
        _vmSubscribed = true;
    }

    private void UnsubscribeVmEvents()
    {
        if (_vm is null || !_vmSubscribed) return;
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.DisplayItemsRebuilt -= OnDisplayItemsRebuilt;
        _vmSubscribed = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;
        SubscribeVmEvents();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttached = false;
        UnsubscribeVmEvents();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        UnsubscribeVmEvents();

        _syncingDriveCombo = true;
        try
        {
            base.OnDataContextChanged(e);
            _vm = DataContext as ExplorerViewModel;
            DriveComboBox.SelectedItem = _vm?.SelectedDrive;
        }
        finally
        {
            _syncingDriveCombo = false;
        }

        SubscribeVmEvents();

        ApplySidebarLayout();
        ApplyBookmarksRowLayout();
        ApplyDetailColumnLayout();
        RefreshExplorerGridLayout();
    }

    private void DriveComboBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingDriveCombo || _vm is null) return;
        if (DriveComboBox.SelectedItem is not string drive || string.IsNullOrWhiteSpace(drive)) return;
        if (string.Equals(drive, _vm.SelectedDrive, StringComparison.OrdinalIgnoreCase)) return;

        _vm.SwitchDrive(drive);

        if (!string.Equals(DriveComboBox.SelectedItem as string, _vm.SelectedDrive, StringComparison.OrdinalIgnoreCase))
        {
            _syncingDriveCombo = true;
            try
            {
                DriveComboBox.SelectedItem = _vm.SelectedDrive;
            }
            finally
            {
                _syncingDriveCombo = false;
            }
        }
    }

    private void OnDisplayItemsRebuilt()
        => ScheduleExplorerGridRefresh(resetScroll: false);

    private void ScheduleExplorerGridRefresh(bool resetScroll)
    {
        if (resetScroll)
        {
            _resetScrollPending = true;
            FilesScroll.Offset = Vector.Zero;
            DetailScroll.Offset = Vector.Zero;
        }

        if (_gridRefreshPending) return;
        _gridRefreshPending = true;

        Dispatcher.UIThread.Post(() =>
        {
            _gridRefreshPending = false;
            bool doReset = _resetScrollPending;
            _resetScrollPending = false;
            if (_vm is null) return;

            if (doReset)
            {
                FilesScroll.Offset = Vector.Zero;
                DetailScroll.Offset = Vector.Zero;
            }
            RefreshExplorerGridLayout();

            if (doReset)
            {
                // Segunda pasada tras actualizar EffectiveViewport a Y=0 (cuando se viene de un scroll profundo)
                Dispatcher.UIThread.Post(() =>
                {
                    if (_vm is null) return;
                    FilesScroll.Offset = Vector.Zero;
                    DetailScroll.Offset = Vector.Zero;
                    RefreshExplorerGridLayout();
                }, DispatcherPriority.Background);
            }
        }, DispatcherPriority.Loaded);
    }

    private void RefreshExplorerGridLayout()
    {
        if (_vm is null) return;
        double estCardHeight = _vm.CoverHeight + (_vm.ShowFileSize ? 58.0 : 42.0);
        if (FilesItemsControl.Layout is UniformGridLayout grid)
        {
            grid.Orientation = Orientation.Horizontal;
            grid.MinColumnSpacing = 16;
            grid.MinRowSpacing = 16;
            grid.MinItemWidth = _vm.CardWidth;
            grid.MinItemHeight = estCardHeight;
            grid.ItemsStretch = UniformGridLayoutItemsStretch.None;
            grid.ItemsJustification = UniformGridLayoutItemsJustification.Start;
        }
        else
        {
            FilesItemsControl.Layout = new UniformGridLayout
            {
                Orientation = Orientation.Horizontal,
                MinColumnSpacing = 16,
                MinRowSpacing = 16,
                MinItemWidth = _vm.CardWidth,
                MinItemHeight = estCardHeight,
                ItemsStretch = UniformGridLayoutItemsStretch.None,
                ItemsJustification = UniformGridLayoutItemsJustification.Start
            };
        }
        FilesItemsControl.InvalidateMeasure();
        FilesItemsControl.InvalidateArrange();
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ExplorerViewModel.CurrentPath))
        {
            ScheduleExplorerGridRefresh(resetScroll: true);
            return;
        }
        if (e.PropertyName is nameof(ExplorerViewModel.CardWidth) or nameof(ExplorerViewModel.CoverHeight) or nameof(ExplorerViewModel.ShowFileSize))
        {
            ScheduleExplorerGridRefresh(resetScroll: false);
            return;
        }
        if (e.PropertyName == nameof(ExplorerViewModel.IsEditingPath))
        {
            if (_vm is { IsEditingPath: true })
            {
                Dispatcher.UIThread.Post(() =>
                {
                    PathEditBox.Focus();
                    PathEditBox.SelectAll();
                }, DispatcherPriority.Input);
            }
            else
            {
                Dispatcher.UIThread.Post(() => { if (IsEffectivelyVisible) Focus(); }, DispatcherPriority.Input);
            }
        }
        else if (e.PropertyName == nameof(ExplorerViewModel.IsBookmarkDialogOpen))
        {
            if (_vm is { IsBookmarkDialogOpen: true })
            {
                Dispatcher.UIThread.Post(() =>
                {
                    BookmarkCommentBox.Focus();
                    BookmarkCommentBox.SelectAll();
                }, DispatcherPriority.Input);
            }
            else
            {
                Dispatcher.UIThread.Post(() => { if (IsEffectivelyVisible) Focus(); }, DispatcherPriority.Input);
            }
        }
        else if (e.PropertyName == nameof(ExplorerViewModel.IsNewCollectionDialogOpen))
        {
            if (_vm is { IsNewCollectionDialogOpen: true })
            {
                Dispatcher.UIThread.Post(() =>
                {
                    NewCollectionNameBox.Focus();
                    NewCollectionNameBox.SelectAll();
                }, DispatcherPriority.Input);
            }
            else
            {
                Dispatcher.UIThread.Post(() => { if (IsEffectivelyVisible) Focus(); }, DispatcherPriority.Input);
            }
        }
        else if ((e.PropertyName == nameof(ExplorerViewModel.IsMissingBookmarkDialogOpen) && _vm is { IsMissingBookmarkDialogOpen: false }) ||
                 (e.PropertyName == nameof(ExplorerViewModel.IsPropertiesDialogOpen) && _vm is { IsPropertiesDialogOpen: false }) ||
                 (e.PropertyName == nameof(ExplorerViewModel.IsCollectionExistsDialogOpen) && _vm is { IsCollectionExistsDialogOpen: false }))
        {
            Dispatcher.UIThread.Post(() => { if (IsEffectivelyVisible) Focus(); }, DispatcherPriority.Input);
        }
        else if (e.PropertyName == nameof(ExplorerViewModel.IsSidebarOpen))
        {
            ApplySidebarLayout();
            if (_vm is { IsSidebarOpen: false })
                Dispatcher.UIThread.Post(() => { if (IsEffectivelyVisible) Focus(); }, DispatcherPriority.Input);
        }
        else if (e.PropertyName == nameof(ExplorerViewModel.IsBookmarksPanelOpen))
        {
            ApplyBookmarksRowLayout();
            if (_vm is { IsBookmarksPanelOpen: false })
                Dispatcher.UIThread.Post(() => { if (IsEffectivelyVisible) Focus(); }, DispatcherPriority.Input);
        }
        else if ((e.PropertyName == nameof(ExplorerViewModel.IsDetailView) ||
                  e.PropertyName == nameof(ExplorerViewModel.DetailScaleIndex)) &&
                 _vm is { IsDetailView: true })
        {
            ApplyDetailColumnLayout();
        }
    }

    private void ApplySidebarLayout()
    {
        var col = ContentSplitGrid.ColumnDefinitions[0];
        if (_vm is { IsSidebarOpen: true })
        {
            col.MinWidth = 260;
            col.Width = new GridLength(Math.Max(260, _vm.SidebarWidth), GridUnitType.Pixel);
        }
        else
        {
            col.MinWidth = 0;
            col.Width = new GridLength(0, GridUnitType.Pixel);
        }
    }

    private void UpdateBookmarksRowMaxHeight()
    {
        var row0 = SidebarSplitGrid.RowDefinitions[0];
        var row2 = SidebarSplitGrid.RowDefinitions[2];
        row2.MinHeight = 110;

        if (_vm is { IsBookmarksPanelOpen: true })
        {
            double maxH = SidebarSplitGrid.Bounds.Height > 0
                ? Math.Max(110, SidebarSplitGrid.Bounds.Height - 6 - 110)
                : double.PositiveInfinity;
            row0.MaxHeight = maxH;
            if (double.IsFinite(maxH) && row0.Height.IsAbsolute && row0.Height.Value > maxH)
                row0.Height = new GridLength(maxH, GridUnitType.Pixel);
        }
        else
        {
            row0.MaxHeight = double.PositiveInfinity;
        }
    }

    private void ApplyBookmarksRowLayout()
    {
        var row0 = SidebarSplitGrid.RowDefinitions[0];
        var row2 = SidebarSplitGrid.RowDefinitions[2];
        row2.MinHeight = 110;

        if (_vm is { IsBookmarksPanelOpen: true })
        {
            row0.MinHeight = 110;
            UpdateBookmarksRowMaxHeight();
            double clamped = Math.Max(110, _vm.BookmarksHeight);
            if (double.IsFinite(row0.MaxHeight))
                clamped = Math.Min(clamped, row0.MaxHeight);
            row0.Height = new GridLength(clamped, GridUnitType.Pixel);
        }
        else
        {
            row0.MinHeight = 0;
            row0.MaxHeight = double.PositiveInfinity;
            row0.Height = new GridLength(0, GridUnitType.Pixel);
        }
    }

    private int _detailColLayoutGen;

    private void ApplyDetailColumnLayout()
    {
        if (_vm is null) return;
        int gen = ++_detailColLayoutGen;
        _applyingDetailColLayout = true;
        double minImg = Math.Max(44, _vm.DetailThumbSize + 16);
        ColHeaderImage.MinWidth = minImg;
        DetailHeaderGrid.ColumnDefinitions[0].MinWidth = minImg;
        DetailHeaderGrid.ColumnDefinitions[0].Width = new GridLength(Math.Max(minImg, _vm.EffectiveDetailColImageWidth), GridUnitType.Pixel);
        DetailHeaderGrid.ColumnDefinitions[2].Width = new GridLength(Math.Max(140, _vm.DetailColNameWidth), GridUnitType.Pixel);
        DetailHeaderGrid.ColumnDefinitions[4].Width = new GridLength(Math.Max(70, _vm.DetailColSizeWidth), GridUnitType.Pixel);
        DetailHeaderGrid.ColumnDefinitions[6].Width = new GridLength(Math.Max(100, _vm.DetailColDateWidth), GridUnitType.Pixel);

        Dispatcher.UIThread.Post(() =>
        {
            if (gen == _detailColLayoutGen)
                _applyingDetailColLayout = false;
        }, DispatcherPriority.Loaded);
    }

    private void OnExplorerPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null) return;
        var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        if (kind == PointerUpdateKind.XButton1Pressed)
        {
            _vm.GoBackCommand.Execute(null);
            e.Handled = true;
        }
        else if (kind == PointerUpdateKind.XButton2Pressed)
        {
            _vm.GoForwardCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnExplorerPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_vm is null) return;
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;

        if (e.Delta.Y > 0) _vm.StepCardScale(1);
        else if (e.Delta.Y < 0) _vm.StepCardScale(-1);
        e.Handled = true;
    }

    private void FolderItem_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Control { DataContext: ExplorerFolderItemViewModel folder })
            _vm.SelectFolder(folder);
    }

    private void FolderItem_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Control { DataContext: ExplorerFolderItemViewModel folder })
        {
            _vm.NavigateTo(folder.FullPath);
            e.Handled = true;
        }
    }

    private void FolderItem_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Control { DataContext: ExplorerFolderItemViewModel folder } ctrl)
        {
            if (folder.IsParentEntry)
            {
                e.Handled = true;
                return;
            }
            _vm.SelectFolder(folder);
            BuildFolderContextMenu(_vm, folder).Open(ctrl);
            e.Handled = true;
        }
    }

    private static ContextMenu BuildFolderContextMenu(ExplorerViewModel vm, ExplorerFolderItemViewModel folder)
    {
        var loc = vm.Loc;
        var items = new List<object>();

        var openItem = new MenuItem { Header = loc["explorer.ctxOpen"] };
        openItem.Click += (_, _) => vm.OpenFolderCommand.Execute(folder);
        items.Add(openItem);

        items.Add(new Separator());

        var bookmarkItem = new MenuItem { Header = loc["explorer.ctxBookmarkFolder"] };
        bookmarkItem.Click += (_, _) => vm.BookmarkFolderCommand.Execute(folder);
        items.Add(bookmarkItem);

        items.Add(new Separator());

        var addToLibraryItem = new MenuItem { Header = loc["explorer.ctxAddToLibrary"] };
        addToLibraryItem.Click += (_, _) => RunExplorerAsync(vm.AddFolderToLibraryAsCollectionAsync(folder));
        items.Add(addToLibraryItem);

        items.Add(new MenuItem
        {
            Header = loc["explorer.ctxAddFolderToCollection"],
            ItemsSource = BuildCollectionSubItems(vm, cid =>
            {
                if (cid is null) vm.BeginAddFolderToNewCollection(folder);
                else RunExplorerAsync(vm.AddFolderToCollectionAsync(folder, cid.Value));
            })
        });

        var batchItem = new MenuItem
        {
            Header = loc["explorer.ctxBatchExport"],
            IsEnabled = !vm.IsBatchExportBusy
        };
        batchItem.Click += (_, _) => vm.SendFolderToBatchExportCommand.Execute(folder);
        items.Add(batchItem);

        items.Add(new Separator());

        var showOsItem = new MenuItem { Header = loc["library.showInFolder"] };
        showOsItem.Click += (_, _) => vm.ShowFolderInOsCommand.Execute(folder);
        items.Add(showOsItem);

        var copyPathItem = new MenuItem { Header = loc["explorer.ctxCopyPath"] };
        copyPathItem.Click += (_, _) => vm.CopyFolderPathCommand.Execute(folder);
        items.Add(copyPathItem);

        return new ContextMenu { ItemsSource = items };
    }

    private void SidebarFolderContextMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (sender is ContextMenu { DataContext: ExplorerFolderItemViewModel { IsParentEntry: true } })
            e.Cancel = true;
    }

    private void FileItem_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Control { DataContext: ExplorerFileItemViewModel file } ctrl)
        {
            if (!file.IsSelected)
                _vm.SelectFile(file, ctrl: false, shift: false, isRightClick: true);
            BuildFileContextMenu(_vm).Open(ctrl);
            e.Handled = true;
        }
    }

    private static ContextMenu BuildFileContextMenu(ExplorerViewModel vm)
    {
        var loc = vm.Loc;
        var items = new List<object>();

        var openItem = new MenuItem { Header = loc["explorer.ctxOpen"] };
        openItem.Click += (_, _) => vm.OpenSelectedFilesCommand.Execute(null);
        items.Add(openItem);

        var addToLibraryItem = new MenuItem { Header = loc["explorer.ctxAddToLibrary"] };
        addToLibraryItem.Click += (_, _) => vm.AddSelectedToLibraryCommand.Execute(null);
        items.Add(addToLibraryItem);

        items.Add(new MenuItem
        {
            Header = loc["explorer.ctxAddFolderToCollection"],
            ItemsSource = BuildCollectionSubItems(vm, cid =>
            {
                if (cid is null) vm.BeginAddSelectedFilesToNewCollection();
                else RunExplorerAsync(vm.AddSelectedToLibraryInCollectionAsync(cid.Value));
            })
        });

        var batchItem = new MenuItem
        {
            Header = loc["explorer.ctxBatchExport"],
            IsEnabled = !vm.IsBatchExportBusy
        };
        batchItem.Click += (_, _) => vm.SendSelectedToBatchExportCommand.Execute(null);
        items.Add(batchItem);

        items.Add(new Separator());

        var showOsItem = new MenuItem { Header = loc["library.showInFolder"] };
        showOsItem.Click += (_, _) => vm.ShowSelectedInFolderCommand.Execute(null);
        items.Add(showOsItem);

        var copyPathItem = new MenuItem { Header = loc["explorer.ctxCopyPath"] };
        copyPathItem.Click += (_, _) => vm.CopySelectedPathsCommand.Execute(null);
        items.Add(copyPathItem);

        items.Add(new Separator());

        var propsItem = new MenuItem { Header = loc["explorer.ctxProperties"] };
        propsItem.Click += (_, _) => vm.ShowSelectedPropertiesCommand.Execute(null);
        items.Add(propsItem);

        return new ContextMenu { ItemsSource = items };
    }

    private static async void RunExplorerAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch
        {
            // Errors are already logged and surfaced by ExplorerViewModel.
        }
    }

    private static List<object> BuildCollectionSubItems(ExplorerViewModel vm, Action<long?> onPickCollection)
    {
        var subItems = new List<object>();
        var newColItem = new MenuItem { Header = vm.Loc["library.newCollectionMenu"] };
        newColItem.Click += (_, _) => onPickCollection(null);
        subItems.Add(newColItem);

        var collections = vm.GetLibraryCollections();
        if (collections.Count > 0)
        {
            subItems.Add(new Separator());
            foreach (var opt in LibraryViewModel.BuildHierarchicalCollections(collections))
            {
                long cid = opt.Collection.Id;
                var mi = new MenuItem { Header = opt.DisplayLabel };
                mi.Click += (_, _) => onPickCollection(cid);
                subItems.Add(mi);
            }
        }
        return subItems;
    }

    private void NewCollectionNameBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        if (e.Key == Key.Enter)
        {
            _vm.ConfirmNewCollectionDialogCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm.CancelNewCollectionDialogCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void FileCard_ViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Control { DataContext: ExplorerFileItemViewModel file } && e.EffectiveViewport.Height > 0)
            _vm.PrioritizeFileCover(file);
    }

    private void FolderCard_ViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Control { DataContext: ExplorerFolderItemViewModel folder } && e.EffectiveViewport.Height > 0)
            _vm.PrioritizeFolderPreview(folder);
    }

    private void FileCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Control { DataContext: ExplorerFileItemViewModel file })
        {
            var pt = e.GetCurrentPoint(this);
            bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            bool isRight = pt.Properties.IsRightButtonPressed;
            _vm.SelectFile(file, ctrl, shift, isRight);
        }
    }

    private void FileCard_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Control { DataContext: ExplorerFileItemViewModel file })
        {
            _vm.OpenFile(file);
            e.Handled = true;
        }
    }

    private void Breadcrumb_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Button { DataContext: ExplorerBreadcrumbItem crumb })
            _vm.NavigateTo(crumb.FullPath);
    }

    private void BreadcrumbsArea_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null) return;
        if (e.ClickCount >= 2 || e.Source is ScrollViewer)
            _vm.BeginEditPathCommand.Execute(null);
    }

    private void PathEditBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        if (e.Key == Key.Enter)
        {
            _vm.CommitEditablePathCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm.CancelEditablePathCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void BookmarkCommentBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        if (e.Key == Key.Enter)
        {
            _vm.SaveBookmarkDialogCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm.CancelBookmarkDialogCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void QuickAccess_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Button { DataContext: ExplorerQuickAccessItem item })
            _vm.NavigateTo(item.FolderPath);
    }

    private void BookmarkItem_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null) return;
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
            sender is Control { DataContext: ExplorerBookmarkItemViewModel bm })
        {
            _vm.OpenBookmark(bm);
        }
    }

    private void PropertiesBody_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _vm is { IsPropertiesDialogOpen: true })
        {
            _vm.ClosePropertiesDialogCommand.Execute(null);
            e.Handled = true;
        }
    }

    public bool HandleExplorerKeyDown(KeyEventArgs e, ShortcutService? shortcuts = null)
    {
        if (_vm is null) return false;
        bool isTextBoxTarget = e.Source is TextBox ||
                               TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox;

        if (_vm.IsNewCollectionDialogOpen)
        {
            if (e.Key == Key.Escape)
            {
                _vm.CancelNewCollectionDialogCommand.Execute(null);
                e.Handled = true;
                return true;
            }
            if (isTextBoxTarget) return false;
            e.Handled = true;
            return true;
        }
        if (_vm.IsBookmarkDialogOpen)
        {
            if (e.Key == Key.Escape)
            {
                _vm.CancelBookmarkDialogCommand.Execute(null);
                e.Handled = true;
                return true;
            }
            if (isTextBoxTarget) return false;
            e.Handled = true;
            return true;
        }
        if (_vm.IsMissingBookmarkDialogOpen)
        {
            if (e.Key == Key.Escape)
                _vm.CancelDeleteMissingBookmarkCommand.Execute(null);
            e.Handled = true;
            return true;
        }
        if (_vm.IsPropertiesDialogOpen)
        {
            if (e.Key == Key.Escape)
            {
                _vm.ClosePropertiesDialogCommand.Execute(null);
                e.Handled = true;
                return true;
            }
            if (isTextBoxTarget) return false;
            e.Handled = true;
            return true;
        }
        if (_vm.IsCollectionExistsDialogOpen)
        {
            if (e.Key == Key.Escape)
                _vm.CancelCollectionExistsDialogCommand.Execute(null);
            e.Handled = true;
            return true;
        }
        if (_vm.IsEditingPath || e.Source is TextBox) return false;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return false;

        if (e.Key == Key.Escape && _vm.HasActiveTypeAhead)
        {
            _vm.ResetTypeAhead();
            e.Handled = true;
            return true;
        }

        if (shortcuts is not null ? shortcuts.Matches(ShortcutAction.ExplorerUp, e) : (e.Key == Key.Back && !e.KeyModifiers.HasFlag(KeyModifiers.Control)))
        {
            _vm.ResetTypeAhead();
            _vm.GoUpCommand.Execute(null);
            e.Handled = true;
            return true;
        }

        if (!_vm.HasDisplayItems) return false;

        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        int current = _vm.FocusedDisplayIndex;
        if (current < 0 || current >= _vm.DisplayItems.Count)
        {
            for (int i = 0; i < _vm.DisplayItems.Count; i++)
            {
                if ((_vm.DisplayItems[i] is ExplorerFileItemViewModel f && f.IsSelected) ||
                    (_vm.DisplayItems[i] is ExplorerFolderItemViewModel fl && fl.IsSelected))
                {
                    current = i;
                    break;
                }
            }
        }

        if (_vm.IsDetailView && (e.Key == Key.Left || e.Key == Key.Right))
        {
            e.Handled = true;
            return true;
        }

        int cols = _vm.IsDetailView ? 1 : GetWrapColumns();
        int? target = e.Key switch
        {
            Key.Right => current < 0 ? 0 : current + 1,
            Key.Left => current < 0 ? 0 : current - 1,
            Key.Down => current < 0 ? 0 : current + cols,
            Key.Up => current < 0 ? 0 : current - cols,
            Key.PageDown => current < 0 ? 0 : current + cols * GetFilesRowsPerPage(),
            Key.PageUp => current < 0 ? 0 : current - cols * GetFilesRowsPerPage(),
            Key.Home => 0,
            Key.End => _vm.DisplayItems.Count - 1,
            _ => null
        };

        if (target.HasValue)
        {
            _vm.ResetTypeAhead();
            int newIdx = _vm.MoveDisplaySelection(target.Value, extendSelection: shift);
            if (newIdx >= 0)
                ScrollDisplayCardIntoView(newIdx);
            e.Handled = true;
            return true;
        }

        if (e.Key == Key.Enter)
        {
            _vm.ResetTypeAhead();
            if (current >= 0 && current < _vm.DisplayItems.Count && _vm.DisplayItems[current] is ExplorerFolderItemViewModel)
                _vm.OpenSelectedFolder();
            else if (_vm.SelectedFilesCount > 0)
                _vm.OpenSelectedFiles();
            e.Handled = true;
            return true;
        }

        if (shortcuts is not null ? shortcuts.Matches(ShortcutAction.ContextMenu, e) : (e.Key == Key.Apps || (e.Key == Key.F10 && shift)))
        {
            OpenContextMenuForSelectedDisplayItem();
            e.Handled = true;
            return true;
        }

        return false;
    }

    public bool HandleExplorerTextInput(TextInputEventArgs e)
    {
        if (_vm is null) return false;
        if (_vm.IsNewCollectionDialogOpen || _vm.IsBookmarkDialogOpen ||
            _vm.IsMissingBookmarkDialogOpen || _vm.IsPropertiesDialogOpen ||
            _vm.IsCollectionExistsDialogOpen)
            return false;
        if (_vm.IsEditingPath || e.Source is TextBox)
            return false;
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox)
            return false;
        if (!_vm.HasDisplayItems || string.IsNullOrEmpty(e.Text))
            return false;

        foreach (char ch in e.Text)
        {
            if (char.IsControl(ch))
                return false;
        }

        int idx = _vm.TypeAheadSelect(e.Text);
        if (idx >= 0)
            ScrollDisplayCardIntoView(idx);

        return true;
    }

    private int GetWrapColumns()
    {
        if (_vm is null) return 1;
        double itemWidth = _vm.CardWidth + 16.0;
        double available = FilesItemsControl.Bounds.Width;
        if (available <= 0) available = FilesScroll.Bounds.Width - 56.0;
        return Math.Max(1, (int)Math.Floor((available + 16.0 + 0.5) / itemWidth));
    }

    private int GetFilesRowsPerPage()
    {
        if (_vm is null) return 1;
        if (_vm.IsDetailView)
        {
            double rowHeight = _vm.DetailRowHeight + 2.0;
            double detailViewportH = DetailScroll.Viewport.Height > 0 ? DetailScroll.Viewport.Height : DetailScroll.Bounds.Height;
            return Math.Max(1, (int)Math.Floor(detailViewportH / rowHeight));
        }

        double cardHeight = GetEstimatedCardHeight();
        double viewportH = FilesScroll.Viewport.Height > 0 ? FilesScroll.Viewport.Height : FilesScroll.Bounds.Height;
        return Math.Max(1, (int)Math.Floor(viewportH / cardHeight));
    }

    private double GetEstimatedCardHeight()
        => _vm is null ? 240.0 : _vm.CoverHeight + (_vm.ShowFileSize ? 68.0 : 52.0);

    private void ScrollDisplayCardIntoView(int index)
    {
        if (_vm is null || index < 0 || index >= _vm.DisplayItems.Count) return;

        var scroll = _vm.IsDetailView ? DetailScroll : FilesScroll;
        var container = _vm.IsDetailView ? DetailItemsControl : FilesItemsControl;

        if (index == 0)
        {
            scroll.Offset = new Vector(scroll.Offset.X, 0);
            return;
        }

        if (index == _vm.DisplayItems.Count - 1)
        {
            double maxY = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
            scroll.Offset = new Vector(scroll.Offset.X, maxY);
            return;
        }

        var realized = container.TryGetElement(index);
        if (realized is not null)
        {
            realized.BringIntoView();
            return;
        }

        double targetY;
        if (_vm.IsDetailView)
        {
            double rowH = _vm.DetailRowHeight + 2.0;
            targetY = 4.0 + index * rowH;
        }
        else
        {
            int cols = GetWrapColumns();
            int row = index / Math.Max(1, cols);
            double cardH = GetEstimatedCardHeight();
            targetY = 24.0 + row * (cardH + 16.0);
        }

        double maxOffset = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        double centeredY = Math.Clamp(targetY - scroll.Viewport.Height * 0.25, 0, maxOffset);
        scroll.Offset = new Vector(scroll.Offset.X, centeredY);

        Dispatcher.UIThread.Post(() =>
        {
            var retry = container.TryGetElement(index);
            retry?.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void OpenContextMenuForSelectedDisplayItem()
    {
        if (_vm is null || _vm.DisplayItems.Count == 0) return;
        int idx = _vm.FocusedDisplayIndex;
        if (idx < 0 || idx >= _vm.DisplayItems.Count)
            idx = _vm.MoveDisplaySelection(0, extendSelection: false);

        if (idx < 0 || idx >= _vm.DisplayItems.Count) return;
        var item = _vm.DisplayItems[idx];
        var card = FindDisplayCardBorder(item);
        if (card is null) return;
        card.BringIntoView();
        if (item is ExplorerFolderItemViewModel folder)
        {
            if (!folder.IsParentEntry)
                BuildFolderContextMenu(_vm, folder).Open(card);
        }
        else if (item is ExplorerFileItemViewModel)
        {
            BuildFileContextMenu(_vm).Open(card);
        }
        else
        {
            card.ContextMenu?.Open(card);
        }
    }

    private Border? FindDisplayCardBorder(object item)
    {
        var container = _vm is { IsDetailView: true } ? DetailItemsControl : FilesItemsControl;
        if (_vm is not null)
        {
            int idx = _vm.DisplayItems.IndexOf(item);
            if (idx >= 0)
            {
                var elem = container.GetOrCreateElement(idx);
                if (elem is Border b) return b;
                var inner = elem.GetVisualDescendants().OfType<Border>().FirstOrDefault();
                if (inner is not null) return inner;
            }
        }
        foreach (var b in container.GetVisualDescendants().OfType<Border>())
        {
            if (ReferenceEquals(b.DataContext, item))
                return b;
        }
        return null;
    }
}
