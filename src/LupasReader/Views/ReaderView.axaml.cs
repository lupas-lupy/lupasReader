using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LupasReader.ViewModels;

namespace LupasReader.Views;

public partial class ReaderView : UserControl
{
    private const double EdgeRevealZonePx = 16.0;

    private ReaderViewModel? _vm;
    private bool _isResizingThumbs;
    private Point _resizeStartPos;
    private double _resizeStartWidth;
    private int _resizeStartColumns;
    private bool _isScrubbing;
    private int _scrubTargetIndex;
    private readonly DispatcherTimer _topHideTimer;
    private readonly DispatcherTimer _bottomHideTimer;
    private readonly DispatcherTimer _cursorHideTimer;
    private double _targetWebtoonOffsetY;
    private bool _hasSmoothWebtoonTarget;
    private bool _smoothFramePending;
    private TimeSpan _lastSmoothFrameTime;
    private bool _isSyncingWebtoonPage;
    private int _webtoonSyncSeq;

    public event Action? NightToggleRequested;

    public ReaderView()
    {
        InitializeComponent();

        CanvasControl.PageTurnRequested += delta =>
        {
            if (_vm is null) return;
            bool goNext = delta > 0;
            if (_vm.MangaMode) goNext = !goNext;
            if (goNext) _vm.NextPage();
            else _vm.PrevPage();
        };

        CanvasControl.ZoomChanged += z =>
        {
            if (_vm is null) return;
            _vm.ZoomFactor = z;
            _vm.ShowHud(_vm.Loc.Translate("hud.zoom", ("pct", Math.Round(z * 100))));
        };

        CanvasControl.MagnifierSizeChanged += size =>
        {
            if (_vm is null) return;
            _vm.MagnifierSize = size;
        };

        CanvasControl.MagnifierZoomChanged += zoom =>
        {
            if (_vm is null) return;
            _vm.MagnifierZoom = zoom;
            _vm.ShowHud(_vm.Loc.Translate("hud.magnifierZoom", ("zoom", zoom)), force: true);
        };

        CanvasControl.EffectiveScaleChanged += scale =>
        {
            _vm?.UpdateEffectiveScale(scale);
        };

        _topHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _topHideTimer.Tick += (_, _) => OnHideTimerTick(isTop: true);

        _bottomHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _bottomHideTimer.Tick += (_, _) => OnHideTimerTick(isTop: false);

        _cursorHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _cursorHideTimer.Tick += (_, _) =>
        {
            _cursorHideTimer.Stop();
            if (_vm is { IsFullscreen: true, IsEffectsOpen: false, IsMetadataOpen: false, ThumbsVisible: false })
                Cursor = new Cursor(StandardCursorType.None);
        };

        AddHandler(PointerMovedEvent, OnRootPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        PointerExited += OnRootPointerExited;
        CanvasControl.AddHandler(PointerPressedEvent, (_, _) => CanvasControl.Focus(), RoutingStrategies.Tunnel);
        CanvasControl.DoubleTapped += CanvasControl_DoubleTapped;
        WebtoonScroll.AddHandler(PointerWheelChangedEvent, WebtoonScroll_PointerWheelChanged, RoutingStrategies.Tunnel);
        WebtoonScroll.SizeChanged += (_, _) => UpdateWebtoonBaseWidth();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.WebtoonPageJumpRequested -= ScrollWebtoonToPage;
        }

        base.OnDataContextChanged(e);
        _vm = DataContext as ReaderViewModel;

        if (_vm is not null)
        {
            _vm.PropertyChanged += OnVmPropertyChanged;
            _vm.WebtoonPageJumpRequested += ScrollWebtoonToPage;
        }

        ApplyBarsLayoutMode();
        ApplyThumbsCursor();
        UpdateWebtoonBaseWidth();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReaderViewModel.ShowBars))
            ApplyBarsLayoutMode();
        else if (e.PropertyName == nameof(ReaderViewModel.IsLoadingThumbnails))
            ApplyThumbsCursor();
        else if (e.PropertyName == nameof(ReaderViewModel.IsEffectsOpen) && _vm is { IsEffectsOpen: false })
            Dispatcher.UIThread.Post(() => CanvasControl.Focus(), DispatcherPriority.Input);
        else if (e.PropertyName == nameof(ReaderViewModel.IsMetadataOpen) && _vm is { IsMetadataOpen: false })
            Dispatcher.UIThread.Post(() => CanvasControl.Focus(), DispatcherPriority.Input);
        else if (e.PropertyName == nameof(ReaderViewModel.IsBookmarkDialogOpen))
        {
            if (_vm?.IsBookmarkDialogOpen == true)
                Dispatcher.UIThread.Post(() => BookmarkInputBox.Focus(), DispatcherPriority.Input);
            else
                Dispatcher.UIThread.Post(() => CanvasControl.Focus(), DispatcherPriority.Input);
        }
        else if (e.PropertyName == nameof(ReaderViewModel.IsWebtoonMode) && _vm is { IsWebtoonMode: true })
        {
            ScrollWebtoonToPage(_vm.CurrentIndex);
        }
        else if (e.PropertyName == nameof(ReaderViewModel.IsFullscreen))
        {
            if (_vm?.IsFullscreen == true)
                _cursorHideTimer.Start();
            else
            {
                _cursorHideTimer.Stop();
                Cursor = Cursor.Default;
            }
        }
    }

    private void ApplyThumbsCursor()
    {
        var cursor = _vm is { IsLoadingThumbnails: true }
            ? new Cursor(StandardCursorType.Wait)
            : Cursor.Default;
        ThumbsPanel.Cursor = cursor;
        ThumbsScroll.Cursor = cursor;
    }

    private void ApplyBarsLayoutMode()
    {
        bool showNormal = _vm?.ShowBars ?? true;
        _topHideTimer.Stop();
        _bottomHideTimer.Stop();

        if (showNormal)
        {
            Grid.SetRow(MainReaderArea, 1);
            Grid.SetRowSpan(MainReaderArea, 1);
            TopToolbar.Opacity = 1;
            TopToolbar.IsHitTestVisible = true;
            BottomBar.Opacity = 1;
            BottomBar.IsHitTestVisible = true;
        }
        else
        {
            Grid.SetRow(MainReaderArea, 0);
            Grid.SetRowSpan(MainReaderArea, 3);
            TopToolbar.Opacity = 0;
            TopToolbar.IsHitTestVisible = false;
            BottomBar.Opacity = 0;
            BottomBar.IsHitTestVisible = false;
        }
    }

    private bool ShouldKeepBarsVisible()
    {
        if (_isScrubbing || PageInputBox.IsFocused || (_vm?.IsEffectsOpen ?? false)) return true;
        var mainWin = this.FindAncestorOfType<MainWindow>();
        return mainWin?.DataContext is MainWindowViewModel mvm && mvm.SettingsVm.IsOpen;
    }

    private void EffectsBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _vm?.CloseEffects();
        CanvasControl.Focus();
    }

    private void MetadataBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _vm?.CloseMetadata();
        CanvasControl.Focus();
    }

    private void BookmarkInputBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        if (e.Key is Key.Enter or Key.Return)
        {
            _vm.ConfirmBookmarkDialogCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm.CancelBookmarkDialogCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void CanvasControl_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_vm is null) return;
        double oldZoom = _vm.ZoomFactor;
        if (Math.Abs(oldZoom - 1.0) < 0.05)
        {
            double newZoom = 2.0;
            _vm.SetZoomFromDoubleClick(newZoom);
            CanvasControl.ZoomAtPoint(e.GetPosition(CanvasControl), oldZoom, newZoom);
        }
        else
        {
            _vm.SetZoomFromDoubleClick(1.0);
            CanvasControl.ResetPan();
        }
    }

    private void UpdateWebtoonBaseWidth()
    {
        double vw = WebtoonScroll.Viewport.Width > 0
            ? WebtoonScroll.Viewport.Width
            : WebtoonScroll.Bounds.Width;
        if (vw > 32)
            WebtoonItems.MaxWidth = Math.Min(1100.0, vw - 16.0);
    }

    public void ScrollWebtoonToPage(int pageIndex)
    {
        if (_vm is null || !_vm.IsWebtoonMode) return;
        int targetIndex = Math.Clamp(pageIndex, 0, Math.Max(0, _vm.TotalPages - 1));
        int seq = ++_webtoonSyncSeq;
        _isSyncingWebtoonPage = true;
        _hasSmoothWebtoonTarget = false;
        _lastSmoothFrameTime = default;
        _vm.EnsureWebtoonRangeLoaded(Math.Max(0, targetIndex - 1), ahead: 3);

        Dispatcher.UIThread.Post(() =>
        {
            if (seq != _webtoonSyncSeq || _vm is null || !_vm.IsWebtoonMode)
            {
                if (seq == _webtoonSyncSeq) _isSyncingWebtoonPage = false;
                return;
            }

            foreach (var b in WebtoonItems.GetVisualDescendants().OfType<Border>())
            {
                if (b.DataContext is WebtoonPageViewModel page && page.Index == targetIndex)
                {
                    var pt = b.TranslatePoint(new Point(0, 0), WebtoonScroll);
                    if (pt.HasValue)
                    {
                        double targetY = Math.Max(0, WebtoonScroll.Offset.Y + pt.Value.Y);
                        double maxY = Math.Max(0, WebtoonScroll.Extent.Height - WebtoonScroll.Viewport.Height);
                        WebtoonScroll.Offset = new Vector(WebtoonScroll.Offset.X, Math.Min(targetY, maxY));
                    }
                    else
                    {
                        b.BringIntoView();
                    }
                    break;
                }
            }

            _vm.CurrentIndex = targetIndex;
            Dispatcher.UIThread.Post(() =>
            {
                if (seq != _webtoonSyncSeq) return;
                if (_vm is not null && _vm.IsWebtoonMode)
                    _vm.CurrentIndex = targetIndex;
                _isSyncingWebtoonPage = false;
            }, DispatcherPriority.Background);
        }, DispatcherPriority.Loaded);
    }

    public void ScrollWebtoonToEdge(bool toEnd)
    {
        if (_vm is null || !_vm.IsWebtoonMode) return;
        _hasSmoothWebtoonTarget = false;
        _lastSmoothFrameTime = default;

        if (!toEnd)
        {
            _vm.EnsureWebtoonRangeLoaded(0, ahead: 2);
            WebtoonScroll.Offset = new Vector(WebtoonScroll.Offset.X, 0);
            return;
        }

        int lastIdx = Math.Max(0, _vm.TotalPages - 1);
        int startIdx = Math.Max(0, lastIdx - 2);
        _vm.EnsureWebtoonRangeLoaded(startIdx, ahead: 2);

        double maxY = Math.Max(0, WebtoonScroll.Extent.Height - WebtoonScroll.Viewport.Height);
        WebtoonScroll.Offset = new Vector(WebtoonScroll.Offset.X, maxY);

        Dispatcher.UIThread.Post(() =>
        {
            if (_vm is null || !_vm.IsWebtoonMode) return;
            double updatedMaxY = Math.Max(0, WebtoonScroll.Extent.Height - WebtoonScroll.Viewport.Height);
            WebtoonScroll.Offset = new Vector(WebtoonScroll.Offset.X, updatedMaxY);
        }, DispatcherPriority.Background);
    }

    public void SmoothScrollWebtoonByFraction(int direction, double fraction = 2.0 / 3.0)
    {
        if (_vm is null || !_vm.IsWebtoonMode) return;
        double pageHeight = 0;
        foreach (var b in WebtoonScroll.GetVisualDescendants().OfType<Border>())
        {
            if (b.DataContext is WebtoonPageViewModel page && page.Index == _vm.CurrentIndex && b.Bounds.Height > 0)
            {
                pageHeight = b.Bounds.Height * _vm.ZoomFactor;
                break;
            }
        }
        if (pageHeight <= 0)
            pageHeight = WebtoonScroll.Viewport.Height > 0 ? WebtoonScroll.Viewport.Height : 600;

        SmoothScrollWebtoonBy(direction * pageHeight * fraction);
    }

    public void SmoothScrollWebtoonBy(double deltaY)
    {
        if (_vm is null || !_vm.IsWebtoonMode) return;
        double maxY = Math.Max(0, WebtoonScroll.Extent.Height - WebtoonScroll.Viewport.Height);
        if (!_hasSmoothWebtoonTarget)
            _targetWebtoonOffsetY = WebtoonScroll.Offset.Y;

        _targetWebtoonOffsetY = Math.Clamp(_targetWebtoonOffsetY + deltaY, 0, maxY);
        _hasSmoothWebtoonTarget = true;
        RequestNextSmoothFrame();
    }

    private void WebtoonScroll_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_vm is null || !_vm.IsWebtoonMode) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            if (e.Delta.Y > 0) _vm.ZoomIn();
            else if (e.Delta.Y < 0) _vm.ZoomOut();
            e.Handled = true;
            return;
        }

        SmoothScrollWebtoonBy(-e.Delta.Y * 140.0);
        e.Handled = true;
    }

    private void RequestNextSmoothFrame()
    {
        if (_smoothFramePending) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;
        _smoothFramePending = true;
        topLevel.RequestAnimationFrame(OnSmoothScrollFrame);
    }

    private void OnSmoothScrollFrame(TimeSpan frameTime)
    {
        _smoothFramePending = false;
        if (!_hasSmoothWebtoonTarget || _vm is null || !_vm.IsWebtoonMode)
        {
            _hasSmoothWebtoonTarget = false;
            _lastSmoothFrameTime = default;
            return;
        }

        double dt = _lastSmoothFrameTime == default
            ? (1.0 / 60.0)
            : Math.Clamp((frameTime - _lastSmoothFrameTime).TotalSeconds, 0.001, 0.05);
        _lastSmoothFrameTime = frameTime;

        double currentY = WebtoonScroll.Offset.Y;
        double diff = _targetWebtoonOffsetY - currentY;
        if (Math.Abs(diff) < 0.5)
        {
            WebtoonScroll.Offset = new Vector(WebtoonScroll.Offset.X, _targetWebtoonOffsetY);
            _hasSmoothWebtoonTarget = false;
            _lastSmoothFrameTime = default;
            return;
        }

        double factor = 1.0 - Math.Exp(-14.0 * dt);
        WebtoonScroll.Offset = new Vector(WebtoonScroll.Offset.X, currentY + diff * factor);
        RequestNextSmoothFrame();
    }

    private void OnRootPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_vm is null) return;
        if (_vm.IsFullscreen)
        {
            Cursor = Cursor.Default;
            _cursorHideTimer.Stop();
            if (!_vm.IsEffectsOpen && !_vm.IsMetadataOpen && !_vm.ThumbsVisible)
                _cursorHideTimer.Start();
        }
        if (_vm.ShowBars) return;

        var pos = e.GetPosition(this);
        bool inTopZone = pos.Y <= EdgeRevealZonePx;
        bool inTopBar = TopToolbar.IsHitTestVisible &&
                        TopToolbar.Bounds.Height > 0 &&
                        pos.Y <= TopToolbar.Bounds.Height;

        if (inTopZone || inTopBar)
        {
            _topHideTimer.Stop();
            TopToolbar.Opacity = 1;
            TopToolbar.IsHitTestVisible = true;
        }
        else if (TopToolbar.IsHitTestVisible)
        {
            if (!_topHideTimer.IsEnabled)
                _topHideTimer.Start();
        }

        bool inBottomZone = Bounds.Height > 0 && pos.Y >= Bounds.Height - EdgeRevealZonePx;
        bool inBottomBar = BottomBar.IsHitTestVisible &&
                           BottomBar.Bounds.Height > 0 &&
                           pos.Y >= Bounds.Height - BottomBar.Bounds.Height;

        if (inBottomZone || inBottomBar)
        {
            _bottomHideTimer.Stop();
            BottomBar.Opacity = 1;
            BottomBar.IsHitTestVisible = true;
        }
        else if (BottomBar.IsHitTestVisible)
        {
            if (!_bottomHideTimer.IsEnabled)
                _bottomHideTimer.Start();
        }
    }

    private void OnRootPointerExited(object? sender, PointerEventArgs e)
    {
        if (_vm is null || _vm.ShowBars) return;
        if (TopToolbar.IsHitTestVisible && !_topHideTimer.IsEnabled)
            _topHideTimer.Start();
        if (BottomBar.IsHitTestVisible && !_bottomHideTimer.IsEnabled)
            _bottomHideTimer.Start();
    }

    private void OnHideTimerTick(bool isTop)
    {
        var timer = isTop ? _topHideTimer : _bottomHideTimer;
        if (_vm is null || _vm.ShowBars)
        {
            timer.Stop();
            return;
        }

        if (ShouldKeepBarsVisible())
            return; // Mantener visible mientras interactúa; volverá a comprobar en el siguiente tick

        timer.Stop();
        var bar = isTop ? TopToolbar : BottomBar;
        bar.Opacity = 0;
        bar.IsHitTestVisible = false;
    }

    private void NightBtn_Click(object? sender, RoutedEventArgs e)
    {
        var mainWin = this.FindAncestorOfType<MainWindow>();
        if (mainWin?.DataContext is MainWindowViewModel mvm)
            mvm.ToggleNightFilterCommand.Execute(null);
        else
            NightToggleRequested?.Invoke();
    }

    private void ChapterBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ChapterItemViewModel ch } && _vm is not null)
            _vm.GoToPage(ch.FirstIndex);
    }

    private void Thumb_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        ThumbsScroll.Focus();
        if (sender is Border { DataContext: ThumbnailItemViewModel thumb } && _vm is not null)
            _vm.GoToPage(thumb.Index);
    }

    private void ThumbsScroll_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        ThumbsScroll.Focus();
    }

    private void ThumbsScroll_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is not { ThumbsVisible: true }) return;

        double maxOffset = Math.Max(0, ThumbsScroll.Extent.Height - ThumbsScroll.Viewport.Height);
        double step = Math.Max(100, ThumbsScroll.Viewport.Height * 0.9);
        double? nextY = e.Key switch
        {
            Key.PageDown => Math.Min(maxOffset, ThumbsScroll.Offset.Y + step),
            Key.PageUp => Math.Max(0, ThumbsScroll.Offset.Y - step),
            Key.Home => 0,
            Key.End => maxOffset,
            _ => null
        };

        if (nextY is null) return;
        ThumbsScroll.Offset = new Vector(ThumbsScroll.Offset.X, nextY.Value);
        e.Handled = true;
    }

    private void Thumb_ViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        if (_vm is null || !_vm.ThumbsVisible) return;
        if (sender is Border { DataContext: ThumbnailItemViewModel thumb } &&
            e.EffectiveViewport.Width > 0 && e.EffectiveViewport.Height > 0)
        {
            thumb.EnsureLoaded();
        }
    }

    private void ThumbSplitter_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _isResizingThumbs = true;
        _resizeStartPos = e.GetPosition(this);
        _resizeStartWidth = _vm.ThumbPanelWidth;
        _resizeStartColumns = _vm.ThumbColumns;
        e.Pointer.Capture(sender as IInputElement);
        e.Handled = true;
    }

    private void ThumbSplitter_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isResizingThumbs || _vm is null) return;
        var pos = e.GetPosition(this);
        double delta = pos.X - _resizeStartPos.X;
        _vm.PreviewThumbResize(_resizeStartWidth + delta);
    }

    private void ThumbSplitter_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isResizingThumbs || _vm is null) return;
        _isResizingThumbs = false;
        e.Pointer.Capture(null);
        var pos = e.GetPosition(this);
        double delta = pos.X - _resizeStartPos.X;
        _vm.CommitThumbResize(_resizeStartWidth + delta, _resizeStartColumns, delta);
    }

    private void WebtoonPage_ViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        if (_vm is null || !_vm.IsWebtoonMode) return;
        if (sender is Border { DataContext: WebtoonPageViewModel page } &&
            e.EffectiveViewport.Height > 0)
        {
            _vm.EnsureWebtoonRangeLoaded(page.Index, ahead: 2);
            if (!_isSyncingWebtoonPage && e.EffectiveViewport.Y >= -100 && e.EffectiveViewport.Y < 400)
                _vm.CurrentIndex = page.Index;
        }
    }

    private void ProgressTrack_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null || _vm.TotalPages <= 0 || ProgressTrack.Bounds.Width <= 0) return;
        var point = e.GetCurrentPoint(ProgressTrack);

        // Clic derecho mientras se arrastra cancela y vuelve a la página actual
        if (_isScrubbing && point.Properties.IsRightButtonPressed)
        {
            CancelScrub();
            e.Handled = true;
            return;
        }

        if (!point.Properties.IsLeftButtonPressed) return;

        _isScrubbing = true;
        e.Pointer.Capture(ProgressTrack);
        ProgressThumb.IsVisible = true;
        ScrubTooltip.IsVisible = true;
        UpdateScrubVisual(point.Position, updateBar: true);
        e.Handled = true;
    }

    private void ProgressTrack_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (_vm is null || _vm.TotalPages <= 0 || ProgressTrack.Bounds.Width <= 0) return;
        var pos = e.GetPosition(ProgressTrack);

        if (_isScrubbing)
        {
            UpdateScrubVisual(pos, updateBar: true);
        }
        else
        {
            ProgressThumb.IsVisible = true;
            ScrubTooltip.IsVisible = true;
            UpdateScrubVisual(pos, updateBar: false);
        }
    }

    private void ProgressTrack_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isScrubbing || _vm is null) return;
        if (e.InitialPressMouseButton != MouseButton.Left) return;

        _isScrubbing = false;
        e.Pointer.Capture(null);
        _vm.GoToPage(_scrubTargetIndex);

        var pos = e.GetPosition(ProgressTrack);
        bool inside = pos.X >= 0 && pos.X <= ProgressTrack.Bounds.Width &&
                      pos.Y >= 0 && pos.Y <= ProgressTrack.Bounds.Height;
        if (!inside)
        {
            ProgressThumb.IsVisible = false;
            ScrubTooltip.IsVisible = false;
        }
        else
        {
            UpdateScrubVisual(pos, updateBar: false);
        }
        e.Handled = true;
    }

    private void ProgressTrack_PointerExited(object? sender, PointerEventArgs e)
    {
        if (_isScrubbing) return;
        ProgressThumb.IsVisible = false;
        ScrubTooltip.IsVisible = false;
    }

    private void ProgressTrack_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_isScrubbing)
            CancelScrub();
    }

    public bool TryCancelProgressScrub()
    {
        if (!_isScrubbing) return false;
        CancelScrub();
        return true;
    }

    private void CancelScrub()
    {
        _isScrubbing = false;
        ProgressThumb.IsVisible = false;
        ScrubTooltip.IsVisible = false;
        if (_vm is not null)
            ProgressBarControl.Value = _vm.ProgressPercent;
    }

    private void UpdateScrubVisual(Point trackPos, bool updateBar)
    {
        if (_vm is null || _vm.TotalPages <= 0 || ProgressTrack.Bounds.Width <= 0) return;

        double w = ProgressTrack.Bounds.Width;
        double clampedX = Math.Clamp(trackPos.X, 0, w);
        double ratio = clampedX / w;

        int targetIdx = _vm.TotalPages > 1
            ? (int)Math.Round(ratio * (_vm.TotalPages - 1))
            : 0;
        _scrubTargetIndex = Math.Clamp(targetIdx, 0, _vm.TotalPages - 1);

        ScrubPageText.Text = $"{_scrubTargetIndex + 1} / {_vm.TotalPages}";
        string? chapter = _vm.GetChapterNameForPage(_scrubTargetIndex);
        ScrubChapterText.Text = chapter ?? "";
        ScrubChapterText.IsVisible = !string.IsNullOrEmpty(chapter);

        if (updateBar)
        {
            ProgressBarControl.Value = ratio * 100.0;
        }

        // Posicionar el tirador circular sobre la barra (en el punto arrastrado o en el progreso actual durante hover)
        double thumbRatio = updateBar ? ratio : (_vm.ProgressPercent / 100.0);
        double thumbX = Math.Clamp(thumbRatio * w - ProgressThumb.Width / 2.0, 0, Math.Max(0, w - ProgressThumb.Width));
        if (ProgressThumb.RenderTransform is TranslateTransform thumbTt)
            thumbTt.X = thumbX;

        // Posicionar el tooltip centrado encima del cursor y acotado a los bordes de ReaderView
        ScrubTooltip.InvalidateMeasure();
        ScrubTooltip.Measure(Size.Infinity);
        double tipW = ScrubTooltip.DesiredSize.Width;
        var originInRoot = ProgressTrack.TranslatePoint(new Point(clampedX, 0), this);
        if (originInRoot.HasValue && ScrubTooltip.RenderTransform is TranslateTransform tipTt)
        {
            double maxTipX = Math.Max(8, Bounds.Width - tipW - 8);
            tipTt.X = Math.Clamp(originInRoot.Value.X - tipW / 2.0, 8, maxTipX);
        }
    }

    private void PageInputBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _vm is not null)
        {
            _vm.JumpToPageText(PageInputBox.Text);
            CanvasControl.Focus();
            e.Handled = true;
        }
    }
}
