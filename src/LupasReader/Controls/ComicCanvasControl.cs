using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using LupasReader.Models;
using SkiaSharp;

namespace LupasReader.Controls;

public sealed class ComicCanvasControl : Control
{
    public static readonly StyledProperty<SharedBitmap?> LeftBitmapProperty =
        AvaloniaProperty.Register<ComicCanvasControl, SharedBitmap?>(nameof(LeftBitmap));

    public static readonly StyledProperty<SharedBitmap?> RightBitmapProperty =
        AvaloniaProperty.Register<ComicCanvasControl, SharedBitmap?>(nameof(RightBitmap));

    public static readonly StyledProperty<FitMode> FitModeProperty =
        AvaloniaProperty.Register<ComicCanvasControl, FitMode>(nameof(FitMode), FitMode.FitWidth);

    public static readonly StyledProperty<double> ZoomFactorProperty =
        AvaloniaProperty.Register<ComicCanvasControl, double>(nameof(ZoomFactor), 1.0);

    public static readonly StyledProperty<int> RotationProperty =
        AvaloniaProperty.Register<ComicCanvasControl, int>(nameof(Rotation), 0);

    public static readonly StyledProperty<int> BrightnessProperty =
        AvaloniaProperty.Register<ComicCanvasControl, int>(nameof(Brightness), 100);

    public static readonly StyledProperty<int> ContrastProperty =
        AvaloniaProperty.Register<ComicCanvasControl, int>(nameof(Contrast), 100);

    public static readonly StyledProperty<int> SharpProperty =
        AvaloniaProperty.Register<ComicCanvasControl, int>(nameof(Sharp), 0);

    public static readonly StyledProperty<int> GammaProperty =
        AvaloniaProperty.Register<ComicCanvasControl, int>(nameof(Gamma), 100);

    public static readonly StyledProperty<bool> WarmPaperProperty =
        AvaloniaProperty.Register<ComicCanvasControl, bool>(nameof(WarmPaper), false);

    public static readonly StyledProperty<bool> GrayscaleCleanProperty =
        AvaloniaProperty.Register<ComicCanvasControl, bool>(nameof(GrayscaleClean), false);

    public static readonly StyledProperty<bool> InvertColorsProperty =
        AvaloniaProperty.Register<ComicCanvasControl, bool>(nameof(InvertColors), false);

    public static readonly StyledProperty<bool> PreviewOriginalProperty =
        AvaloniaProperty.Register<ComicCanvasControl, bool>(nameof(PreviewOriginal), false);

    public static readonly StyledProperty<int> BlackLevelProperty =
        AvaloniaProperty.Register<ComicCanvasControl, int>(nameof(BlackLevel), 0);

    public static readonly StyledProperty<int> ExposureProperty =
        AvaloniaProperty.Register<ComicCanvasControl, int>(nameof(Exposure), 0);

    public static readonly StyledProperty<int> TempOriginalProperty =
        AvaloniaProperty.Register<ComicCanvasControl, int>(nameof(TempOriginal), 6500);

    public static readonly StyledProperty<int> TempIntendedProperty =
        AvaloniaProperty.Register<ComicCanvasControl, int>(nameof(TempIntended), 6500);

    public static readonly StyledProperty<int> SaturationProperty =
        AvaloniaProperty.Register<ComicCanvasControl, int>(nameof(Saturation), 100);

    public static readonly StyledProperty<bool> ClickToTurnPageProperty =
        AvaloniaProperty.Register<ComicCanvasControl, bool>(nameof(ClickToTurnPage), true);

    public static readonly StyledProperty<Color> ReaderBgColorProperty =
        AvaloniaProperty.Register<ComicCanvasControl, Color>(nameof(ReaderBgColor), Color.Parse("#0d0d16"));

    public static readonly StyledProperty<bool> MagnifierActiveProperty =
        AvaloniaProperty.Register<ComicCanvasControl, bool>(nameof(MagnifierActive), false);

    public static readonly StyledProperty<int> MagnifierSizeProperty =
        AvaloniaProperty.Register<ComicCanvasControl, int>(nameof(MagnifierSize), 220);

    public static readonly StyledProperty<double> MagnifierZoomProperty =
        AvaloniaProperty.Register<ComicCanvasControl, double>(nameof(MagnifierZoom), 2.5);

    public static readonly StyledProperty<bool> IsGuidedViewProperty =
        AvaloniaProperty.Register<ComicCanvasControl, bool>(nameof(IsGuidedView), false);

    public static readonly StyledProperty<SKRectI?> GuidedPanelRectProperty =
        AvaloniaProperty.Register<ComicCanvasControl, SKRectI?>(nameof(GuidedPanelRect), null);

    public static readonly StyledProperty<IReadOnlyList<SKRect>?> GuidedTextRectsProperty =
        AvaloniaProperty.Register<ComicCanvasControl, IReadOnlyList<SKRect>?>(nameof(GuidedTextRects), null);

    public static readonly StyledProperty<bool> GuidedTextHighlightEnabledProperty =
        AvaloniaProperty.Register<ComicCanvasControl, bool>(nameof(GuidedTextHighlightEnabled), true);

    public static readonly StyledProperty<Color> GuidedTextStrokeColorProperty =
        AvaloniaProperty.Register<ComicCanvasControl, Color>(nameof(GuidedTextStrokeColor), Color.FromRgb(0xB8, 0x9C, 0xF2));

    public static readonly StyledProperty<double> GuidedTextStrokeThicknessProperty =
        AvaloniaProperty.Register<ComicCanvasControl, double>(nameof(GuidedTextStrokeThickness), 2.0);

    public static readonly StyledProperty<bool> GuidedTextFillEnabledProperty =
        AvaloniaProperty.Register<ComicCanvasControl, bool>(nameof(GuidedTextFillEnabled), true);

    public static readonly StyledProperty<Color> GuidedTextFillColorProperty =
        AvaloniaProperty.Register<ComicCanvasControl, Color>(nameof(GuidedTextFillColor), Color.FromRgb(0x9D, 0x7D, 0xD9));

