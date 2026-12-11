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

    public event Action<int>? PageTurnRequested;
    public event Action<double>? ZoomChanged;
    public event Action<int>? MagnifierSizeChanged;
    public event Action<double>? MagnifierZoomChanged;
    public event Action<double>? EffectiveScaleChanged;

    private double _panX;
    private double _panY;
    private bool _isPanning;
    private bool _panMoved;
    private Point _panStartPos;
    private double _panStartX;
    private double _panStartY;
    private Point _lastPointerPos = new(-1000, -1000);
    private double _lastReportedScale = -1;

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
            MagnifierZoomProperty);
    }

    public ComicCanvasControl()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LeftBitmapProperty ||
            change.Property == RightBitmapProperty ||
            change.Property == FitModeProperty ||
            change.Property == RotationProperty)
        {
            _panX = 0;
            _panY = 0;
        }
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
        var (_, cw, ch) = ComputeLayout(Bounds.Size);
        double maxPanX = Math.Max(0, (cw - Bounds.Width) / 2.0);
        double maxPanY = Math.Max(0, (ch - Bounds.Height) / 2.0);
        _panX = Math.Clamp(_panX, -maxPanX, maxPanX);
        _panY = Math.Clamp(_panY, -maxPanY, maxPanY);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var pt = e.GetCurrentPoint(this);
        _lastPointerPos = pt.Position;

        if (pt.Properties.IsLeftButtonPressed)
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

        if (_isPanning)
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
                Cursor = new Cursor(StandardCursorType.Hand);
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
                PageTurnRequested?.Invoke(-1);
            else if (xRatio > 0.65)
                PageTurnRequested?.Invoke(1);
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        double deltaY = e.Delta.Y;
        if (Math.Abs(deltaY) < 0.001) return;

        if (MagnifierActive)
        {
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
            double factor = deltaY > 0 ? 1.1 : 0.9;
            double nextZoom = Math.Clamp(ZoomFactor * factor, 0.25, 4.0);
            ZoomChanged?.Invoke(nextZoom);
            e.Handled = true;
            return;
        }

        PageTurnRequested?.Invoke(deltaY < 0 ? 1 : -1);
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var (scale, _, _) = ComputeLayout(Bounds.Size);

        if (Math.Abs(scale - _lastReportedScale) > 0.001)
        {
            _lastReportedScale = scale;
            Dispatcher.UIThread.Post(() => EffectiveScaleChanged?.Invoke(scale), DispatcherPriority.Background);
        }

        ClampPan();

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
            _panX,
            _panY,
            MagnifierActive,
            _lastPointerPos,
            MagnifierSize,
            MagnifierZoom));
    }

    private static class MathHelpers
    {
        public static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);
    }

    private sealed class ComicDrawOperation : ICustomDrawOperation
    {
        private readonly SharedBitmap? _leftRef;
        private readonly SharedBitmap? _rightRef;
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
            double magZoom)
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
        }

        public void Dispose()
        {
            _leftRef?.Release();
            _rightRef?.Release();
        }
        public bool HitTest(Point p) => Bounds.Contains(p);
        public bool Equals(ICustomDrawOperation? other) => false;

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

            var ownedFilters = new List<SKColorFilter>();
            using var paint = CreateFilteredPaint(ownedFilters);
            try
            {
                DrawPages(canvas, paint, leftBmp, rightBmp);

                if (_magnifierActive &&
                    _pointerPos.X >= 0 && _pointerPos.Y >= 0 &&
                    _pointerPos.X <= Bounds.Width && _pointerPos.Y <= Bounds.Height)
                {
                    DrawMagnifier(canvas, paint, leftBmp, rightBmp);
                }
            }
            finally
            {
                foreach (var f in ownedFilters)
                    f.Dispose();
            }

            canvas.Restore();
        }

        private SKPaint CreateFilteredPaint(List<SKColorFilter> ownedFilters)
        {
            var paint = new SKPaint
            {
                IsAntialias = true
            };

            if (_previewOriginal)
                return paint;

            var settings = new ComicImageSettings
            {
                Brightness = _brightness,
                Contrast = _contrast,
                Sharp = _sharp,
                Gamma = _gamma,
                BlackLevel = _blackLevel,
                Exposure = _exposure,
                TempOriginal = _tempOriginal,
                TempIntended = _tempIntended,
                Saturation = _saturation,
                GrayscaleCleanFilter = _grayscaleClean,
                WarmPaperFilter = _warmPaper,
                InvertColorsFilter = _invertColors
            };

            var colorFilter = Services.ImageProcessingService.BuildColorFilter(settings, ownedFilters);
            if (colorFilter is not null)
                paint.ColorFilter = colorFilter;

            if (_sharp > 0)
            {
                float k = _sharp * 0.15f;
                float center = 1f + 4f * k;
                float[] kernel =
                [
                    0, -k, 0,
                    -k, center, -k,
                    0, -k, 0
                ];
                paint.ImageFilter = SKImageFilter.CreateMatrixConvolution(
                    new SKSizeI(3, 3),
                    kernel,
                    1f,
                    0f,
                    new SKPointI(1, 1),
                    SKShaderTileMode.Clamp,
                    convolveAlpha: false);
            }

            return paint;
        }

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

        private static void DrawPages(SKCanvas canvas, SKPaint paint, SKBitmap left, SKBitmap? right, Rect bounds, double panX, double panY, int rotation, double scale)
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
