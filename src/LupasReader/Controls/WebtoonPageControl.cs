using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using LupasReader.Models;
using LupasReader.Services;
using SkiaSharp;

namespace LupasReader.Controls;

/// <summary>
/// Control Skia acelerado por GPU para renderizar páginas en modo Webtoon aplicando
/// exactamente los mismos efectos de imagen y color que <see cref="ComicCanvasControl"/>.
/// </summary>
public sealed class WebtoonPageControl : Control
{
    private static readonly ComicImageSettings DefaultEffects = new();

    public static readonly StyledProperty<SharedBitmap?> SourceProperty =
        AvaloniaProperty.Register<WebtoonPageControl, SharedBitmap?>(nameof(Source));

    public static readonly StyledProperty<ComicImageSettings?> EffectsProperty =
        AvaloniaProperty.Register<WebtoonPageControl, ComicImageSettings?>(nameof(Effects));

    public static readonly StyledProperty<bool> PreviewOriginalProperty =
        AvaloniaProperty.Register<WebtoonPageControl, bool>(nameof(PreviewOriginal), false);

    public static readonly StyledProperty<int> EffectsRevisionProperty =
        AvaloniaProperty.Register<WebtoonPageControl, int>(nameof(EffectsRevision), 0);

    public static readonly StyledProperty<int> KnownWidthProperty =
        AvaloniaProperty.Register<WebtoonPageControl, int>(nameof(KnownWidth), 0);

    public static readonly StyledProperty<int> KnownHeightProperty =
        AvaloniaProperty.Register<WebtoonPageControl, int>(nameof(KnownHeight), 0);

    static WebtoonPageControl()
    {
        AffectsMeasure<WebtoonPageControl>(SourceProperty, KnownWidthProperty, KnownHeightProperty);
        AffectsRender<WebtoonPageControl>(
            SourceProperty,
            EffectsProperty,
            PreviewOriginalProperty,
            EffectsRevisionProperty);
    }

    public SharedBitmap? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public ComicImageSettings? Effects
    {
        get => GetValue(EffectsProperty);
        set => SetValue(EffectsProperty, value);
    }

    public bool PreviewOriginal
    {
        get => GetValue(PreviewOriginalProperty);
        set => SetValue(PreviewOriginalProperty, value);
    }

    public int EffectsRevision
    {
        get => GetValue(EffectsRevisionProperty);
        set => SetValue(EffectsRevisionProperty, value);
    }

    public int KnownWidth
    {
        get => GetValue(KnownWidthProperty);
        set => SetValue(KnownWidthProperty, value);
    }

    public int KnownHeight
    {
        get => GetValue(KnownHeightProperty);
        set => SetValue(KnownHeightProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Source is { Width: > 0, Height: > 0 } bmp)
            return Stretch.Uniform.CalculateSize(availableSize, new Size(bmp.Width, bmp.Height));

        if (KnownWidth > 0 && KnownHeight > 0)
            return Stretch.Uniform.CalculateSize(availableSize, new Size(KnownWidth, KnownHeight));

        return default;
    }

    public override void Render(DrawingContext context)
    {
        if (Source is not { } src || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        var effects = Effects ?? DefaultEffects;
        context.Custom(new WebtoonDrawOperation(
            new Rect(0, 0, Bounds.Width, Bounds.Height),
            src,
            PreviewOriginal,
            effects));
    }

    private sealed class WebtoonDrawOperation : ICustomDrawOperation
    {
        private SharedBitmap? _sharedRef;
        private readonly bool _previewOriginal;
        private readonly int _brightness;
        private readonly int _contrast;
        private readonly int _sharp;
        private readonly int _gamma;
        private readonly int _blackLevel;
        private readonly int _exposure;
        private readonly int _tempOriginal;
        private readonly int _tempIntended;
        private readonly int _saturation;
        private readonly bool _grayscaleClean;
        private readonly bool _warmPaper;
        private readonly bool _invertColors;

        public Rect Bounds { get; }

        public WebtoonDrawOperation(Rect bounds, SharedBitmap src, bool previewOriginal, ComicImageSettings effects)
        {
            Bounds = bounds;
            if (src.TryAddRef())
                _sharedRef = src;

            _previewOriginal = previewOriginal;
            _brightness = effects.Brightness;
            _contrast = effects.Contrast;
            _sharp = effects.Sharp;
            _gamma = effects.Gamma;
            _blackLevel = effects.BlackLevel;
            _exposure = effects.Exposure;
            _tempOriginal = effects.TempOriginal;
            _tempIntended = effects.TempIntended;
            _saturation = effects.Saturation;
            _grayscaleClean = effects.GrayscaleCleanFilter;
            _warmPaper = effects.WarmPaperFilter;
            _invertColors = effects.InvertColorsFilter;
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _sharedRef, null)?.Release();
        }

        public bool HitTest(Point p) => Bounds.Contains(p);

        public bool Equals(ICustomDrawOperation? other) => false;

        public void Render(ImmediateDrawingContext context)
        {
            var bmp = _sharedRef?.Bitmap;
            if (bmp is null || bmp.IsNull || bmp.Handle == IntPtr.Zero)
                return;

            var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature is null) return;

            using var lease = leaseFeature.Lease();
            var canvas = lease.SkCanvas;

            using var paintScope = ComicCanvasControl.CreateFilteredPaintScope(
                _previewOriginal,
                _brightness,
                _contrast,
                _sharp,
                _gamma,
                _blackLevel,
                _exposure,
                _tempOriginal,
                _tempIntended,
                _saturation,
                _grayscaleClean,
                _warmPaper,
                _invertColors);
            var dstRect = new SKRect(0, 0, (float)Bounds.Width, (float)Bounds.Height);
            ComicCanvasControl.DrawBitmapWithSampling(canvas, bmp, dstRect, paintScope.Paint);
        }
    }
}
