using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LupasReader.Services;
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
    // COMP-07: ancho del tooltip cacheado; solo se re-mide al cambiar su texto.
    private bool _scrubTooltipWidthDirty = true;
    private double _scrubTooltipWidth;
    private readonly DispatcherTimer _topHideTimer;
    private readonly DispatcherTimer _bottomHideTimer;
    private readonly DispatcherTimer _cursorHideTimer;
    private double _targetWebtoonOffsetY;
    private bool _hasSmoothWebtoonTarget;
    private bool _smoothFramePending;
    private TimeSpan _lastSmoothFrameTime;
    private bool _isSyncingWebtoonPage;
    private int _webtoonSyncSeq;
    // COMP-03: timer de asentamiento tras un salto — reajusta el offset mientras
    // las páginas del destino cargan sus alturas reales.
    private DispatcherTimer? _webtoonSettleTimer;
    private int _webtoonSettleTargetIndex = -1;
    private int _webtoonSettleSeq = -1;
    private int _webtoonSettleTicks;
    private int _webtoonSettleStableTicks;
    private bool _isShiftDown;
    private TopLevel? _shiftTrackingWindow;

    public ReaderView()
    {
        InitializeComponent();

        CanvasControl.PageClickTurnRequested += delta =>
        {
            if (_vm is null) return;
            bool goNext = delta > 0;
            if (_vm.MangaMode) goNext = !goNext;
            if (goNext) _vm.NextPage();
            else _vm.PrevPage();
        };

        CanvasControl.PageWheelTurnRequested += delta =>
        {
            if (_vm is null) return;
            if (delta > 0) _vm.NextPage();
            else _vm.PrevPage();
        };

        CanvasControl.GuidedPanelWheelRequested += delta =>
        {
            if (_vm is null) return;
            if (delta > 0) _vm.NextPanel();
            else _vm.PrevPanel();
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
            if (_vm is
                {
                    IsFullscreen: true,
                    IsEffectsOpen: false,
                    IsMetadataOpen: false,
                    ThumbsVisible: false,
                    IsBookmarkDialogOpen: false,
                    IsGuidedViewOptionsOpen: false,
                    IsGuidedPanelTextOpen: false,
                    IsOcrSelectionActive: false,
                    IsOcrResultOpen: false
                })
                Cursor = NoneCursor;
        };

        AddHandler(PointerMovedEvent, OnRootPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        PointerExited += OnRootPointerExited;
        CanvasControl.AddHandler(PointerPressedEvent, (_, _) => FocusReadingSurface(), RoutingStrategies.Tunnel);
        CanvasControl.DoubleTapped += CanvasControl_DoubleTapped;
        CanvasControl.ContextRequested += CanvasControl_ContextRequested;
        WebtoonScroll.AddHandler(PointerPressedEvent, (_, _) => FocusReadingSurface(), RoutingStrategies.Tunnel);
        WebtoonScroll.AddHandler(PointerWheelChangedEvent, WebtoonScroll_PointerWheelChanged, RoutingStrategies.Tunnel);
        WebtoonScroll.SizeChanged += (_, _) => UpdateWebtoonBaseWidth();
        GuidedOptionsPanel.RenderTransform = _guidedOptionsTransform;
        GuidedPanelTextPanel.RenderTransform = _guidedPanelTextTransform;
        OcrDialogPanel.RenderTransform = _ocrDialogTransform;
    }

    private static Cursor? _noneCursor;
    private static Cursor? _waitCursor;
    private static Cursor NoneCursor => _noneCursor ??= new(StandardCursorType.None);
    private static Cursor WaitCursor => _waitCursor ??= new(StandardCursorType.Wait);
    private bool _vmSubscribed;

    private void SubscribeVmEvents()
    {
        if (_vm is null || _vmSubscribed) return;
        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.WebtoonPageJumpRequested += ScrollWebtoonToPage;
        _vmSubscribed = true;
    }

    private void UnsubscribeVmEvents()
    {
        if (_vm is null || !_vmSubscribed) return;
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.WebtoonPageJumpRequested -= ScrollWebtoonToPage;
        _vmSubscribed = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        SubscribeVmEvents();
        ApplyBarsLayoutMode();
        ApplyThumbsCursor();
        UpdateBusyCursor();
        if (_shiftTrackingWindow is not null) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        _shiftTrackingWindow = top;
        top.KeyDown += OnWindowKeyDownForShift;
        top.KeyUp += OnWindowKeyUpForShift;
        if (top is Window w) w.Deactivated += OnWindowDeactivatedForShift;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _topHideTimer.Stop();
        _bottomHideTimer.Stop();
        _cursorHideTimer.Stop();
        StopWebtoonSettle();
        _hasSmoothWebtoonTarget = false;
        Cursor = Cursor.Default;
        UnsubscribeVmEvents();
        if (_shiftTrackingWindow is null) return;
        _shiftTrackingWindow.KeyDown -= OnWindowKeyDownForShift;
        _shiftTrackingWindow.KeyUp -= OnWindowKeyUpForShift;
        if (_shiftTrackingWindow is Window w) w.Deactivated -= OnWindowDeactivatedForShift;
        _shiftTrackingWindow = null;
        _isShiftDown = false;
    }

    private void OnWindowKeyDownForShift(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.LeftShift or Key.RightShift) _isShiftDown = true;
    }

    private void OnWindowKeyUpForShift(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.LeftShift or Key.RightShift) _isShiftDown = false;
    }

    private void OnWindowDeactivatedForShift(object? sender, EventArgs e) => _isShiftDown = false;

    private void RotateBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (_isShiftDown) _vm.Rotate90ReverseCommand.Execute(null);
        else _vm.Rotate90Command.Execute(null);
        e.Handled = true;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        UnsubscribeVmEvents();

        base.OnDataContextChanged(e);
        _vm = DataContext as ReaderViewModel;

        SubscribeVmEvents();

        ApplyBarsLayoutMode();
        ApplyThumbsCursor();
        UpdateWebtoonBaseWidth();
        UpdateOcrTextGridLayout();
        UpdateGuidedPanelTextGridLayout();
        UpdateBusyCursor();
    }

    public void FocusReadingSurface()
    {
        if (_vm is { IsWebtoonMode: false } && CanvasControl.IsEffectivelyVisible)
            CanvasControl.Focus();
        else if (IsEffectivelyVisible)
            Focus();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReaderViewModel.ShowBars))
            ApplyBarsLayoutMode();
        else if (e.PropertyName == nameof(ReaderViewModel.IsLoadingThumbnails))
            ApplyThumbsCursor();
        else if (e.PropertyName == nameof(ReaderViewModel.IsEffectsOpen) && _vm is { IsEffectsOpen: false })
            Dispatcher.UIThread.Post(FocusReadingSurface, DispatcherPriority.Input);
        else if (e.PropertyName == nameof(ReaderViewModel.IsMetadataOpen) && _vm is { IsMetadataOpen: false })
            Dispatcher.UIThread.Post(FocusReadingSurface, DispatcherPriority.Input);
        else if (e.PropertyName == nameof(ReaderViewModel.IsBookmarkDialogOpen))
        {
            if (_vm?.IsBookmarkDialogOpen == true)
                Dispatcher.UIThread.Post(() => BookmarkInputBox.Focus(), DispatcherPriority.Input);
            else
                Dispatcher.UIThread.Post(FocusReadingSurface, DispatcherPriority.Input);
        }
        else if (e.PropertyName == nameof(ReaderViewModel.IsOcrResultOpen) && _vm is { IsOcrResultOpen: false })
            Dispatcher.UIThread.Post(FocusReadingSurface, DispatcherPriority.Input);
        else if (e.PropertyName == nameof(ReaderViewModel.IsOcrTtsConfigOpen) && _vm is { IsOcrTtsConfigOpen: false })
            Dispatcher.UIThread.Post(FocusReadingSurface, DispatcherPriority.Input);
        else if (e.PropertyName == nameof(ReaderViewModel.IsGuidedViewOptionsOpen) && _vm is { IsGuidedViewOptionsOpen: false })
            Dispatcher.UIThread.Post(FocusReadingSurface, DispatcherPriority.Input);
        else if (e.PropertyName == nameof(ReaderViewModel.IsGuidedPanelTextOpen) && _vm is { IsGuidedPanelTextOpen: false })
            Dispatcher.UIThread.Post(FocusReadingSurface, DispatcherPriority.Input);
        else if (e.PropertyName == nameof(ReaderViewModel.ThumbsVisible) && _vm is { ThumbsVisible: false })
            Dispatcher.UIThread.Post(FocusReadingSurface, DispatcherPriority.Input);
        else if (e.PropertyName == nameof(ReaderViewModel.IsWebtoonMode))
        {
            if (_vm is { IsWebtoonMode: true })
                ScrollWebtoonToPage(_vm.CurrentIndex);
            Dispatcher.UIThread.Post(FocusReadingSurface, DispatcherPriority.Input);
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
        else if (e.PropertyName is nameof(ReaderViewModel.ShowOcrLocalTranslation)
                 or nameof(ReaderViewModel.IsOcrTranslationNllbSelected)
                 or nameof(ReaderViewModel.HasLocalTranslationModels)
                 or nameof(ReaderViewModel.OcrLocalTranslateEnabled)
                 or nameof(ReaderViewModel.IsOcrResultOpen))
        {
            UpdateOcrTextGridLayout();
            EnsureOcrDialogHeightConstraints();
        }
        if (e.PropertyName is nameof(ReaderViewModel.ShowGuidedPanelTranslation)
            or nameof(ReaderViewModel.IsGuidedPanelTextOpen)
            or nameof(ReaderViewModel.OcrLocalTranslateEnabled)
            or nameof(ReaderViewModel.GuidedViewAutoTtsTranslate)
            or nameof(ReaderViewModel.HasLocalTranslationModels))
        {
            UpdateGuidedPanelTextGridLayout();
        }
        if (e.PropertyName is nameof(ReaderViewModel.IsOcrTranslating)
            or nameof(ReaderViewModel.IsGuidedPanelTextLoading))
        {
            UpdateBusyCursor();
        }
        if (e.PropertyName == nameof(ReaderViewModel.IsOcrTtsConfigOpen))
        {
            UpdateOcrDialogHeightForTtsConfig(_vm?.IsOcrTtsConfigOpen == true);
        }
    }

    private void ApplyThumbsCursor()
    {
        var cursor = _vm is { IsLoadingThumbnails: true }
            ? WaitCursor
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
        FocusReadingSurface();
    }

    private void MetadataBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _vm?.CloseMetadata();
        FocusReadingSurface();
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
        if (_vm is null || _vm.IsGuidedViewActive) return;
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

        StartWebtoonSettle(targetIndex, seq);

        Dispatcher.UIThread.Post(() =>
        {
            if (seq != _webtoonSyncSeq || _vm is null || !_vm.IsWebtoonMode)
            {
                if (seq == _webtoonSyncSeq) _isSyncingWebtoonPage = false;
                return;
            }

            // COMP-03: offset por alturas estimadas primero — funciona aunque el
            // border objetivo aún no esté materializado (virtualización).
            ApplyWebtoonOffsetForTarget(targetIndex);

            double? exactY = GetWebtoonTargetOffsetY(targetIndex);
            if (exactY is not null)
            {
                double maxY = Math.Max(0, WebtoonScroll.Extent.Height - WebtoonScroll.Viewport.Height);
                WebtoonScroll.Offset = new Vector(WebtoonScroll.Offset.X, Math.Min(exactY.Value, maxY));
            }
            else
            {
                foreach (var b in WebtoonItems.GetVisualDescendants().OfType<Border>())
                {
                    if (b.DataContext is WebtoonPageViewModel page && page.Index == targetIndex)
                    {
                        b.BringIntoView();
                        break;
                    }
                }
            }

            _vm.NotifyWebtoonCurrentPage(targetIndex);
            Dispatcher.UIThread.Post(() =>
            {
                if (seq != _webtoonSyncSeq) return;
                if (_vm is not null && _vm.IsWebtoonMode)
                    _vm.NotifyWebtoonCurrentPage(targetIndex);
                if (_webtoonSettleTimer is null || !_webtoonSettleTimer.IsEnabled)
                    _isSyncingWebtoonPage = false;
            }, DispatcherPriority.Background);
        }, DispatcherPriority.Loaded);
    }

    // COMP-03: tras el salto, reajusta el offset durante ~2.4 s conforme cargan
    // las imágenes reales (más altas que los placeholders) para clavar el destino.
    private void StartWebtoonSettle(int targetIndex, int seq)
    {
        _webtoonSettleTargetIndex = targetIndex;
        _webtoonSettleSeq = seq;
        _webtoonSettleTicks = 0;
        _webtoonSettleStableTicks = 0;
        _webtoonSettleTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _webtoonSettleTimer.Tick -= OnWebtoonSettleTick;
        _webtoonSettleTimer.Tick += OnWebtoonSettleTick;
        _webtoonSettleTimer.Start();
    }

    private void StopWebtoonSettle()
    {
        if (_webtoonSettleTimer is not null)
        {
            _webtoonSettleTimer.Stop();
            _webtoonSettleTimer.Tick -= OnWebtoonSettleTick;
        }
        _isSyncingWebtoonPage = false;
    }

    internal static (double X, double Y) ClampPanelTransform(
        Rect hostBounds,
        Rect panelLayoutBounds,
        double proposedX,
        double proposedY)
    {
        if (hostBounds.Width <= 0 || hostBounds.Height <= 0 ||
            panelLayoutBounds.Width <= 0 || panelLayoutBounds.Height <= 0)
            return (proposedX, proposedY);

        double minX = 60 - (panelLayoutBounds.X + panelLayoutBounds.Width);
        double maxX = hostBounds.Width - 60 - panelLayoutBounds.X;
        double minY = -panelLayoutBounds.Y;
        double maxY = hostBounds.Height - 40 - panelLayoutBounds.Y;

        double clampedX = Math.Clamp(proposedX, Math.Min(minX, maxX), Math.Max(minX, maxX));
        double clampedY = Math.Clamp(proposedY, Math.Min(minY, maxY), Math.Max(minY, maxY));
        return (clampedX, clampedY);
    }

    private void OnWebtoonSettleTick(object? sender, EventArgs e)
    {
        if (++_webtoonSettleTicks > 20 || _vm is null || !_vm.IsWebtoonMode || _webtoonSettleSeq != _webtoonSyncSeq)
        {
            StopWebtoonSettle();
            return;
        }

        // Fix jitter de teclado: el reajuste usa la posición real del layout
        // (TranslatePoint), no las alturas estimadas — así no sobrescribe el offset
        // con valores divergentes mientras el usuario se mueve. Si cargan imágenes
        // y el objetivo se desplaza, se corrige de nuevo.
        double? exactY = GetWebtoonTargetOffsetY(_webtoonSettleTargetIndex);
        if (exactY is null)
        {
            ApplyWebtoonOffsetForTarget(_webtoonSettleTargetIndex);
            return;
        }

        double maxY = Math.Max(0, WebtoonScroll.Extent.Height - WebtoonScroll.Viewport.Height);
        double clamped = Math.Clamp(exactY.Value, 0, maxY);
        if (IsWebtoonSettleConverged(WebtoonScroll.Offset.Y, clamped))
        {
            // Estable varios ticks seguidos → parar para no re-posicionar en vano.
            if (++_webtoonSettleStableTicks >= 3) StopWebtoonSettle();
            return;
        }
        _webtoonSettleStableTicks = 0;
        WebtoonScroll.Offset = new Vector(WebtoonScroll.Offset.X, clamped);
    }

    // Devuelve el offset de scroll que deja el border objetivo en el borde superior
    // del viewport según el layout real (con StackPanel el border está materializado;
    // null si no está disponible).
    private double? GetWebtoonTargetOffsetY(int targetIndex)
    {
        foreach (var b in WebtoonItems.GetVisualDescendants().OfType<Border>())
        {
            if (b.DataContext is WebtoonPageViewModel page && page.Index == targetIndex)
            {
                var pt = b.TranslatePoint(new Point(0, 0), WebtoonScroll);
                return pt is null ? null : Math.Max(0, WebtoonScroll.Offset.Y + pt.Value.Y);
            }
        }
        return null;
    }

    // Condición pura de parada: converge cuando el offset actual está a menos de
    // tolerance del objetivo (evita correcciones visibles una vez estabilizado).
    internal static bool IsWebtoonSettleConverged(double currentY, double targetY, double tolerance = 1.0)
        => Math.Abs(targetY - currentY) < tolerance;

    private void ApplyWebtoonOffsetForTarget(int targetIndex)
    {
        if (_vm is null) return;
        int n = Math.Clamp(targetIndex, 0, _vm.WebtoonPages.Count);
        var heights = new double[n];
        for (int i = 0; i < n; i++) heights[i] = _vm.WebtoonPages[i].EstimatedHeight;
        double y = ComputeWebtoonOffsetY(heights, targetIndex, _vm.ZoomFactor);
        double maxY = Math.Max(0, WebtoonScroll.Extent.Height - WebtoonScroll.Viewport.Height);
        WebtoonScroll.Offset = new Vector(WebtoonScroll.Offset.X, Math.Clamp(y, 0, maxY));
    }

    // COMP-03: offset = suma de alturas estimadas de las páginas previas (+ huecos) × zoom.
    internal static double ComputeWebtoonOffsetY(
        IReadOnlyList<double> pageHeights, int targetIndex, double zoom,
        double itemGap = 4.0, double topMargin = 8.0)
    {
        double sum = 0;
        int n = Math.Clamp(targetIndex, 0, pageHeights.Count);
        for (int i = 0; i < n; i++) sum += pageHeights[i] + itemGap;
        return Math.Max(0, (sum + topMargin) * zoom);
    }

    public void ScrollWebtoonToEdge(bool toEnd)
    {
        if (_vm is null || !_vm.IsWebtoonMode) return;
        StopWebtoonSettle();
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
        StopWebtoonSettle(); // cualquier desplazamiento manual (teclado/rueda) cancela el asentamiento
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
        StopWebtoonSettle(); // COMP-03: scroll manual cancela el asentamiento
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

    private void ThumbSplitter_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _isResizingThumbs = false;
    }

    private void WebtoonPage_ViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        if (_vm is null || !_vm.IsWebtoonMode) return;
        if (sender is Border { DataContext: WebtoonPageViewModel page } &&
            e.EffectiveViewport.Height > 0)
        {
            _vm.EnsureWebtoonRangeLoaded(page.Index, ahead: 2);
            if (!_isSyncingWebtoonPage && e.EffectiveViewport.Y >= -100 && e.EffectiveViewport.Y < 400)
                _vm.NotifyWebtoonCurrentPage(page.Index);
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
            ProgressBarControl.SetCurrentValue(Avalonia.Controls.Primitives.RangeBase.ValueProperty, _vm.ProgressPercent);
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

        string pageText = $"{_scrubTargetIndex + 1} / {_vm.TotalPages}";
        string? chapter = _vm.GetChapterNameForPage(_scrubTargetIndex);
        string chapterText = chapter ?? "";
        // COMP-07: solo marcar el tooltip para re-medir cuando su texto cambia.
        if (ScrubPageText.Text != pageText || ScrubChapterText.Text != chapterText)
        {
            ScrubPageText.Text = pageText;
            ScrubChapterText.Text = chapterText;
            ScrubChapterText.IsVisible = !string.IsNullOrEmpty(chapterText);
            _scrubTooltipWidthDirty = true;
        }

        if (updateBar)
        {
            ProgressBarControl.SetCurrentValue(Avalonia.Controls.Primitives.RangeBase.ValueProperty, ratio * 100.0);
        }

        // Posicionar el tirador circular sobre la barra (en el punto arrastrado o en el progreso actual durante hover)
        double thumbRatio = updateBar ? ratio : (_vm.ProgressPercent / 100.0);
        double thumbX = Math.Clamp(thumbRatio * w - ProgressThumb.Width / 2.0, 0, Math.Max(0, w - ProgressThumb.Width));
        if (ProgressThumb.RenderTransform is TranslateTransform thumbTt)
            thumbTt.X = thumbX;

        // Posicionar el tooltip centrado encima del cursor y acotado a los bordes de ReaderView
        // COMP-07: el ancho solo se re-mide cuando cambió el texto (antes: cada mouse-move).
        if (_scrubTooltipWidthDirty)
        {
            ScrubTooltip.InvalidateMeasure();
            ScrubTooltip.Measure(Size.Infinity);
            _scrubTooltipWidth = ScrubTooltip.DesiredSize.Width;
            _scrubTooltipWidthDirty = false;
        }
        double tipW = _scrubTooltipWidth;
        var originInRoot = ProgressTrack.TranslatePoint(new Point(clampedX, 0), this);
        if (originInRoot.HasValue && ScrubTooltip.RenderTransform is TranslateTransform tipTt)
        {
            double maxTipX = Math.Max(8, Bounds.Width - tipW - 8);
            tipTt.X = Math.Clamp(originInRoot.Value.X - tipW / 2.0, 8, maxTipX);
        }
    }

    private bool _isDraggingOcr;
    private Point _ocrDragStart;
    private bool _isPanningOcrMiddle;
    private Point _ocrPanStart;

    private void PageInputBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _vm is not null)
        {
            _vm.JumpToPageText(PageInputBox.Text);
            FocusReadingSurface();
            e.Handled = true;
        }
    }

    private void OcrOverlay_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null) return;
        var props = e.GetCurrentPoint(OcrSelectionOverlay).Properties;
        if (props.IsRightButtonPressed)
        {
            _isDraggingOcr = false;
            OcrSelectionRect.IsVisible = false;
            _vm.CancelOcrSelection();
            e.Handled = true;
            return;
        }

        if (props.IsMiddleButtonPressed)
        {
            _isPanningOcrMiddle = true;
            _ocrPanStart = e.GetPosition(OcrSelectionOverlay);
            e.Pointer.Capture(OcrSelectionOverlay);
            e.Handled = true;
            return;
        }

        if (!props.IsLeftButtonPressed) return;
        _isDraggingOcr = true;
        _ocrDragStart = e.GetPosition(OcrSelectionOverlay);
        e.Pointer.Capture(OcrSelectionOverlay);
        UpdateOcrSelectionRect(_ocrDragStart, _ocrDragStart);
        OcrSelectionRect.IsVisible = true;
        e.Handled = true;
    }


    private void OcrOverlay_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (_isPanningOcrMiddle)
        {
            var pos = e.GetPosition(OcrSelectionOverlay);
            double dx = pos.X - _ocrPanStart.X;
            double dy = pos.Y - _ocrPanStart.Y;
            if (_vm?.IsWebtoonMode == true)
            {
                _hasSmoothWebtoonTarget = false;
                double maxX = Math.Max(0, WebtoonScroll.Extent.Width - WebtoonScroll.Viewport.Width);
                double maxY = Math.Max(0, WebtoonScroll.Extent.Height - WebtoonScroll.Viewport.Height);
                WebtoonScroll.Offset = new Vector(
                    Math.Clamp(WebtoonScroll.Offset.X - dx, 0, maxX),
                    Math.Clamp(WebtoonScroll.Offset.Y - dy, 0, maxY));
            }
            else
            {
                CanvasControl?.NudgePan(dx, dy);
            }
            _ocrPanStart = pos;
            e.Handled = true;
            return;
        }

        if (!_isDraggingOcr) return;
        UpdateOcrSelectionRect(_ocrDragStart, e.GetPosition(OcrSelectionOverlay));
    }

    private async void OcrOverlay_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_isPanningOcrMiddle)
        {
            _isPanningOcrMiddle = false;
            e.Pointer.Capture(null);
            e.Handled = true;
            return;
        }

        if (!_isDraggingOcr) return;
        _isDraggingOcr = false;
        e.Pointer.Capture(null);
        OcrSelectionRect.IsVisible = false;

        var endPt = e.GetPosition(OcrSelectionOverlay);
        var screenRect = MakeNormalizedRect(_ocrDragStart, endPt);
        if (_vm is null || screenRect.Width < 6 || screenRect.Height < 6)
            return;

        SkiaSharp.SKBitmap? crop = null;
        bool cropTransferred = false;
        try
        {
            if (!_vm.IsWebtoonMode)
            {
                var topLeftInCanvas = OcrSelectionOverlay.TranslatePoint(screenRect.TopLeft, CanvasControl);
                if (topLeftInCanvas.HasValue)
                {
                    var canvasRect = new Rect(topLeftInCanvas.Value, screenRect.Size);
                    crop = await CanvasControl.CaptureRegionAtOriginalResolutionAsync(canvasRect);
                }
            }
            else
            {
                crop = await CaptureWebtoonRegionAsync(screenRect);
            }

            if (crop is not null)
            {
                var vm = _vm;
                if (vm is null)
                {
                    crop.Dispose();
                    return;
                }
                cropTransferred = true;
                await vm.ProcessOcrCropAsync(crop);
            }
        }
        catch (Exception ex)
        {
            if (!cropTransferred)
                crop?.Dispose();
            _vm?.ReportOcrError(ex);
        }
    }

    private void OcrOverlay_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _isDraggingOcr = false;
        _isPanningOcrMiddle = false;
        OcrSelectionRect.IsVisible = false;
    }

    private void OcrOverlay_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_vm is null) return;

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            if (_vm.IsWebtoonMode)
            {
                if (e.Delta.Y > 0) _vm.ZoomIn();
                else if (e.Delta.Y < 0) _vm.ZoomOut();
                e.Handled = true;
                return;
            }

            // Mantener Ctrl+ruedecilla activo para zoom durante la selección OCR.
            // El overlay captura el puntero, por lo que reenviamos el zoom al canvas.
            double oldZoom = _vm.ZoomFactor;
            double factor = e.Delta.Y > 0 ? 1.1 : 0.9;
            double nextZoom = Math.Clamp(oldZoom * factor, 0.25, 4.0);
            if (Math.Abs(nextZoom - oldZoom) > 0.001 &&
                CanvasControl.Bounds.Width > 0 && CanvasControl.Bounds.Height > 0)
            {
                var pos = e.GetPosition(CanvasControl);
                _vm.ZoomFactor = nextZoom;
                CanvasControl.ZoomAtPoint(pos, oldZoom, nextZoom);
                _vm.ShowHud(_vm.Loc.Translate("hud.zoom", ("pct", Math.Round(nextZoom * 100))));
            }
            e.Handled = true;
            return;
        }

        if (_vm.IsWebtoonMode)
        {
            _hasSmoothWebtoonTarget = false;
            double maxY = Math.Max(0, WebtoonScroll.Extent.Height - WebtoonScroll.Viewport.Height);
            WebtoonScroll.Offset = new Vector(
                WebtoonScroll.Offset.X,
                Math.Clamp(WebtoonScroll.Offset.Y - e.Delta.Y * 60.0, 0, maxY));
            e.Handled = true;
        }
    }
    private void UpdateOcrSelectionRect(Point a, Point b)
    {
        var r = MakeNormalizedRect(a, b);
        Canvas.SetLeft(OcrSelectionRect, r.X);
        Canvas.SetTop(OcrSelectionRect, r.Y);
        OcrSelectionRect.Width = r.Width;
        OcrSelectionRect.Height = r.Height;
    }

    private static Rect MakeNormalizedRect(Point a, Point b)
    {
        double x = Math.Min(a.X, b.X);
        double y = Math.Min(a.Y, b.Y);
        double w = Math.Abs(b.X - a.X);
        double h = Math.Abs(b.Y - a.Y);
        return new Rect(x, y, w, h);
    }

    internal static Rect ComputeProjectedRect(Point topLeft, Point bottomRight)
    {
        double left = Math.Min(topLeft.X, bottomRight.X);
        double top = Math.Min(topLeft.Y, bottomRight.Y);
        double right = Math.Max(topLeft.X, bottomRight.X);
        double bottom = Math.Max(topLeft.Y, bottomRight.Y);
        return new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    private async Task<SkiaSharp.SKBitmap?> CaptureWebtoonRegionAsync(Rect overlayRect)
    {
        if (_vm is null) return null;

        var hits = new List<(int PageIndex, Rect OverlayIntersection, Rect ImageBounds)>();
        foreach (var b in WebtoonItems.GetVisualDescendants().OfType<Border>())
        {
            if (b.DataContext is not WebtoonPageViewModel page) continue;
            var img = b.GetVisualDescendants().OfType<Controls.WebtoonPageControl>().FirstOrDefault();
            if (img is null || img.Bounds.Width <= 0 || img.Bounds.Height <= 0) continue;

            var topLeft = img.TranslatePoint(new Point(0, 0), OcrSelectionOverlay);
            var bottomRight = img.TranslatePoint(new Point(img.Bounds.Width, img.Bounds.Height), OcrSelectionOverlay);
            if (!topLeft.HasValue || !bottomRight.HasValue) continue;

            var imgRectInOverlay = ComputeProjectedRect(topLeft.Value, bottomRight.Value);
            if (imgRectInOverlay.Width <= 0 || imgRectInOverlay.Height <= 0) continue;

            var inter = imgRectInOverlay.Intersect(overlayRect);
            if (inter.Width >= 2 && inter.Height >= 2)
                hits.Add((page.Index, inter, imgRectInOverlay));
        }

        if (hits.Count == 0) return null;

        // Compute scale from first hit to output native 1:1 resolution
        var first = hits[0];
        var firstShared = await _vm.GetWebtoonPageBitmapAsync(first.PageIndex);
        try
        {
            if (firstShared?.Bitmap is null) return null;
            double scale = first.ImageBounds.Width / firstShared.Bitmap.Width;
            if (scale <= 0) return null;

            var (destW, destH, downscale) = Controls.ComicCanvasControl.ComputeOcrCaptureDimensions(
                overlayRect.Width / scale,
                overlayRect.Height / scale);

            // PERF-03: prefiere las refs en UI (consultas baratas a la caché de
            // páginas) y rasteriza en background, sin asignar ni dibujar en el hilo UI.
            var prepared = new List<(LupasReader.Models.SharedBitmap Shared, SkiaSharp.SKRect Src, SkiaSharp.SKRect Dst)>();
            try
            {
                foreach (var hit in hits)
                {
                    var shared = hit.PageIndex == first.PageIndex && firstShared.TryAddRef()
                        ? firstShared
                        : await _vm.GetWebtoonPageBitmapAsync(hit.PageIndex);
                    if (shared is null) continue;
                    var bmp = shared.Bitmap;
                    if (bmp is null || bmp.IsNull)
                    {
                        shared.Release();
                        continue;
                    }

                    double pageScaleX = bmp.Width / hit.ImageBounds.Width;
                    double pageScaleY = bmp.Height / hit.ImageBounds.Height;

                    var srcRect = new SkiaSharp.SKRect(
                        (float)((hit.OverlayIntersection.X - hit.ImageBounds.X) * pageScaleX),
                        (float)((hit.OverlayIntersection.Y - hit.ImageBounds.Y) * pageScaleY),
                        (float)((hit.OverlayIntersection.Right - hit.ImageBounds.X) * pageScaleX),
                        (float)((hit.OverlayIntersection.Bottom - hit.ImageBounds.Y) * pageScaleY));

                    var dstRect = new SkiaSharp.SKRect(
                        (float)((hit.OverlayIntersection.X - overlayRect.X) / scale),
                        (float)((hit.OverlayIntersection.Y - overlayRect.Y) / scale),
                        (float)((hit.OverlayIntersection.Right - overlayRect.X) / scale),
                        (float)((hit.OverlayIntersection.Bottom - overlayRect.Y) / scale));

                    prepared.Add((shared, srcRect, dstRect));
                }

                var previewOriginal = _vm.IsPreviewOriginal;
                var brightness = _vm.Brightness;
                var contrast = _vm.Contrast;
                var sharp = _vm.Sharp;
                var gamma = _vm.Gamma;
                var blackLevel = _vm.BlackLevel;
                var exposure = _vm.Exposure;
                var tempOriginal = _vm.TempOriginal;
                var tempIntended = _vm.TempIntended;
                var saturation = _vm.Saturation;
                var grayscaleCleanFilter = _vm.GrayscaleCleanFilter;
                var warmPaperFilter = _vm.WarmPaperFilter;
                var invertColorsFilter = _vm.InvertColorsFilter;

                return await Task.Run(() =>
                {
                    var result = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(destW, destH, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul));
                    try
                    {
                        using var canvas = new SkiaSharp.SKCanvas(result);
                        canvas.Clear(SkiaSharp.SKColors.White);
                        if (downscale < 1.0)
                            canvas.Scale((float)downscale);

                        using var paintScope = Controls.ComicCanvasControl.CreateFilteredPaintScope(
                            previewOriginal, brightness, contrast, sharp, gamma,
                            blackLevel, exposure, tempOriginal, tempIntended, saturation,
                            grayscaleCleanFilter, warmPaperFilter, invertColorsFilter);
                        var sampling = new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear, SkiaSharp.SKMipmapMode.Linear);
                        foreach (var (shared, srcRect, dstRect) in prepared)
                        {
                            var bmp = shared.Bitmap;
                            if (bmp is null || bmp.IsNull) continue;
                            using var skImg = SkiaSharp.SKImage.FromBitmap(bmp);
                            if (skImg is not null)
                                canvas.DrawImage(skImg, srcRect, dstRect, sampling, paintScope.Paint);
                        }

                        canvas.Flush();
                        return result;
                    }
                    catch
                    {
                        result.Dispose();
                        throw;
                    }
                });
            }
            finally
            {
                foreach (var (shared, _, _) in prepared)
                    shared.Release();
            }
        }
        finally
        {
            firstShared?.Release();
        }
    }

    private void OcrBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _vm?.CloseOcrResult();
    }

    private void OcrDialog_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }

    private async void OcrCopyBtn_Click(object? sender, RoutedEventArgs e)
    {
        var vm = _vm;
        if (vm is null || string.IsNullOrWhiteSpace(vm.OcrResultText)) return;
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } cb)
            {
                await cb.SetTextAsync(vm.OcrResultText);
                vm.ShowHud(vm.Loc["ocr.copied"], force: true);
            }
        }
        catch (Exception ex)
        {
            vm.LogService?.Warn("Clipboard", "Failed copying OCR text", ex);
            vm.ShowHud(ex.Message, force: true);
        }
    }

    private void OcrTranslateBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || string.IsNullOrWhiteSpace(_vm.OcrResultText)) return;

        var googleItem = new MenuItem { Header = _vm.Loc["epub.translateGoogle"] };
        googleItem.Click += (_, _) => _vm.OpenOcrTranslation("google");

        var deeplItem = new MenuItem { Header = _vm.Loc["epub.translateDeepL"] };
        deeplItem.Click += (_, _) => _vm.OpenOcrTranslation("deepl");

        var bingItem = new MenuItem { Header = _vm.Loc["epub.translateBing"] };
        bingItem.Click += (_, _) => _vm.OpenOcrTranslation("bing");

        var menu = new ContextMenu
        {
            Items = { googleItem, deeplItem, bingItem }
        };
        menu.Open(OcrTranslateBtn);
    }

    private readonly TranslateTransform _guidedOptionsTransform = new();
    private bool _isDraggingGuidedOptions;
    private Point _guidedDragStartPointer;
    private Point _guidedDragStartOffset;

    private void GuidedOptionsHeader_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _isDraggingGuidedOptions = true;
        _guidedDragStartPointer = e.GetPosition(this);
        _guidedDragStartOffset = new Point(_guidedOptionsTransform.X, _guidedOptionsTransform.Y);
        e.Pointer.Capture(GuidedOptionsHeader);
        e.Handled = true;
    }

    private void GuidedOptionsHeader_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDraggingGuidedOptions) return;
        var pos = e.GetPosition(this);
        var (cx, cy) = ClampPanelTransform(
            Bounds,
            GuidedOptionsPanel.Bounds,
            _guidedDragStartOffset.X + (pos.X - _guidedDragStartPointer.X),
            _guidedDragStartOffset.Y + (pos.Y - _guidedDragStartPointer.Y));
        _guidedOptionsTransform.X = cx;
        _guidedOptionsTransform.Y = cy;
    }

    private void GuidedOptionsHeader_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDraggingGuidedOptions) return;
        _isDraggingGuidedOptions = false;
        e.Pointer.Capture(null);
    }

    private void GuidedOptionsHeader_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _isDraggingGuidedOptions = false;
    }

    private readonly TranslateTransform _ocrDialogTransform = new();
    private bool _isDraggingOcrDialog;
    private Point _ocrDialogDragStartPointer;
    private Point _ocrDialogDragStartOffset;
    private bool _isResizingOcrDialog;
    private string _ocrDialogResizeDir = "";
    private Point _ocrDialogResizeStartPointer;
    private Size _ocrDialogResizeStartSize;
    private Point _ocrDialogResizeStartOffset;
    private double? _ocrDialogHeightBeforeConfig;

    private double ComputeOcrDialogMinHeight()
    {
        double h = 340;
        if (_vm?.ShowOcrLocalTranslation == true)
        {
            h += 90;
            if (_vm.IsOcrTranslationNllbSelected)
                h += 40;
        }
        if (_vm?.IsOcrTtsConfigOpen == true)
            h += 360;

        double maxH = Bounds.Height > 0 ? Math.Max(300, Bounds.Height - 24) : 900;
        return Math.Min(h, maxH);
    }

    private void EnsureOcrDialogHeightConstraints()
    {
        double minH = ComputeOcrDialogMinHeight();
        double maxH = Bounds.Height > 0 ? Math.Max(minH, Bounds.Height - 24) : 900;
        OcrDialogPanel.MinHeight = minH;

        double curH = double.IsNaN(OcrDialogPanel.Height) ? OcrDialogPanel.Bounds.Height : OcrDialogPanel.Height;
        if (curH <= 0) curH = 400;
        if (curH < minH)
        {
            double newH = Math.Min(maxH, minH);
            OcrDialogPanel.Height = newH;
            if (Bounds.Height > 0)
            {
                double maxOffset = Math.Max(0, (Bounds.Height - newH) / 2.0 - 12);
                _ocrDialogTransform.Y = Math.Clamp(_ocrDialogTransform.Y, -maxOffset, maxOffset);
            }
        }
    }

    private void UpdateOcrDialogHeightForTtsConfig(bool isOpen)
    {
        double minH = ComputeOcrDialogMinHeight();
        double maxH = Math.Max(minH, Bounds.Height > 0 ? Bounds.Height - 24 : 900);
        OcrDialogPanel.MinHeight = minH;

        double curH = double.IsNaN(OcrDialogPanel.Height) ? OcrDialogPanel.Bounds.Height : OcrDialogPanel.Height;
        if (curH <= 0) curH = 400;

        if (isOpen)
        {
            _ocrDialogHeightBeforeConfig ??= curH;
            double newH = Math.Min(maxH, Math.Max(minH, curH + 380));
            OcrDialogPanel.Height = newH;

            if (Bounds.Height > 0)
            {
                double maxOffset = Math.Max(0, (Bounds.Height - newH) / 2.0 - 12);
                _ocrDialogTransform.Y = Math.Clamp(_ocrDialogTransform.Y, -maxOffset, maxOffset);
            }
        }
        else if (_ocrDialogHeightBeforeConfig.HasValue)
        {
            OcrDialogPanel.Height = Math.Clamp(_ocrDialogHeightBeforeConfig.Value, minH, maxH);
            _ocrDialogHeightBeforeConfig = null;
        }
    }

    private void UpdateOcrTextGridLayout()
    {
        if (OcrTextGrid.ColumnDefinitions.Count < 3) return;
        if (_vm?.ShowOcrLocalTranslation == true)
        {
            OcrTextGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            OcrTextGrid.ColumnDefinitions[0].MinWidth = 140;
            OcrTextGrid.ColumnDefinitions[1].Width = new GridLength(8);
            OcrTextGrid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
            OcrTextGrid.ColumnDefinitions[2].MinWidth = 140;
        }
        else
        {
            OcrTextGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            OcrTextGrid.ColumnDefinitions[0].MinWidth = 0;
            OcrTextGrid.ColumnDefinitions[1].Width = new GridLength(0);
            OcrTextGrid.ColumnDefinitions[2].Width = new GridLength(0);
            OcrTextGrid.ColumnDefinitions[2].MinWidth = 0;
        }
    }

    private void OcrDialogHeader_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _isDraggingOcrDialog = true;
        _ocrDialogDragStartPointer = e.GetPosition(this);
        _ocrDialogDragStartOffset = new Point(_ocrDialogTransform.X, _ocrDialogTransform.Y);
        e.Pointer.Capture(OcrDialogHeader);
        e.Handled = true;
    }

    private void OcrDialogHeader_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDraggingOcrDialog) return;
        var pos = e.GetPosition(this);
        var (cx, cy) = ClampPanelTransform(
            Bounds,
            OcrDialogPanel.Bounds,
            _ocrDialogDragStartOffset.X + (pos.X - _ocrDialogDragStartPointer.X),
            _ocrDialogDragStartOffset.Y + (pos.Y - _ocrDialogDragStartPointer.Y));
        _ocrDialogTransform.X = cx;
        _ocrDialogTransform.Y = cy;
    }

    private void OcrDialogHeader_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDraggingOcrDialog) return;
        _isDraggingOcrDialog = false;
        e.Pointer.Capture(null);
    }

    private void OcrDialogHeader_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _isDraggingOcrDialog = false;
    }

    private void OcrDialogResize_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (sender is not Control handle) return;
        _isResizingOcrDialog = true;
        _ocrDialogResizeDir = handle.Tag?.ToString() ?? "SE";
        _ocrDialogResizeStartPointer = e.GetPosition(this);
        double curW = double.IsNaN(OcrDialogPanel.Width) ? OcrDialogPanel.Bounds.Width : OcrDialogPanel.Width;
        double curH = double.IsNaN(OcrDialogPanel.Height) ? OcrDialogPanel.Bounds.Height : OcrDialogPanel.Height;
        _ocrDialogResizeStartSize = new Size(curW, curH);
        _ocrDialogResizeStartOffset = new Point(_ocrDialogTransform.X, _ocrDialogTransform.Y);
        e.Pointer.Capture(handle);
        e.Handled = true;
    }

    private void OcrDialogResize_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isResizingOcrDialog) return;
        var pos = e.GetPosition(this);
        double dx = pos.X - _ocrDialogResizeStartPointer.X;
        double dy = pos.Y - _ocrDialogResizeStartPointer.Y;

        double maxW = Math.Max(OcrDialogPanel.MinWidth, Bounds.Width > 0 ? Bounds.Width - 24 : 1200);
        double maxH = Math.Max(OcrDialogPanel.MinHeight, Bounds.Height > 0 ? Bounds.Height - 24 : 900);

        if (_ocrDialogResizeDir.Contains('E', StringComparison.Ordinal))
        {
            double newW = Math.Clamp(_ocrDialogResizeStartSize.Width + dx, OcrDialogPanel.MinWidth, maxW);
            double appliedDx = newW - _ocrDialogResizeStartSize.Width;
            OcrDialogPanel.Width = newW;
            _ocrDialogTransform.X = _ocrDialogResizeStartOffset.X + appliedDx / 2.0;
        }

        if (_ocrDialogResizeDir.Contains('S', StringComparison.Ordinal))
        {
            double newH = Math.Clamp(_ocrDialogResizeStartSize.Height + dy, OcrDialogPanel.MinHeight, maxH);
            double appliedDy = newH - _ocrDialogResizeStartSize.Height;
            OcrDialogPanel.Height = newH;
            _ocrDialogTransform.Y = _ocrDialogResizeStartOffset.Y + appliedDy / 2.0;
            _ocrDialogHeightBeforeConfig = null;
        }
    }

    private void OcrDialogResize_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isResizingOcrDialog) return;
        _isResizingOcrDialog = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void OcrDialogResize_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _isResizingOcrDialog = false;
    }

    private readonly TranslateTransform _guidedPanelTextTransform = new();
    private bool _isDraggingGuidedPanelText;
    private Point _guidedPanelTextDragStartPointer;
    private Point _guidedPanelTextDragStartOffset;
    private bool _isResizingGuidedPanelText;
    private string _guidedPanelTextResizeDir = "";
    private Point _guidedPanelTextResizeStartPointer;
    private Size _guidedPanelTextResizeStartSize;
    private Point _guidedPanelTextResizeStartOffset;

    private void UpdateBusyCursor()
    {
        OcrDialogPanel.Cursor = _vm is { IsOcrTranslating: true }
            ? WaitCursor
            : Cursor.Default;
        GuidedPanelTextPanel.Cursor = _vm is { IsGuidedPanelTextLoading: true }
            ? WaitCursor
            : Cursor.Default;
    }

    private void UpdateGuidedPanelTextGridLayout()
    {
        if (GuidedPanelTextGrid.ColumnDefinitions.Count < 3) return;
        if (_vm?.ShowGuidedPanelTranslation == true)
        {
            GuidedPanelTextGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            GuidedPanelTextGrid.ColumnDefinitions[0].MinWidth = 120;
            GuidedPanelTextGrid.ColumnDefinitions[1].Width = new GridLength(8);
            GuidedPanelTextGrid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
            GuidedPanelTextGrid.ColumnDefinitions[2].MinWidth = 120;
        }
        else
        {
            GuidedPanelTextGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            GuidedPanelTextGrid.ColumnDefinitions[0].MinWidth = 0;
            GuidedPanelTextGrid.ColumnDefinitions[1].Width = new GridLength(0);
            GuidedPanelTextGrid.ColumnDefinitions[2].Width = new GridLength(0);
            GuidedPanelTextGrid.ColumnDefinitions[2].MinWidth = 0;
        }
    }

    private void GuidedPanelTextHeader_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.Source is Control c && c.FindAncestorOfType<Button>() is not null) return;
        _isDraggingGuidedPanelText = true;
        _guidedPanelTextDragStartPointer = e.GetPosition(this);
        _guidedPanelTextDragStartOffset = new Point(_guidedPanelTextTransform.X, _guidedPanelTextTransform.Y);
        e.Pointer.Capture(GuidedPanelTextHeader);
        e.Handled = true;
    }

    private void GuidedPanelTextHeader_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDraggingGuidedPanelText) return;
        var pos = e.GetPosition(this);
        var (cx, cy) = ClampPanelTransform(
            Bounds,
            GuidedPanelTextPanel.Bounds,
            _guidedPanelTextDragStartOffset.X + (pos.X - _guidedPanelTextDragStartPointer.X),
            _guidedPanelTextDragStartOffset.Y + (pos.Y - _guidedPanelTextDragStartPointer.Y));
        _guidedPanelTextTransform.X = cx;
        _guidedPanelTextTransform.Y = cy;
    }

    private void GuidedPanelTextHeader_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDraggingGuidedPanelText) return;
        _isDraggingGuidedPanelText = false;
        e.Pointer.Capture(null);
    }

    private void GuidedPanelTextHeader_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _isDraggingGuidedPanelText = false;
    }

    private void GuidedPanelTextResize_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (sender is not Control handle) return;
        _isResizingGuidedPanelText = true;
        _guidedPanelTextResizeDir = handle.Tag?.ToString() ?? "SE";
        _guidedPanelTextResizeStartPointer = e.GetPosition(this);
        double curW = double.IsNaN(GuidedPanelTextPanel.Width) ? GuidedPanelTextPanel.Bounds.Width : GuidedPanelTextPanel.Width;
        double curH = double.IsNaN(GuidedPanelTextPanel.Height) ? GuidedPanelTextPanel.Bounds.Height : GuidedPanelTextPanel.Height;
        _guidedPanelTextResizeStartSize = new Size(curW, curH);
        _guidedPanelTextResizeStartOffset = new Point(_guidedPanelTextTransform.X, _guidedPanelTextTransform.Y);
        e.Pointer.Capture(handle);
        e.Handled = true;
    }

    private void GuidedPanelTextResize_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isResizingGuidedPanelText) return;
        var pos = e.GetPosition(this);
        double dx = pos.X - _guidedPanelTextResizeStartPointer.X;
        double dy = pos.Y - _guidedPanelTextResizeStartPointer.Y;

        double maxW = Math.Max(GuidedPanelTextPanel.MinWidth, Bounds.Width > 0 ? Bounds.Width - 24 : 1200);
        double maxH = Math.Max(GuidedPanelTextPanel.MinHeight, Bounds.Height > 0 ? Bounds.Height - 24 : 900);

        if (_guidedPanelTextResizeDir.Contains('E', StringComparison.Ordinal))
        {
            GuidedPanelTextPanel.Width = Math.Clamp(_guidedPanelTextResizeStartSize.Width + dx, GuidedPanelTextPanel.MinWidth, maxW);
        }

        if (_guidedPanelTextResizeDir.Contains('S', StringComparison.Ordinal))
        {
            // GuidedPanelTextPanel is bottom-anchored, so dragging bottom edge shifts Y down by dy while changing Height
            double newH = Math.Clamp(_guidedPanelTextResizeStartSize.Height + dy, GuidedPanelTextPanel.MinHeight, maxH);
            double appliedDy = newH - _guidedPanelTextResizeStartSize.Height;
            GuidedPanelTextPanel.Height = newH;
            _guidedPanelTextTransform.Y = _guidedPanelTextResizeStartOffset.Y + appliedDy;
        }
    }

    private void GuidedPanelTextResize_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isResizingGuidedPanelText) return;
        _isResizingGuidedPanelText = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void GuidedPanelTextResize_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _isResizingGuidedPanelText = false;
    }

    private async void GuidedPanelCopyOriginal_Click(object? sender, RoutedEventArgs e)
    {
        var vm = _vm;
        if (vm is null || string.IsNullOrWhiteSpace(vm.GuidedPanelOcrText)) return;
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } cb)
            {
                await cb.SetTextAsync(vm.GuidedPanelOcrText);
                vm.ShowHud(vm.Loc["ocr.copied"], force: true);
            }
        }
        catch (Exception ex)
        {
            vm.LogService?.Warn("Clipboard", "Failed copying guided OCR text", ex);
            vm.ShowHud(ex.Message, force: true);
        }
    }

    private async void GuidedPanelCopyTranslated_Click(object? sender, RoutedEventArgs e)
    {
        var vm = _vm;
        if (vm is null || string.IsNullOrWhiteSpace(vm.GuidedPanelTranslatedText)) return;
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } cb)
            {
                await cb.SetTextAsync(vm.GuidedPanelTranslatedText);
                vm.ShowHud(vm.Loc["translation.copied"], force: true);
            }
        }
        catch (Exception ex)
        {
            vm.LogService?.Warn("Clipboard", "Failed copying guided translated text", ex);
            vm.ShowHud(ex.Message, force: true);
        }
    }

    private void CanvasControl_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_vm is not { IsSingleMode: true, IsGuidedViewActive: false, IsOcrSelectionActive: false, LeftBitmap: not null })
            return;

        var loc = _vm.Loc;

        var exportFiltered = new MenuItem { Header = loc["ctx.withFilters"] };
        exportFiltered.Click += (_, _) => _ = ExportCurrentPageAsync(withFilters: true);

        var exportOriginal = new MenuItem { Header = loc["ctx.original"] };
        exportOriginal.Click += (_, _) => _ = ExportCurrentPageAsync(withFilters: false);

        var exportSubmenu = new MenuItem
        {
            Header = loc["ctx.exportGroup"],
            Items = { exportFiltered, exportOriginal }
        };

        var copyFiltered = new MenuItem { Header = loc["ctx.withFilters"] };
        copyFiltered.Click += (_, _) => _ = CopyCurrentPageToClipboardAsync(withFilters: true);

        var copyOriginal = new MenuItem { Header = loc["ctx.original"] };
        copyOriginal.Click += (_, _) => _ = CopyCurrentPageToClipboardAsync(withFilters: false);

        var copySubmenu = new MenuItem
        {
            Header = loc["ctx.copyGroup"],
            Items = { copyFiltered, copyOriginal }
        };

        var menu = new ContextMenu
        {
            Items = { exportSubmenu, copySubmenu }
        };
        menu.Open(CanvasControl);
        e.Handled = true;
    }

    private async Task ExportCurrentPageAsync(bool withFilters)
    {
        var vm = _vm;
        if (vm is null) return;
        try
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel?.StorageProvider is null) return;

            using var bmp = await vm.GetCurrentPageBitmapForActionAsync(withFilters);
            if (bmp is null) return;

            string safeTitle = string.Concat(vm.ComicTitle.Split(Path.GetInvalidFileNameChars()));
            if (string.IsNullOrWhiteSpace(safeTitle)) safeTitle = "page";
            string suffix = withFilters ? "filtered" : "original";
            string suggestedName = $"{safeTitle}_p{vm.CurrentIndex + 1:D3}_{suffix}.png";

            var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = vm.Loc["ctx.exportGroup"],
                SuggestedFileName = suggestedName,
                DefaultExtension = "png",
                FileTypeChoices =
                [
                    new FilePickerFileType("PNG") { Patterns = ["*.png"] },
                    new FilePickerFileType("JPEG") { Patterns = ["*.jpg", "*.jpeg"] },
                    new FilePickerFileType("WebP") { Patterns = ["*.webp"] }
                ]
            });

            if (file is null) return;

            string ext = Path.GetExtension(file.Name).ToLowerInvariant();
            var fmt = ext switch
            {
                ".jpg" or ".jpeg" => SkiaSharp.SKEncodedImageFormat.Jpeg,
                ".webp" => SkiaSharp.SKEncodedImageFormat.Webp,
                _ => SkiaSharp.SKEncodedImageFormat.Png
            };
            int quality = fmt == SkiaSharp.SKEncodedImageFormat.Png ? 100 : 92;

            using var img = SkiaSharp.SKImage.FromBitmap(bmp);
            using var data = img?.Encode(fmt, quality);
            if (data is null) return;

            await using var stream = await file.OpenWriteAsync();
            data.SaveTo(stream);
            vm.ShowHud(vm.Loc["ctx.imageExported"], force: true);
        }
        catch (Exception ex)
        {
            vm.LogService?.Warn("ComicPageAction", "Failed exporting current page", ex);
            vm.ShowHud(ex.Message, force: true);
        }
    }

    private async Task CopyCurrentPageToClipboardAsync(bool withFilters)
    {
        var vm = _vm;
        if (vm is null) return;
        try
        {
            using var bmp = await vm.GetCurrentPageBitmapForActionAsync(withFilters);
            if (bmp is null) return;

            if (await PlatformService.CopyImageToClipboardAsync(bmp, TopLevel.GetTopLevel(this)))
                vm.ShowHud(vm.Loc["ctx.imageCopied"], force: true);
        }
        catch (Exception ex)
        {
            vm.LogService?.Warn("ComicPageAction", "Failed copying current page to clipboard", ex);
            vm.ShowHud(ex.Message, force: true);
        }
    }
}