    public static readonly StyledProperty<int> GuidedTextFillOpacityProperty =
        AvaloniaProperty.Register<ComicCanvasControl, int>(nameof(GuidedTextFillOpacity), 22);

    public SharedBitmap? LeftBitmap
    {
        get => GetValue(LeftBitmapProperty);
        set => SetValue(LeftBitmapProperty, value);
    }

    public SharedBitmap? RightBitmap
    {
        get => GetValue(RightBitmapProperty);
        set => SetValue(RightBitmapProperty, value);
    }

    public FitMode FitMode
    {
        get => GetValue(FitModeProperty);
        set => SetValue(FitModeProperty, value);
    }

    public double ZoomFactor
    {
        get => GetValue(ZoomFactorProperty);
        set => SetValue(ZoomFactorProperty, value);
    }

    public int Rotation
    {
        get => GetValue(RotationProperty);
        set => SetValue(RotationProperty, value);
    }

    public int Brightness
    {
        get => GetValue(BrightnessProperty);
        set => SetValue(BrightnessProperty, value);
    }

    public int Contrast
    {
        get => GetValue(ContrastProperty);
        set => SetValue(ContrastProperty, value);
    }

    public int Sharp
    {
        get => GetValue(SharpProperty);
        set => SetValue(SharpProperty, value);
    }

    public int Gamma
    {
        get => GetValue(GammaProperty);
        set => SetValue(GammaProperty, value);
    }

    public bool WarmPaper
    {
        get => GetValue(WarmPaperProperty);
        set => SetValue(WarmPaperProperty, value);
    }

    public bool GrayscaleClean
    {
        get => GetValue(GrayscaleCleanProperty);
        set => SetValue(GrayscaleCleanProperty, value);
    }

    public bool InvertColors
    {
        get => GetValue(InvertColorsProperty);
        set => SetValue(InvertColorsProperty, value);
    }

    public bool PreviewOriginal
    {
        get => GetValue(PreviewOriginalProperty);
        set => SetValue(PreviewOriginalProperty, value);
    }

    public int BlackLevel
    {
        get => GetValue(BlackLevelProperty);
        set => SetValue(BlackLevelProperty, value);
    }

    public int Exposure
    {
        get => GetValue(ExposureProperty);
        set => SetValue(ExposureProperty, value);
    }

    public int TempOriginal
    {
        get => GetValue(TempOriginalProperty);
        set => SetValue(TempOriginalProperty, value);
    }

    public int TempIntended
    {
        get => GetValue(TempIntendedProperty);
        set => SetValue(TempIntendedProperty, value);
    }

    public int Saturation
    {
        get => GetValue(SaturationProperty);
        set => SetValue(SaturationProperty, value);
    }

    public bool ClickToTurnPage
    {
        get => GetValue(ClickToTurnPageProperty);
        set => SetValue(ClickToTurnPageProperty, value);
    }

    public Color ReaderBgColor
    {
        get => GetValue(ReaderBgColorProperty);
        set => SetValue(ReaderBgColorProperty, value);
    }

    public bool MagnifierActive
    {
        get => GetValue(MagnifierActiveProperty);
        set => SetValue(MagnifierActiveProperty, value);
    }

    public int MagnifierSize
    {
        get => GetValue(MagnifierSizeProperty);
        set => SetValue(MagnifierSizeProperty, value);
    }

    public double MagnifierZoom
    {
        get => GetValue(MagnifierZoomProperty);
        set => SetValue(MagnifierZoomProperty, value);
    }

    public bool IsGuidedView
    {
        get => GetValue(IsGuidedViewProperty);
        set => SetValue(IsGuidedViewProperty, value);
    }

    public SKRectI? GuidedPanelRect
    {
        get => GetValue(GuidedPanelRectProperty);
        set => SetValue(GuidedPanelRectProperty, value);
    }

    public IReadOnlyList<SKRect>? GuidedTextRects
    {
        get => GetValue(GuidedTextRectsProperty);
        set => SetValue(GuidedTextRectsProperty, value);
    }

    public bool GuidedTextHighlightEnabled
    {
        get => GetValue(GuidedTextHighlightEnabledProperty);
        set => SetValue(GuidedTextHighlightEnabledProperty, value);
    }

    public Color GuidedTextStrokeColor
    {
        get => GetValue(GuidedTextStrokeColorProperty);
        set => SetValue(GuidedTextStrokeColorProperty, value);
    }

    public double GuidedTextStrokeThickness
    {
        get => GetValue(GuidedTextStrokeThicknessProperty);
        set => SetValue(GuidedTextStrokeThicknessProperty, value);
    }

    public bool GuidedTextFillEnabled
    {
        get => GetValue(GuidedTextFillEnabledProperty);
        set => SetValue(GuidedTextFillEnabledProperty, value);
    }

    public Color GuidedTextFillColor
    {
        get => GetValue(GuidedTextFillColorProperty);
        set => SetValue(GuidedTextFillColorProperty, value);
    }

    public int GuidedTextFillOpacity
    {
        get => GetValue(GuidedTextFillOpacityProperty);
        set => SetValue(GuidedTextFillOpacityProperty, value);
    }

    public event Action<int>? PageClickTurnRequested;
    public event Action<int>? PageWheelTurnRequested;
    public event Action<int>? GuidedPanelWheelRequested;
    public event Action<double>? ZoomChanged;
    public event Action<int>? MagnifierSizeChanged;
    public event Action<double>? MagnifierZoomChanged;
    public event Action<double>? EffectiveScaleChanged;

    private static Cursor? _moveCursor;
    private static Cursor MoveCursor => _moveCursor ??= new(StandardCursorType.SizeAll);

    private double _panX;
    private double _panY;
    private bool _isPanning;
    private bool _panMoved;
    private bool _guidedClickPending;
    private Point _panStartPos;
    private double _panStartX;
    private double _panStartY;
    private Point _lastPointerPos = new(-1000, -1000);
    private int _lastReportedPercent = -1;

