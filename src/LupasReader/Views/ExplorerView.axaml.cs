using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LupasReader.ViewModels;

namespace LupasReader.Views;

public partial class ExplorerView : UserControl
{
    private ExplorerViewModel? _vm;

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
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_vm is not null)
            _vm.PropertyChanged -= OnVmPropertyChanged;

        base.OnDataContextChanged(e);
        _vm = DataContext as ExplorerViewModel;

        if (_vm is not null)
            _vm.PropertyChanged += OnVmPropertyChanged;

        ApplySidebarLayout();
        ApplyBookmarksRowLayout();
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ExplorerViewModel.IsEditingPath) && _vm is { IsEditingPath: true })
        {
            Dispatcher.UIThread.Post(() =>
            {
                PathEditBox.Focus();
                PathEditBox.SelectAll();
            }, DispatcherPriority.Input);
        }
        else if (e.PropertyName == nameof(ExplorerViewModel.IsBookmarkDialogOpen) && _vm is { IsBookmarkDialogOpen: true })
        {
            Dispatcher.UIThread.Post(() =>
            {
                BookmarkCommentBox.Focus();
                BookmarkCommentBox.SelectAll();
            }, DispatcherPriority.Input);
        }
        else if (e.PropertyName == nameof(ExplorerViewModel.IsSidebarOpen))
        {
            ApplySidebarLayout();
        }
        else if (e.PropertyName == nameof(ExplorerViewModel.IsBookmarksPanelOpen))
        {
            ApplyBookmarksRowLayout();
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

    private void ApplyBookmarksRowLayout()
    {
        var row = SidebarSplitGrid.RowDefinitions[0];
        if (_vm is { IsBookmarksPanelOpen: true })
        {
            row.MinHeight = 110;
            if (row.Height.Value <= 0)
                row.Height = new GridLength(260, GridUnitType.Pixel);
        }
        else
        {
            row.MinHeight = 0;
            row.Height = new GridLength(0, GridUnitType.Pixel);
        }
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

    private void FileCard_ViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Control { DataContext: ExplorerFileItemViewModel file } && e.EffectiveViewport.Height > 0)
            _vm.PrioritizeFileCover(file);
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

    public bool HandleExplorerKeyDown(KeyEventArgs e)
    {
        if (_vm is null) return false;
        if (_vm.IsBookmarkDialogOpen || _vm.IsMissingBookmarkDialogOpen || _vm.IsPropertiesDialogOpen) return false;
        if (_vm.IsEditingPath || e.Source is TextBox) return false;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return false;

        if (e.Key == Key.Back && !e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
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

        int cols = GetWrapColumns();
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
            int newIdx = _vm.MoveDisplaySelection(target.Value, extendSelection: shift);
            if (newIdx >= 0)
                ScrollDisplayCardIntoView(newIdx);
            e.Handled = true;
            return true;
        }

        if (e.Key == Key.Enter)
        {
            if (current >= 0 && current < _vm.DisplayItems.Count && _vm.DisplayItems[current] is ExplorerFolderItemViewModel)
                _vm.OpenSelectedFolder();
            else if (_vm.SelectedFilesCount > 0)
                _vm.OpenSelectedFiles();
            e.Handled = true;
            return true;
        }

        if (e.Key == Key.Apps || (e.Key == Key.F10 && shift))
        {
            OpenContextMenuForSelectedDisplayItem();
            e.Handled = true;
            return true;
        }

        return false;
    }

    private int GetWrapColumns()
    {
        if (_vm is null) return 1;
        double itemWidth = _vm.CardWidth + 16.0;
        double available = FilesItemsControl.Bounds.Width;
        if (available <= 0) available = FilesScroll.Bounds.Width - 40.0;
        return Math.Max(1, (int)Math.Floor((available + 0.5) / itemWidth));
    }

    private int GetFilesRowsPerPage()
    {
        if (_vm is null) return 1;
        double cardHeight = _vm.CoverHeight + (_vm.ShowFileSize ? 68.0 : 52.0);
        double viewportH = FilesScroll.Viewport.Height > 0 ? FilesScroll.Viewport.Height : FilesScroll.Bounds.Height;
        return Math.Max(1, (int)Math.Floor(viewportH / cardHeight));
    }

    private void ScrollDisplayCardIntoView(int index)
    {
        if (_vm is null || index < 0 || index >= _vm.DisplayItems.Count) return;
        var card = FindDisplayCardBorder(_vm.DisplayItems[index]);
        card?.BringIntoView();
    }

    private void OpenContextMenuForSelectedDisplayItem()
    {
        if (_vm is null || _vm.DisplayItems.Count == 0) return;
        int idx = _vm.FocusedDisplayIndex;
        if (idx < 0 || idx >= _vm.DisplayItems.Count)
            idx = _vm.MoveDisplaySelection(0, extendSelection: false);

        if (idx < 0 || idx >= _vm.DisplayItems.Count) return;
        var card = FindDisplayCardBorder(_vm.DisplayItems[idx]);
        if (card is null) return;
        card.BringIntoView();
        card.ContextMenu?.Open(card);
    }

    private Border? FindDisplayCardBorder(object item)
    {
        foreach (var b in FilesItemsControl.GetVisualDescendants().OfType<Border>())
        {
            if (ReferenceEquals(b.DataContext, item))
                return b;
        }
        return null;
    }
}