    private DispatcherTimer? _guidedAnimTimer;
    private bool _hasGuidedAnim;
    private double _animScale = 1.0;
    private double _animPanX;
    private double _animPanY;
    private double _animStartScale = 1.0;
    private double _animStartPanX;
    private double _animStartPanY;
    private double _animTargetScale = 1.0;
    private double _animTargetPanX;
    private double _animTargetPanY;
    private DateTime _animStartUtc;
    private static readonly TimeSpan GuidedAnimDuration = TimeSpan.FromMilliseconds(180);

    static ComicCanvasControl()
    {
        AffectsRender<ComicCanvasControl>(
            LeftBitmapProperty,
            RightBitmapProperty,
            FitModeProperty,
            ZoomFactorProperty,
            RotationProperty,
            BrightnessProperty,
            ContrastProperty,
            SharpProperty,
            GammaProperty,
            BlackLevelProperty,
            ExposureProperty,
            TempOriginalProperty,
            TempIntendedProperty,
            SaturationProperty,
            WarmPaperProperty,
            GrayscaleCleanProperty,
            InvertColorsProperty,
            PreviewOriginalProperty,
            ReaderBgColorProperty,
            MagnifierActiveProperty,
            MagnifierSizeProperty,
            MagnifierZoomProperty,
            IsGuidedViewProperty,
            GuidedPanelRectProperty,
            GuidedTextRectsProperty,
            GuidedTextHighlightEnabledProperty,
            GuidedTextStrokeColorProperty,
            GuidedTextStrokeThicknessProperty,
            GuidedTextFillEnabledProperty,
            GuidedTextFillColorProperty,
            GuidedTextFillOpacityProperty);
    }

    public ComicCanvasControl()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        bool isGeometric =
            change.Property == LeftBitmapProperty ||
            change.Property == RightBitmapProperty ||
            change.Property == ZoomFactorProperty ||
            change.Property == FitModeProperty ||
            change.Property == RotationProperty ||
            change.Property == BoundsProperty;

        if (change.Property == LeftBitmapProperty ||
            change.Property == RightBitmapProperty ||
            change.Property == FitModeProperty ||
            change.Property == RotationProperty)
        {
            _panX = 0;
            _panY = 0;
        }
        if (change.Property == IsGuidedViewProperty ||
            change.Property == GuidedPanelRectProperty ||
            change.Property == LeftBitmapProperty ||
            change.Property == RotationProperty ||
            change.Property == BoundsProperty)
        {
            UpdateGuidedAnimationTarget();
        }
        if (isGeometric)
            ClampPan();
    }

    public void ResetPan()
    {
        _panX = 0;
        _panY = 0;
        InvalidateVisual();
    }

    public void ZoomAtPoint(Point clickPos, double oldScale, double newScale)
    {
        if (oldScale <= 0 || newScale <= 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            ResetPan();
            return;
        }
        double dx = clickPos.X - Bounds.Width * 0.5;
        double dy = clickPos.Y - Bounds.Height * 0.5;
        double ratio = newScale / oldScale;
        _panX = dx - (dx - _panX) * ratio;
        _panY = dy - (dy - _panY) * ratio;
        ClampPan();
        InvalidateVisual();
    }

    public void NudgePan(double dx, double dy)
    {
        _panX += dx;
        _panY += dy;
        ClampPan();
        InvalidateVisual();
    }

    private (double Scale, double ContentW, double ContentH) ComputeLayout(Size viewport)
    {
        var left = LeftBitmap;
        var right = RightBitmap;
        if (left is null || left.Bitmap is null || viewport.Width <= 0 || viewport.Height <= 0)
            return (1.0, 0, 0);

        double wL = left.Width;
        double hL = left.Height;
        double wR = right is not null ? right.Width : 0;
        double hR = right is not null ? right.Height : 0;

        double totalW = wL + wR;
        double totalH = Math.Max(hL, hR);

        int rot = ((Rotation % 360) + 360) % 360;
        if (rot == 90 || rot == 270)
            (totalW, totalH) = (totalH, totalW);

        double baseScale = FitMode switch
        {
            FitMode.FitWidth => viewport.Width / Math.Max(1, totalW),
            FitMode.FitHeight => viewport.Height / Math.Max(1, totalH),
            FitMode.Original => 1.0,
            _ => viewport.Width / Math.Max(1, totalW)
        };

        double scale = baseScale * Math.Clamp(ZoomFactor, 0.25, 4.0);
        return (scale, totalW * scale, totalH * scale);
    }

    private void ClampPan()
    {
        if (IsGuidedView) return;
        var (_, cw, ch) = ComputeLayout(Bounds.Size);
        double maxPanX = Math.Max(0, (cw - Bounds.Width) / 2.0);
        double maxPanY = Math.Max(0, (ch - Bounds.Height) / 2.0);
        _panX = Math.Clamp(_panX, -maxPanX, maxPanX);
        _panY = Math.Clamp(_panY, -maxPanY, maxPanY);
    }

    private (double Scale, double PanX, double PanY)? ComputeGuidedTarget(Size viewport, SKRectI panel)
    {
        var left = LeftBitmap;
        if (left is null || left.Bitmap is null || viewport.Width <= 0 || viewport.Height <= 0)
            return null;

        double wL = left.Width;
        double hL = left.Height;
        double px = (panel.Left + panel.Width / 2.0) - wL / 2.0;
        double py = (panel.Top + panel.Height / 2.0) - hL / 2.0;
        double pw = Math.Max(1, panel.Width);
        double ph = Math.Max(1, panel.Height);

        int rot = ((Rotation % 360) + 360) % 360;
        switch (rot)
        {
            case 90:
                (px, py) = (-py, px);
                (pw, ph) = (ph, pw);
                break;
            case 180:
                (px, py) = (-px, -py);
                break;
            case 270:
                (px, py) = (py, -px);
                (pw, ph) = (ph, pw);
                break;
        }

        double targetScale = Math.Min((viewport.Width * 0.92) / pw, (viewport.Height * 0.92) / ph);
        double targetPanX = -px * targetScale;
        double targetPanY = -py * targetScale;
        return (targetScale, targetPanX, targetPanY);
    }

    private void UpdateGuidedAnimationTarget()
    {
        if (!IsGuidedView || GuidedPanelRect is not SKRectI panel)
        {
            _guidedAnimTimer?.Stop();
            _hasGuidedAnim = false;
            return;
        }

        var target = ComputeGuidedTarget(Bounds.Size, panel);
        if (target is null) return;

        var (tScale, tPanX, tPanY) = target.Value;
        if (!_hasGuidedAnim)
        {
            var (curScale, _, _) = ComputeLayout(Bounds.Size);
            _animStartScale = curScale;
            _animStartPanX = _panX;
            _animStartPanY = _panY;
            _animScale = curScale;
            _animPanX = _panX;
            _animPanY = _panY;
            _hasGuidedAnim = true;
        }
        else
        {
            _animStartScale = _animScale;
            _animStartPanX = _animPanX;
            _animStartPanY = _animPanY;
        }

        _animTargetScale = tScale;
        _animTargetPanX = tPanX;
        _animTargetPanY = tPanY;
        _animStartUtc = DateTime.UtcNow;

        if (_guidedAnimTimer is null)
        {
            _guidedAnimTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _guidedAnimTimer.Tick += (_, _) => StepGuidedAnimation();
        }
        _guidedAnimTimer.Start();
    }

    private void StepGuidedAnimation()
    {
        double t = (DateTime.UtcNow - _animStartUtc).TotalMilliseconds / GuidedAnimDuration.TotalMilliseconds;
        if (t >= 1.0)
        {
            _animScale = _animTargetScale;
            _animPanX = _animTargetPanX;
            _animPanY = _animTargetPanY;
            _guidedAnimTimer?.Stop();
        }
        else
        {
            double ease = 1.0 - Math.Pow(1.0 - Math.Clamp(t, 0, 1), 3);
            _animScale = _animStartScale + (_animTargetScale - _animStartScale) * ease;
            _animPanX = _animStartPanX + (_animTargetPanX - _animStartPanX) * ease;
            _animPanY = _animStartPanY + (_animTargetPanY - _animStartPanY) * ease;
        }
        InvalidateVisual();
    }

    internal bool IsGuidedAnimTimerRunningForTest => _guidedAnimTimer?.IsEnabled == true;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (IsGuidedView && GuidedPanelRect is not null)
            UpdateGuidedAnimationTarget();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _guidedAnimTimer?.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _lastPointerPos = new Point(-1000, -1000);
        if (MagnifierActive)
            InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var pt = e.GetCurrentPoint(this);
        _lastPointerPos = pt.Position;

        if (IsGuidedView)
        {
            _guidedClickPending = pt.Properties.IsLeftButtonPressed;
            return;
        }

        if (pt.Properties.IsLeftButtonPressed || pt.Properties.IsMiddleButtonPressed)
        {
            _isPanning = true;
            _panMoved = false;
            _panStartPos = pt.Position;
            _panStartX = _panX;
            _panStartY = _panY;
            e.Pointer.Capture(this);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);
        _lastPointerPos = pos;

        if (_isPanning && !IsGuidedView)
        {
            double dx = pos.X - _panStartPos.X;
            double dy = pos.Y - _panStartPos.Y;
            if (MathHelpers.Hypot(dx, dy) > 4.0) _panMoved = true;

            if (_panMoved)
            {
                var (_, cw, ch) = ComputeLayout(Bounds.Size);
                if (cw > Bounds.Width) _panX = _panStartX + dx;
                if (ch > Bounds.Height) _panY = _panStartY + dy;
                ClampPan();
                if (Cursor != MoveCursor)
                    Cursor = MoveCursor;
                InvalidateVisual();
                return;
            }
        }

        if (MagnifierActive)
            InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_guidedClickPending)
        {
            _guidedClickPending = false;
            if (e.InitialPressMouseButton == MouseButton.Left && ClickToTurnPage)
            {
                var pos = e.GetPosition(this);
                double xRatio = Bounds.Width > 0 ? pos.X / Bounds.Width : 0.5;
                if (xRatio < 0.35)
                    PageClickTurnRequested?.Invoke(-1);
                else if (xRatio > 0.65)
                    PageClickTurnRequested?.Invoke(1);
            }
            return;
        }

        if (!_isPanning) return;

        bool moved = _panMoved;
        _isPanning = false;
        _panMoved = false;
        Cursor = Cursor.Default;
        e.Pointer.Capture(null);

        if (!moved && e.InitialPressMouseButton == MouseButton.Left && ClickToTurnPage)
        {
            var pos = e.GetPosition(this);
            double xRatio = Bounds.Width > 0 ? pos.X / Bounds.Width : 0.5;
            if (xRatio < 0.35)
                PageClickTurnRequested?.Invoke(-1);
            else if (xRatio > 0.65)
                PageClickTurnRequested?.Invoke(1);
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _isPanning = false;
        _panMoved = false;
        _guidedClickPending = false;
        Cursor = Cursor.Default;
    }

    internal enum WheelAction { None, PanHorizontal, PanVertical, TurnPage }

    internal static (WheelAction Action, double PanDelta, int PageDelta) ComputeWheelAction(
        double deltaX,
        double deltaY,
        bool shiftPressed,
        double contentW,
        double contentH,
        double viewportW,
        double viewportH)
    {
        if (contentW > viewportW && (Math.Abs(deltaX) >= 0.001 || shiftPressed))
        {
            double raw = Math.Abs(deltaX) >= 0.001 ? deltaX : deltaY;
            return Math.Abs(raw) < 0.001
                ? (WheelAction.None, 0, 0)
                : (WheelAction.PanHorizontal, raw * 25.0, 0);
        }

        if (Math.Abs(deltaY) < 0.001)
            return (WheelAction.None, 0, 0);

        if (contentH > viewportH)
            return (WheelAction.PanVertical, deltaY * 25.0, 0);

        if (contentW > viewportW)
            return (WheelAction.PanHorizontal, deltaY * 25.0, 0);

        return (WheelAction.TurnPage, 0, deltaY < 0 ? 1 : -1);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        double deltaX = e.Delta.X;
        double deltaY = e.Delta.Y;
        if (Math.Abs(deltaY) < 0.001 && Math.Abs(deltaX) < 0.001) return;

        if (IsGuidedView)
        {
            if (Math.Abs(deltaY) < 0.001) return;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                e.Handled = true;
                return;
            }
            GuidedPanelWheelRequested?.Invoke(deltaY < 0 ? 1 : -1);
            e.Handled = true;
            return;
        }

        if (MagnifierActive)
        {
            if (Math.Abs(deltaY) < 0.001) return;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                double step = deltaY > 0 ? 0.1 : -0.1;
                double next = Math.Round(Math.Clamp(MagnifierZoom + step, 1.5, 8.0), 1);
                MagnifierZoomChanged?.Invoke(next);
            }
            else
            {
                int step = deltaY > 0 ? 20 : -20;
                int next = Math.Clamp(MagnifierSize + step, 220, 660);
                MagnifierSizeChanged?.Invoke(next);
            }
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            if (Math.Abs(deltaY) < 0.001) return;
            double factor = deltaY > 0 ? 1.1 : 0.9;
            double nextZoom = Math.Clamp(ZoomFactor * factor, 0.25, 4.0);
            ZoomChanged?.Invoke(nextZoom);
            e.Handled = true;
            return;
        }

        var (_, contentW, contentH) = ComputeLayout(Bounds.Size);
        var (action, panDelta, pageDelta) = ComputeWheelAction(
            deltaX, deltaY, e.KeyModifiers.HasFlag(KeyModifiers.Shift),
            contentW, contentH, Bounds.Width, Bounds.Height);

        switch (action)
        {
            case WheelAction.PanHorizontal:
                _panX += panDelta;
                ClampPan();
                InvalidateVisual();
                e.Handled = true;
                break;
            case WheelAction.PanVertical:
                _panY += panDelta;
                ClampPan();
                InvalidateVisual();
                e.Handled = true;
                break;
            case WheelAction.TurnPage:
                PageWheelTurnRequested?.Invoke(pageDelta);
                e.Handled = true;
                break;
        }
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        double scale;
        double panX;
        double panY;

        ClampPan();
        if (IsGuidedView && _hasGuidedAnim)
        {
            scale = _animScale;
            panX = _animPanX;
            panY = _animPanY;
        }
        else
        {
            (scale, _, _) = ComputeLayout(Bounds.Size);
            panX = _panX;
            panY = _panY;
        }

        // COMP-05: solo emitir cuando cambia el porcentaje visible (resolución del label);
        // la animación guiada (timer 16 ms) ya no emite por frame.
        int pct = (int)Math.Round(scale * 100);
        if (pct != _lastReportedPercent)
        {
            _lastReportedPercent = pct;
            Dispatcher.UIThread.Post(() => EffectiveScaleChanged?.Invoke(scale), DispatcherPriority.Background);
        }

        context.Custom(new ComicDrawOperation(
            bounds,
            LeftBitmap,
            RightBitmap,
            scale,
            Rotation,
            Brightness,
            Contrast,
            Sharp,
            Gamma,
            BlackLevel,
            Exposure,
            TempOriginal,
            TempIntended,
            Saturation,
            WarmPaper,
            GrayscaleClean,
            InvertColors,
            PreviewOriginal,
            ReaderBgColor,
            panX,
            panY,
            MagnifierActive,
            _lastPointerPos,
            MagnifierSize,
            MagnifierZoom,
            GuidedTextHighlightEnabled ? GuidedTextRects : null,
            GuidedTextStrokeColor,
            GuidedTextStrokeThickness,
            GuidedTextFillEnabled,
            GuidedTextFillColor,
            GuidedTextFillOpacity));
    }

    private static class MathHelpers
    {
        public static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);
    }

    /// <summary>Tope de píxeles por dimensión en recortes OCR (PERF-03).</summary>
    public const int MaxOcrCaptureDimension = 4096;

    internal static (int DestW, int DestH, double Downscale) ComputeOcrCaptureDimensions(
        double rawW,
        double rawH,
        int maxDim = MaxOcrCaptureDimension)
    {
        double safeW = Math.Max(1.0, rawW);
        double safeH = Math.Max(1.0, rawH);
        double downscale = Math.Min(1.0, Math.Min(maxDim / safeW, maxDim / safeH));
        int destW = Math.Clamp((int)Math.Ceiling(safeW * downscale), 1, maxDim);
        int destH = Math.Clamp((int)Math.Ceiling(safeH * downscale), 1, maxDim);
        return (destW, destH, downscale);
    }

    /// <summary>
    /// PERF-03: captura estado y referencias de bitmap en el hilo UI y
    /// rasteriza en background (COMP-06: refs vía SharedBitmap, sin tocar
    /// bitmaps crudos del canvas).
    /// </summary>
    public async Task<SKBitmap?> CaptureRegionAtOriginalResolutionAsync(Rect screenRect)
    {
        var leftShared = LeftBitmap;
        var rightShared = RightBitmap;
        if (leftShared is null || !leftShared.TryAddRef()) return null;

        bool rightRefed = rightShared is not null && rightShared.TryAddRef();
        try
        {
            var leftBmp = leftShared.Bitmap;
            if (leftBmp is null || leftBmp.IsNull || leftBmp.Handle == IntPtr.Zero) return null;
            var rightBmp = rightRefed ? rightShared!.Bitmap : null;

            ClampPan();
            double scale;
            double panX;
            double panY;
            if (IsGuidedView && _hasGuidedAnim)
            {
                scale = _animScale;
                panX = _animPanX;
                panY = _animPanY;
            }
            else
            {
                (scale, _, _) = ComputeLayout(Bounds.Size);
                panX = _panX;
                panY = _panY;
            }
            if (scale <= 0 || screenRect.Width < 2 || screenRect.Height < 2) return null;

            var (destW, destH, downscale) = ComputeOcrCaptureDimensions(screenRect.Width / scale, screenRect.Height / scale);

            // Estado inmutable capturado para el hilo de background.
            var pageRect = new Rect(0, 0, Bounds.Width / scale, Bounds.Height / scale);
            double translatedX = screenRect.X / scale;
            double translatedY = screenRect.Y / scale;
            double scaledPanX = panX / scale;
            double scaledPanY = panY / scale;
            int rotation = Rotation;
            var previewOriginal = PreviewOriginal;
            var brightness = Brightness;
            var contrast = Contrast;
            var sharp = Sharp;
            var gamma = Gamma;
            var blackLevel = BlackLevel;
            var exposure = Exposure;
            var tempOriginal = TempOriginal;
            var tempIntended = TempIntended;
            var saturation = Saturation;
            var grayscaleClean = GrayscaleClean;
            var warmPaper = WarmPaper;
            var invertColors = InvertColors;

            return await Task.Run(() =>
            {
                var result = new SKBitmap(new SKImageInfo(destW, destH, SKColorType.Bgra8888, SKAlphaType.Premul));
                try
                {
                    using var canvas = new SKCanvas(result);
                    canvas.Clear(SKColors.White);
                    if (downscale < 1.0)
                        canvas.Scale((float)downscale);
                    canvas.Translate(-(float)translatedX, -(float)translatedY);

                    using var paintScope = ComicDrawOperation.CreateFilteredPaint(
                        previewOriginal, brightness, contrast, sharp, gamma,
                        blackLevel, exposure, tempOriginal, tempIntended, saturation,
                        grayscaleClean, warmPaper, invertColors);
                    ComicDrawOperation.DrawPages(
                        canvas,
                        paintScope.Paint,
                        leftBmp,
                        rightBmp,
                        pageRect,
                        scaledPanX,
                        scaledPanY,
                        rotation,
                        1.0);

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
            leftShared.Release();
            if (rightRefed) rightShared!.Release();
        }
    }

    public sealed class FilteredPaintScope : IDisposable
    {
        private readonly List<SKColorFilter> _colorFilters;
        private SKImageFilter? _imageFilter;
        private bool _disposed;

        internal FilteredPaintScope(SKPaint paint, List<SKColorFilter> colorFilters, SKImageFilter? imageFilter)
        {
            Paint = paint;
            _colorFilters = colorFilters;
            _imageFilter = imageFilter;
        }

        public SKPaint Paint { get; }
        internal SKImageFilter? OwnedImageFilter => _imageFilter;
        internal IReadOnlyList<SKColorFilter> OwnedColorFilters => _colorFilters;
        internal bool IsDisposed => _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Paint.ColorFilter = null;
            Paint.ImageFilter = null;
            Paint.Dispose();
            _imageFilter?.Dispose();
            _imageFilter = null;
            foreach (var f in _colorFilters)
                f.Dispose();
            _colorFilters.Clear();
        }
    }

    public static FilteredPaintScope CreateFilteredPaintScope(
        bool previewOriginal,
        int brightness,
        int contrast,
        int sharp,
        double gamma,
        int blackLevel,
        int exposure,
        int tempOriginal,
        int tempIntended,
        int saturation,
        bool grayscaleClean,
        bool warmPaper,
        bool invertColors) =>
        ComicDrawOperation.CreateFilteredPaint(
            previewOriginal, brightness, contrast, sharp, gamma,
            blackLevel, exposure, tempOriginal, tempIntended, saturation,
            grayscaleClean, warmPaper, invertColors);

    internal static void DrawBitmapWithSampling(SKCanvas canvas, SKBitmap bmp, SKRect destRect, SKPaint paint)
        => ComicDrawOperation.DrawBitmapWithSamplingCore(canvas, bmp, destRect, paint);

    internal static IDisposable CreateDrawOperationForTest(SharedBitmap? left, SharedBitmap? right)
        => new ComicDrawOperation(
            new Rect(0, 0, 100, 100),
            left, right,
            1.0, 0, 0, 0, 0, 100, 0, 0, 0, 0, 0,
            false, false, false, false, Colors.Black,
            0, 0, false, default, 220, 2.0);

    // COMP-04: mapping de un rect de página (píxeles de imagen) a coords del canvas
    // una vez centrado el lienzo; leftPageX = borde izquierdo de la página en el lienzo
    // (centrado en modo simple; offset del par en doble página).
    internal static SKRect MapGuidedRect(SKRect r, float scale, float leftPageX, float pageHalfH)
        => new SKRect(
            leftPageX + r.Left * scale - 4f,
            -pageHalfH + r.Top * scale - 3f,
            leftPageX + r.Right * scale + 4f,
            -pageHalfH + r.Bottom * scale + 3f);

    private sealed class ComicDrawOperation : ICustomDrawOperation
    {
        private SharedBitmap? _leftRef;
        private SharedBitmap? _rightRef;
        private readonly double _scale;
        private readonly int _rotation;
        private readonly int _brightness;
        private readonly int _contrast;
        private readonly int _sharp;
        private readonly int _gamma;
        private readonly int _blackLevel;
        private readonly int _exposure;
        private readonly int _tempOriginal;
        private readonly int _tempIntended;
        private readonly int _saturation;
        private readonly bool _warmPaper;
        private readonly bool _grayscaleClean;
        private readonly bool _invertColors;
        private readonly bool _previewOriginal;
        private readonly SKColor _bgColor;
        private readonly double _panX;
        private readonly double _panY;
        private readonly bool _magnifierActive;
        private readonly Point _pointerPos;
        private readonly int _magSize;
        private readonly double _magZoom;
        private readonly IReadOnlyList<SKRect>? _guidedTextRects;
        private readonly SKColor _guidedStrokeColor;
        private readonly float _guidedStrokeThickness;
        private readonly bool _guidedFillEnabled;
        private readonly SKColor _guidedFillColor;

        public Rect Bounds { get; }

        public ComicDrawOperation(
            Rect bounds,
            SharedBitmap? left,
            SharedBitmap? right,
            double scale,
            int rotation,
            int brightness,
            int contrast,
            int sharp,
            int gamma,
            int blackLevel,
            int exposure,
            int tempOriginal,
            int tempIntended,
            int saturation,
            bool warmPaper,
            bool grayscaleClean,
            bool invertColors,
            bool previewOriginal,
            Color bgColor,
            double panX,
            double panY,
            bool magnifierActive,
            Point pointerPos,
            int magSize,
            double magZoom,
            IReadOnlyList<SKRect>? guidedTextRects = null,
            Color guidedStrokeColor = default,
            double guidedStrokeThickness = 2.0,
            bool guidedFillEnabled = true,
            Color guidedFillColor = default,
            int guidedFillOpacity = 22)
        {
            Bounds = bounds;
            _leftRef = left is not null && left.TryAddRef() ? left : null;
            _rightRef = right is not null && right.TryAddRef() ? right : null;
            _scale = scale;
            _rotation = rotation;
            _brightness = brightness;
            _contrast = contrast;
            _sharp = sharp;
            _gamma = gamma;
            _blackLevel = blackLevel;
            _exposure = exposure;
            _tempOriginal = tempOriginal;
            _tempIntended = tempIntended;
            _saturation = saturation;
            _warmPaper = warmPaper;
            _grayscaleClean = grayscaleClean;
            _invertColors = invertColors;
            _previewOriginal = previewOriginal;
            _bgColor = new SKColor(bgColor.R, bgColor.G, bgColor.B, bgColor.A);
            _panX = panX;
            _panY = panY;
            _magnifierActive = magnifierActive;
            _pointerPos = pointerPos;
            _magSize = magSize;
            _magZoom = magZoom;
            _guidedTextRects = guidedTextRects;
            _guidedStrokeColor = new SKColor(guidedStrokeColor.R, guidedStrokeColor.G, guidedStrokeColor.B, 0xEA);
            _guidedStrokeThickness = (float)Math.Clamp(guidedStrokeThickness, 1.0, 8.0);
            _guidedFillEnabled = guidedFillEnabled;
            byte fillAlpha = (byte)Math.Clamp((int)Math.Round(guidedFillOpacity * 2.55), 0, 230);
            _guidedFillColor = new SKColor(guidedFillColor.R, guidedFillColor.G, guidedFillColor.B, fillAlpha);
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _leftRef, null)?.Release();
            Interlocked.Exchange(ref _rightRef, null)?.Release();
        }
        public bool HitTest(Point p) => Bounds.Contains(p);

        public bool Equals(ICustomDrawOperation? other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other is not ComicDrawOperation o) return false;

            return Bounds == o.Bounds
                && ReferenceEquals(_leftRef, o._leftRef)
                && ReferenceEquals(_rightRef, o._rightRef)
                && _scale.Equals(o._scale)
                && _rotation == o._rotation
                && _brightness == o._brightness
                && _contrast == o._contrast
                && _sharp == o._sharp
                && _gamma == o._gamma
                && _blackLevel == o._blackLevel
                && _exposure == o._exposure
                && _tempOriginal == o._tempOriginal
                && _tempIntended == o._tempIntended
                && _saturation == o._saturation
                && _warmPaper == o._warmPaper
                && _grayscaleClean == o._grayscaleClean
                && _invertColors == o._invertColors
                && _previewOriginal == o._previewOriginal
                && _bgColor == o._bgColor
                && _panX.Equals(o._panX)
                && _panY.Equals(o._panY)
                && _magnifierActive == o._magnifierActive
                && _pointerPos == o._pointerPos
                && _magSize == o._magSize
                && _magZoom.Equals(o._magZoom)
                && _guidedStrokeColor == o._guidedStrokeColor
                && _guidedStrokeThickness.Equals(o._guidedStrokeThickness)
                && _guidedFillEnabled == o._guidedFillEnabled
                && _guidedFillColor == o._guidedFillColor
                && GuidedRectsEqual(_guidedTextRects, o._guidedTextRects);
        }

        private static bool GuidedRectsEqual(IReadOnlyList<SKRect>? a, IReadOnlyList<SKRect>? b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a is null || b is null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        public void Render(ImmediateDrawingContext context)
        {
            var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature is null) return;

            var leftBmp = _leftRef?.Bitmap;
            var rightBmp = _rightRef?.Bitmap;

            using var lease = leaseFeature.Lease();
            var canvas = lease.SkCanvas;

            canvas.Save();
            canvas.Clear(_bgColor);

            if (leftBmp is null || leftBmp.IsNull || leftBmp.Handle == IntPtr.Zero)
            {
                canvas.Restore();
                return;
            }

            using var paintScope = CreateFilteredPaint();
            DrawPages(canvas, paintScope.Paint, leftBmp, rightBmp);

            // COMP-04: en doble página también se resalta (página izquierda, con el
            // offset del par); antes se descartaba porque el mapping asumía página centrada.
            if (_guidedTextRects is { Count: > 0 })
                DrawGuidedTextHighlights(canvas, leftBmp, rightBmp, _guidedTextRects);

            if (_magnifierActive &&
                _pointerPos.X >= 0 && _pointerPos.Y >= 0 &&
                _pointerPos.X <= Bounds.Width && _pointerPos.Y <= Bounds.Height)
            {
                DrawMagnifier(canvas, paintScope.Paint, leftBmp, rightBmp);
            }

            canvas.Restore();
        }

        internal static FilteredPaintScope CreateFilteredPaint(
            bool previewOriginal,
            int brightness,
            int contrast,
            int sharp,
            double gamma,
            int blackLevel,
            int exposure,
            int tempOriginal,
            int tempIntended,
            int saturation,
            bool grayscaleClean,
            bool warmPaper,
            bool invertColors)
        {
            var ownedFilters = new List<SKColorFilter>();
            var paint = new SKPaint
            {
                IsAntialias = true
            };

            if (previewOriginal)
                return new FilteredPaintScope(paint, ownedFilters, null);

            var settings = new ComicImageSettings
            {
                Brightness = brightness,
                Contrast = contrast,
                Sharp = sharp,
                Gamma = (int)Math.Round(gamma),
                BlackLevel = blackLevel,
                Exposure = exposure,
                TempOriginal = tempOriginal,
                TempIntended = tempIntended,
                Saturation = saturation,
                GrayscaleCleanFilter = grayscaleClean,
                WarmPaperFilter = warmPaper,
                InvertColorsFilter = invertColors
            };

            var colorFilter = Services.ImageProcessingService.BuildColorFilter(settings, ownedFilters);
            if (colorFilter is not null)
                paint.ColorFilter = colorFilter;

            SKImageFilter? imageFilter = null;
            if (sharp > 0)
            {
                float k = sharp * 0.15f;
                float center = 1f + 4f * k;
                float[] kernel =
                [
                    0, -k, 0,
                    -k, center, -k,
                    0, -k, 0
                ];
                imageFilter = SKImageFilter.CreateMatrixConvolution(
                    new SKSizeI(3, 3),
                    kernel,
                    1f,
                    0f,
                    new SKPointI(1, 1),
                    SKShaderTileMode.Clamp,
                    convolveAlpha: false);
                paint.ImageFilter = imageFilter;
            }

            return new FilteredPaintScope(paint, ownedFilters, imageFilter);
        }

        private FilteredPaintScope CreateFilteredPaint() => CreateFilteredPaint(
            _previewOriginal, _brightness, _contrast, _sharp, _gamma,
            _blackLevel, _exposure, _tempOriginal, _tempIntended, _saturation,
            _grayscaleClean, _warmPaper, _invertColors);

        internal static void DrawBitmapWithSamplingCore(SKCanvas canvas, SKBitmap bmp, SKRect destRect, SKPaint paint)
            => DrawBitmapWithSampling(canvas, bmp, destRect, paint);

        private static void DrawBitmapWithSampling(SKCanvas canvas, SKBitmap bmp, SKRect destRect, SKPaint paint)
        {
            var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
            using var pixmap = bmp.PeekPixels();
            if (pixmap is not null)
            {
                using var img = SKImage.FromPixels(pixmap);
                if (img is not null)
                {
                    canvas.DrawImage(img, destRect, sampling, paint);
                    return;
                }
            }
            using var fallbackImg = SKImage.FromBitmap(bmp);
            if (fallbackImg is not null)
                canvas.DrawImage(fallbackImg, destRect, sampling, paint);
        }

        internal static void DrawPages(SKCanvas canvas, SKPaint paint, SKBitmap left, SKBitmap? right, Rect bounds, double panX, double panY, int rotation, double scale)
        {
            float cx = (float)(bounds.Width / 2.0 + panX);
            float cy = (float)(bounds.Height / 2.0 + panY);

            canvas.Save();
            canvas.Translate(cx, cy);
            if (rotation != 0)
                canvas.RotateDegrees(rotation);

            bool hasRight = right is not null && !right.IsNull && right.Handle != IntPtr.Zero;

            float wL = (float)(left.Width * scale);
            float hL = (float)(left.Height * scale);

            if (hasRight)
            {
                float wR = (float)(right!.Width * scale);
                float hR = (float)(right.Height * scale);
                float totalW = wL + wR;
                float leftX = -totalW / 2f;

                DrawBitmapWithSampling(canvas, left, new SKRect(leftX, -hL / 2f, leftX + wL, hL / 2f), paint);
                DrawBitmapWithSampling(canvas, right, new SKRect(leftX + wL, -hR / 2f, leftX + wL + wR, hR / 2f), paint);
            }
            else
            {
                DrawBitmapWithSampling(canvas, left, new SKRect(-wL / 2f, -hL / 2f, wL / 2f, hL / 2f), paint);
            }

            canvas.Restore();
        }

        private void DrawPages(SKCanvas canvas, SKPaint paint, SKBitmap left, SKBitmap? right)
            => DrawPages(canvas, paint, left, right, Bounds, _panX, _panY, _rotation, _scale);

        private void DrawGuidedTextHighlights(SKCanvas canvas, SKBitmap left, SKBitmap? right, IReadOnlyList<SKRect> textRects)
        {
            float cx = (float)(Bounds.Width / 2.0 + _panX);
            float cy = (float)(Bounds.Height / 2.0 + _panY);
            float scale = (float)_scale;
            float wL = (float)(left.Width * scale);
            float hL = (float)(left.Height * scale);

            // COMP-04: mismo origen que DrawPages — centrado en modo simple,
            // desplazado del par en doble página.
            bool hasRight = right is not null && !right.IsNull && right.Handle != IntPtr.Zero;
            float leftPageX = hasRight ? -(wL + (float)(right!.Width * scale)) / 2f : -wL / 2f;

            canvas.Save();
            canvas.Translate(cx, cy);
            if (_rotation != 0)
                canvas.RotateDegrees(_rotation);

            using var fillPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                Color = _guidedFillColor
            };
            using var strokePaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = _guidedStrokeThickness,
                Color = _guidedStrokeColor
            };

            foreach (var r in textRects)
            {
                var dest = ComicCanvasControl.MapGuidedRect(r, scale, leftPageX, hL / 2f);
                if (_guidedFillEnabled && _guidedFillColor.Alpha > 0)
                    canvas.DrawRoundRect(dest, 4f, 4f, fillPaint);
                canvas.DrawRoundRect(dest, 4f, 4f, strokePaint);
            }

            canvas.Restore();
        }

        private void DrawMagnifier(SKCanvas canvas, SKPaint paint, SKBitmap left, SKBitmap? right)
        {
            float mx = (float)_pointerPos.X;
            float my = (float)_pointerPos.Y;
            float radius = _magSize / 2f;
            float zoom = (float)_magZoom;

            using var clipPath = new SKPath();
            clipPath.AddCircle(mx, my, radius);

            canvas.Save();
            canvas.ClipPath(clipPath, SKClipOperation.Intersect, antialias: true);
            canvas.Clear(_bgColor);

            canvas.Translate(mx, my);
            canvas.Scale(zoom, zoom);
            canvas.Translate(-mx, -my);

            DrawPages(canvas, paint, left, right);
            canvas.Restore();

            using var borderPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 2.5f,
                Color = new SKColor(0x9d, 0x7d, 0xd9, 0xee)
            };
            canvas.DrawCircle(mx, my, radius - 1.25f, borderPaint);
        }
    }
}
