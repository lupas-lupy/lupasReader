using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using LupasReader.Controls;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;

namespace LupasReader.Views.Helpers;

/// <summary>
/// Encapsulates EPUB block, text, table, image, and CSS-box rendering and page-height measurement,
/// plus cached image dimensions and rendered bitmap disposal.
/// </summary>
internal sealed class EpubBlockRenderer
{
    private static readonly IBrush SearchMatchBrush = new ImmutableSolidColorBrush(Color.FromArgb(145, 255, 210, 63));
    private static readonly IBrush TtsHighlightBrush = new ImmutableSolidColorBrush(Color.FromArgb(78, 123, 97, 255));
    private static readonly IBrush TtsHighlightSoftBrush = new ImmutableSolidColorBrush(Color.FromArgb(26, 123, 97, 255));
    private static readonly IBrush TtsHighlightBorderBrush = new ImmutableSolidColorBrush(Color.FromArgb(220, 145, 120, 255));
    private static readonly FontFamily MonospaceFontFamily = new("Cascadia Code, Consolas, Courier New, monospace");

    private readonly Dictionary<string, Size?> _imageSizeCache = new(StringComparer.OrdinalIgnoreCase);

    // EBOOK-08: cache de ancho natural de celdas de tabla (se invalida al cambiar layout).
    private readonly Dictionary<(string Text, string FontFamily, double FontSize, double LineHeight, FontWeight Weight), double> _cellWidthCache = new();

    internal static (string Text, string FontFamily, double FontSize, double LineHeight, FontWeight Weight) BuildCellWidthCacheKey(
        string cellText,
        string fontFamilyName,
        double fontSize,
        double lineHeight,
        FontWeight weight)
        => (cellText, fontFamilyName, fontSize, lineHeight, weight);

    internal void InvalidateMeasurements() => _cellWidthCache.Clear();
    private const long MaxImageBitmapCacheBytes = 48L * 1024 * 1024;
    private readonly Dictionary<string, LinkedListNode<(string Path, Bitmap Bitmap, long Bytes)>> _imageBitmapCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<(string Path, Bitmap Bitmap, long Bytes)> _imageBitmapOrder = new();
    private long _imageBitmapCacheBytes;
    private readonly List<Bitmap> _renderedBitmaps = [];

    internal int ImageBitmapCacheCount => _imageBitmapCache.Count;

    public void ClearImageSizeCache() => _imageSizeCache.Clear();

    public void ClearImageCache()
    {
        _imageSizeCache.Clear();
        ClearAndDisposeRenderedBitmaps();
        if (_imageBitmapCache.Count == 0 && _imageBitmapOrder.Count == 0)
            return;
        foreach (var entry in _imageBitmapOrder)
        {
            try { entry.Bitmap.Dispose(); } catch { }
        }
        _imageBitmapOrder.Clear();
        _imageBitmapCache.Clear();
        _imageBitmapCacheBytes = 0;
    }

    private Bitmap? GetOrDecodeImageBitmap(EpubReaderViewModel vm, string imagePath)
    {
        if (_imageBitmapCache.TryGetValue(imagePath, out var cachedNode))
        {
            _imageBitmapOrder.Remove(cachedNode);
            _imageBitmapOrder.AddLast(cachedNode);
            return cachedNode.Value.Bitmap;
        }

        var bytes = vm.Book.ReadResourceBytes(imagePath);
        if (bytes is null || bytes.Length == 0) return null;

        using var ms = new MemoryStream(bytes);
        var bmp = new Bitmap(ms);
        long estBytes = Math.Max(1L, (long)bmp.PixelSize.Width * bmp.PixelSize.Height * 4L);

        if (estBytes <= MaxImageBitmapCacheBytes)
        {
            while (_imageBitmapCacheBytes + estBytes > MaxImageBitmapCacheBytes && _imageBitmapOrder.First is { } oldest)
            {
                _imageBitmapOrder.RemoveFirst();
                _imageBitmapCache.Remove(oldest.Value.Path);
                _imageBitmapCacheBytes -= oldest.Value.Bytes;
                try { oldest.Value.Bitmap.Dispose(); } catch { }
            }

            var node = _imageBitmapOrder.AddLast((imagePath, bmp, estBytes));
            _imageBitmapCache[imagePath] = node;
            _imageBitmapCacheBytes += estBytes;
        }
        else
        {
            _renderedBitmaps.Add(bmp);
        }

        if (!_imageSizeCache.ContainsKey(imagePath))
            _imageSizeCache[imagePath] = bmp.Size;
        return bmp;
    }

    public void ClearAndDisposeRenderedBitmaps()
    {
        if (_renderedBitmaps.Count == 0) return;
        foreach (var bmp in _renderedBitmaps)
        {
            try { bmp.Dispose(); } catch { }
        }
        _renderedBitmaps.Clear();
    }

    private static void DisposeParagraphLayouts(Control root)
    {
        if (root is JustifiedParagraphControl jpc)
            jpc.Dispose();
        if (root is Panel panel)
        {
            foreach (var child in panel.Children)
            {
                if (child is Control c)
                    DisposeParagraphLayouts(c);
            }
        }
        else if (root is Decorator { Child: Control inner })
        {
            DisposeParagraphLayouts(inner);
        }
    }
    public void PopulateBlocksPanel(
        Panel panel,
        IReadOnlyList<EpubContentBlock> blocks,
        EpubReaderViewModel vm,
        bool forMeasurement,
        out Control? activeTtsControl)
    {
        activeTtsControl = null;

        EpubBlockKind? prevBlockKind = null;
        foreach (var block in blocks)
        {
            var prevKind = prevBlockKind;
            prevBlockKind = block.Kind;

            if (forMeasurement)
            {
                Control? ctrl = block.Kind == EpubBlockKind.Image
                    ? (TryGetImageSize(vm, block.ImagePath, out var imgSize)
                        ? new Border { Height = ComputeInlineImageHeight(imgSize, vm), Margin = new Thickness(0, 8) }
                        : null)
                    : BuildBlockControl(block, vm, -1, false, prevKind);
                if (ctrl is not null)
                    panel.Children.Add(ctrl);
                continue;
            }

            bool isCurrentTtsBlock = vm.TtsActiveBlock is not null && ReferenceEquals(block, vm.TtsActiveBlock);
            bool isTtsActive = vm.TtsHighlightParagraph && isCurrentTtsBlock;
            int chapterBlockIndex = vm.GetChapterBlockIndex(block);

            Control? rendered = BuildBlockControl(block, vm, chapterBlockIndex, isTtsActive, prevKind);
            if (rendered is not null)
            {
                if (isCurrentTtsBlock)
                    activeTtsControl = rendered;
                panel.Children.Add(rendered);
            }
        }
    }

    public double MeasurePageHeight(IReadOnlyList<EpubContentBlock> blocks, EpubReaderViewModel vm)
    {
        if (blocks.Count == 0) return 0;
        double colWidth = vm.EffectiveColumnWidth;
        var panel = new StackPanel
        {
            Spacing = 12,
            Width = colWidth
        };
        try
        {
            PopulateBlocksPanel(panel, blocks, vm, forMeasurement: true, out _);
            panel.Measure(new Size(colWidth, double.PositiveInfinity));
            return panel.DesiredSize.Height;
        }
        finally
        {
            DisposeParagraphLayouts(panel);
            panel.Children.Clear();
        }
    }

    private bool TryGetImageSize(EpubReaderViewModel vm, string? imagePath, out Size size)
    {
        size = default;
        if (string.IsNullOrEmpty(imagePath))
            return false;

        if (_imageSizeCache.TryGetValue(imagePath, out var cached))
        {
            if (cached.HasValue)
            {
                size = cached.Value;
                return true;
            }
            return false;
        }

        try
        {
            var bytes = vm.Book.ReadResourceBytes(imagePath);
            if (bytes is null || bytes.Length == 0)
            {
                _imageSizeCache[imagePath] = null;
                return false;
            }

            using var ms = new MemoryStream(bytes);
            using var bmp = new Bitmap(ms);
            size = bmp.Size;
            _imageSizeCache[imagePath] = size;
            return size.Width > 0 && size.Height > 0;
        }
        catch (Exception ex)
        {
            vm.Log?.Warn("EPUB", $"No se pudo leer el tamaño de la imagen '{imagePath}'", ex);
            _imageSizeCache[imagePath] = null;
            return false;
        }
    }

    private static double ComputeInlineImageHeight(Size imgSize, EpubReaderViewModel vm)
    {
        if (imgSize.Width <= 0 || imgSize.Height <= 0)
            return 1;
        double maxW = Math.Max(100, vm.EffectiveColumnWidth);
        double maxH = Math.Min(520, Math.Max(120, vm.UsableViewportHeight - 24));
        double scale = Math.Min(1.0, Math.Min(maxW / imgSize.Width, maxH / imgSize.Height));
        return Math.Max(1, Math.Ceiling(imgSize.Height * scale));
    }

    internal class ReaderSelectableTextBlock : SelectableTextBlock
    {
        protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

        /// <summary>
        /// When true, pointer selection, keyboard copy (Ctrl+C / Ctrl+Ins) and focus are
        /// coordinated by EpubReaderView across multiple blocks. Suppresses SelectableTextBlock's
        /// built-in focus/selection clearing and single-block copy shortcut.
        /// </summary>
        public bool ExternalSelectionManaged
        {
            get => _externalSelectionManaged;
            set
            {
                _externalSelectionManaged = value;
                Focusable = !value;
            }
        }

        private bool _externalSelectionManaged;

        public ReaderSelectableTextBlock()
        {
            // Disable Avalonia's default TextBox/SelectableTextBlock ContextFlyout so
            // EpubReaderView's shared ContextMenu is always used (including in lazily
            // rendered scroll chunks).
            ContextFlyout = null;
            SelectionBrush = JustifiedParagraphControl.SelectionBrush;
        }

        protected override void OnLostFocus(RoutedEventArgs e)
        {
            // Do not clear selection when focus moves to SelectionToolbar buttons or ContextMenu.
            // EpubReaderView explicitly clears selections when starting a new selection or clicking outside.
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (_externalSelectionManaged)
                return;
            base.OnKeyDown(e);
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if (_externalSelectionManaged)
                return;
            base.OnPointerPressed(e);
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            if (_externalSelectionManaged)
                return;
            base.OnPointerMoved(e);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            if (_externalSelectionManaged)
            {
                if (e.InitialPressMouseButton == MouseButton.Right)
                {
                    var args = new ContextRequestedEventArgs(e);
                    RaiseEvent(args);
                    if (args.Handled)
                        e.Handled = true;
                }
                return;
            }
            base.OnPointerReleased(e);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            // Add a 1px vertical tolerance (keeping height finite so _constraint != (Width, Infinity)
            // from MeasureOverride) so Avalonia's TextLayout never drops the last line when
            // N * LineHeight accumulates a tiny positive IEEE-754 residue (e.g. 15 * 28.8 =
            // 432.0000000000001 > 432), without breaking Avalonia's MeasureOverride re-measurement.
            double arrangeHeight = double.IsFinite(finalSize.Height) ? finalSize.Height + 1.0 : finalSize.Height;
            base.ArrangeOverride(new Size(finalSize.Width, arrangeHeight));
            return finalSize;
        }
    }

    private Control? BuildBlockControl(EpubContentBlock block, EpubReaderViewModel vm, int chapterBlockIndex, bool isTtsActive, EpubBlockKind? prevBlockKind = null)
    {
        Control? result = BuildBlockControlCore(block, vm, chapterBlockIndex, prevBlockKind);
        if (result is not null && vm.EffectiveRespectPublisherCss && block.Style is { HasBoxDecoration: true } box && block.Kind is not (EpubBlockKind.Quote or EpubBlockKind.Image or EpubBlockKind.Divider or EpubBlockKind.Table))
        {
            result = WrapInCssBox(result, box, vm);
        }
        if (result is not null && isTtsActive)
        {
            bool hasLineTracker = vm.TtsTrackingModeIndex > 0 && block.Kind is not EpubBlockKind.Table;
            return new Border
            {
                Background = hasLineTracker ? TtsHighlightSoftBrush : TtsHighlightBrush,
                BorderBrush = TtsHighlightBorderBrush,
                BorderThickness = new Thickness(3, 0, 0, 0),
                CornerRadius = new CornerRadius(0, 6, 6, 0),
                Padding = new Thickness(10, 4, 6, 4),
                Margin = new Thickness(-13, -4, -6, -4),
                Child = result
            };
        }
        return result;
    }

    private static Border WrapInCssBox(Control child, EpubBlockStyle box, EpubReaderViewModel vm)
    {
        Color pageBg = vm.PageBackgroundColor;
        IBrush? bgBrush = null;
        if (!string.IsNullOrEmpty(box.BackgroundHex) && Color.TryParse(box.BackgroundHex, out var rawBg))
            bgBrush = new SolidColorBrush(EpubContrastHelper.AdaptBoxBackground(rawBg, pageBg));

        IBrush borderBrush = vm.PageMutedBrush;
        if (!string.IsNullOrEmpty(box.BorderColorHex) && Color.TryParse(box.BorderColorHex, out var rawBc))
            borderBrush = new SolidColorBrush(EpubContrastHelper.EnsureReadableForeground(rawBc, pageBg, 2.2));

        double bTop = box.BorderTopPx ?? 0;
        double bRight = box.BorderRightPx ?? 0;
        double bBottom = box.BorderBottomPx ?? 0;
        double bLeft = box.BorderLeftPx ?? 0;
        double pTop = box.PaddingTopPx ?? 8;
        double pRight = box.PaddingRightPx ?? 12;
        double pBottom = box.PaddingBottomPx ?? 8;
        double pLeft = box.PaddingLeftPx ?? 12;
        double mTop = box.MarginTopPx ?? 4;
        double mBottom = box.MarginBottomPx ?? vm.EffectiveParagraphSpacing;

        return new Border
        {
            Background = bgBrush,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(bLeft, bTop, bRight, bBottom),
            CornerRadius = new CornerRadius(box.BorderRadiusPx ?? 4),
            Padding = new Thickness(pLeft, pTop, pRight, pBottom),
            Margin = new Thickness(0, mTop, 0, mBottom),
            Child = child
        };
    }

    private Control? BuildBlockControlCore(EpubContentBlock block, EpubReaderViewModel vm, int chapterBlockIndex, EpubBlockKind? prevBlockKind = null)
    {
        switch (block.Kind)
        {
            case EpubBlockKind.Divider:
                return new Border
                {
                    Height = 1,
                    Margin = new Thickness(0, 10),
                    Background = vm.PageMutedBrush,
                    Opacity = 0.35
                };

            case EpubBlockKind.Table:
                return BuildTableControl(block, vm, chapterBlockIndex, _cellWidthCache);

            case EpubBlockKind.Image:
                if (string.IsNullOrEmpty(block.ImagePath)) return null;
                try
                {
                    var bmp = GetOrDecodeImageBitmap(vm, block.ImagePath);
                    if (bmp is null) return null;
                    bool fullPageCover = vm.IsFullPageFirstImage;
                    double inlineMaxW = Math.Max(100, vm.EffectiveColumnWidth);
                    double inlineMaxH = Math.Min(520, Math.Max(120, vm.UsableViewportHeight - 24));
                    return new Border
                    {
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = fullPageCover ? VerticalAlignment.Center : VerticalAlignment.Top,
                        Margin = fullPageCover ? new Thickness(0) : new Thickness(0, 8),
                        CornerRadius = new CornerRadius(4),
                        ClipToBounds = true,
                        Child = fullPageCover
                            ? new Image
                            {
                                Source = bmp,
                                Height = vm.UsableViewportHeight,
                                MaxWidth = vm.UsableViewportWidth,
                                Stretch = Stretch.Uniform
                            }
                            : new Image
                            {
                                Source = bmp,
                                MaxWidth = inlineMaxW,
                                MaxHeight = inlineMaxH,
                                Stretch = Stretch.Uniform,
                                StretchDirection = StretchDirection.DownOnly
                            }
                    };
                }
                catch (Exception ex)
                {
                    vm.Log?.Warn("EPUB", $"No se pudo decodificar la imagen '{block.ImagePath}'", ex);
                    return null;
                }

            case EpubBlockKind.Quote:
            {
                var qStyle = vm.EffectiveRespectPublisherCss ? block.Style : null;
                double qExtraPad = qStyle?.HasBoxDecoration == true
                    ? (qStyle.PaddingLeftPx ?? 14) + (qStyle.PaddingRightPx ?? 14) + (qStyle.BorderLeftPx ?? 3) + (qStyle.BorderRightPx ?? 0)
                    : 31;
                var tb = CreateTextBlock(block, vm, vm.FontSize * 0.96, vm.BaseTextWeight, new Thickness(0), widthOverride: Math.Max(100, vm.EffectiveColumnWidth - qExtraPad), chapterBlockIndex: chapterBlockIndex, prevBlockKind: prevBlockKind);
                Color pageBg = vm.PageBackgroundColor;
                IBrush qBg = vm.PageQuoteBgBrush;
                IBrush qBorder = vm.PageMutedBrush;
                if (qStyle is not null)
                {
                    if (!string.IsNullOrEmpty(qStyle.BackgroundHex) && Color.TryParse(qStyle.BackgroundHex, out var rawBg))
                        qBg = new SolidColorBrush(EpubContrastHelper.AdaptBoxBackground(rawBg, pageBg));
                    if (!string.IsNullOrEmpty(qStyle.BorderColorHex) && Color.TryParse(qStyle.BorderColorHex, out var rawBc))
                        qBorder = new SolidColorBrush(EpubContrastHelper.EnsureReadableForeground(rawBc, pageBg, 2.2));
                }
                return new Border
                {
                    Background = qBg,
                    BorderBrush = qBorder,
                    BorderThickness = qStyle?.HasBoxDecoration == true
                        ? new Thickness(qStyle.BorderLeftPx ?? 3, qStyle.BorderTopPx ?? 0, qStyle.BorderRightPx ?? 0, qStyle.BorderBottomPx ?? 0)
                        : new Thickness(3, 0, 0, 0),
                    CornerRadius = new CornerRadius(qStyle?.BorderRadiusPx ?? 0, qStyle?.BorderRadiusPx ?? 6, qStyle?.BorderRadiusPx ?? 6, qStyle?.BorderRadiusPx ?? 0),
                    Padding = new Thickness(qStyle?.PaddingLeftPx ?? 14, qStyle?.PaddingTopPx ?? 10, qStyle?.PaddingRightPx ?? 14, qStyle?.PaddingBottomPx ?? 10),
                    Margin = new Thickness(0, 0, 0, Math.Max(0, vm.EffectiveParagraphSpacing * 0.5)),
                    Child = tb
                };
            }

            case EpubBlockKind.ListItem:
            {
                string bullet = block.ContinuesFromPreviousPage ? "  " : "• ";
                var tb = CreateTextBlock(block, vm, vm.FontSize, vm.BaseTextWeight, new Thickness(18, 2, 0, 2), prefix: bullet, chapterBlockIndex: chapterBlockIndex, prevBlockKind: prevBlockKind);
                return tb;
            }

            case EpubBlockKind.Heading1:
                return CreateTextBlock(block, vm, vm.FontSize * 1.55, FontWeight.Bold, new Thickness(0, 10, 0, 4), forceLeftAlign: true, chapterBlockIndex: chapterBlockIndex, prevBlockKind: prevBlockKind);

            case EpubBlockKind.Heading2:
                return CreateTextBlock(block, vm, vm.FontSize * 1.32, FontWeight.Bold, new Thickness(0, 8, 0, 3), forceLeftAlign: true, chapterBlockIndex: chapterBlockIndex, prevBlockKind: prevBlockKind);

            case EpubBlockKind.Heading3:
                return CreateTextBlock(block, vm, vm.FontSize * 1.15, vm.Heading3Weight, new Thickness(0, 6, 0, 2), forceLeftAlign: true, chapterBlockIndex: chapterBlockIndex, prevBlockKind: prevBlockKind);

            default:
            {
                double bottomMargin = block.ContinuesOnNextPage ? 0 : vm.EffectiveParagraphSpacing;
                if (vm.EffectiveRespectPublisherCss && block.Style?.HasBoxDecoration == true)
                    bottomMargin = 0;
                return CreateTextBlock(block, vm, vm.FontSize, vm.BaseTextWeight, new Thickness(0, 0, 0, bottomMargin), chapterBlockIndex: chapterBlockIndex, prevBlockKind: prevBlockKind);
            }
        }
    }

    internal static double[] ComputeTableColumnWidths(
        int[] maxLens,
        double?[] shortNaturalWidths,
        double totalTableWidth,
        int cellPaddingH)
    {
        int colCount = maxLens.Length;
        if (colCount == 0) return [];

        double total = Math.Floor(Math.Max(colCount * 32.0, totalTableWidth));
        if (colCount == 1) return [total];

        double minColWidth = Math.Min(36.0, Math.Floor(total / colCount));
        var isShort = new bool[colCount];
        var desired = new double[colCount];
        int starCount = 0;

        for (int c = 0; c < colCount; c++)
        {
            if (maxLens[c] <= 12 && shortNaturalWidths[c].HasValue)
            {
                isShort[c] = true;
                double borderLeft = c > 0 ? 1 : 0;
                desired[c] = Math.Ceiling(shortNaturalWidths[c]!.Value) + cellPaddingH + borderLeft + 4;
            }
            else
            {
                starCount++;
            }
        }

        var widths = new double[colCount];

        if (starCount == 0)
        {
            double sumDesired = desired.Sum();
            if (sumDesired <= total)
            {
                double extra = total - sumDesired;
                double perCol = Math.Floor(extra / colCount);
                for (int c = 0; c < colCount; c++)
                    widths[c] = Math.Max(minColWidth, Math.Floor(desired[c]) + perCol);
            }
            else
            {
                for (int c = 0; c < colCount; c++)
                    widths[c] = Math.Max(minColWidth, Math.Floor(total * (desired[c] / sumDesired)));
            }
        }
        else
        {
            double shortCap = Math.Floor(total * 0.35);
            double sumShort = 0;
            for (int c = 0; c < colCount; c++)
            {
                if (!isShort[c]) continue;
                desired[c] = Math.Clamp(Math.Floor(desired[c]), minColWidth, Math.Max(minColWidth, shortCap));
                sumShort += desired[c];
            }

            double minStarBudget = Math.Min(total * 0.60, starCount * 90.0);
            double maxShortBudget = Math.Max(0, total - minStarBudget);
            if (sumShort > maxShortBudget && sumShort > 0)
            {
                double scale = maxShortBudget / sumShort;
                sumShort = 0;
                for (int c = 0; c < colCount; c++)
                {
                    if (!isShort[c]) continue;
                    desired[c] = Math.Max(minColWidth, Math.Floor(desired[c] * scale));
                    sumShort += desired[c];
                }
            }

            for (int c = 0; c < colCount; c++)
            {
                if (isShort[c])
                    widths[c] = desired[c];
            }

            double remaining = Math.Max(starCount * minColWidth, total - sumShort);
            var weights = new double[colCount];
            double sumWeights = 0;
            for (int c = 0; c < colCount; c++)
            {
                if (isShort[c]) continue;
                weights[c] = Math.Clamp(Math.Sqrt(Math.Max(1, maxLens[c])), 1.0, 6.0);
                sumWeights += weights[c];
            }

            for (int c = 0; c < colCount; c++)
            {
                if (isShort[c]) continue;
                double w = sumWeights > 0 ? weights[c] / sumWeights : 1.0 / starCount;
                widths[c] = Math.Max(minColWidth, Math.Floor(remaining * w));
            }
        }

        // Normalize to exact integer sum == total.
        for (int c = 0; c < colCount; c++)
            widths[c] = Math.Max(minColWidth, Math.Floor(widths[c]));

        double currentSum = widths.Sum();
        if (currentSum < total)
        {
            var order = Enumerable.Range(0, colCount)
                .OrderByDescending(c => isShort[c] ? -1 : maxLens[c])
                .ToArray();
            int idx = 0;
            while (currentSum < total)
            {
                widths[order[idx % colCount]] += 1;
                currentSum += 1;
                idx++;
            }
        }
        else if (currentSum > total)
        {
            while (currentSum > total)
            {
                int widest = -1;
                double widestVal = minColWidth;
                for (int c = 0; c < colCount; c++)
                {
                    if (widths[c] > widestVal)
                    {
                        widestVal = widths[c];
                        widest = c;
                    }
                }
                if (widest < 0) break;
                widths[widest] -= 1;
                currentSum -= 1;
            }
        }

        return widths;
    }

    internal sealed class TableCellTextBlock : ReaderSelectableTextBlock
    {
        public int RowIndex { get; init; }
        public int ColumnIndex { get; init; }
        public int CellIndex { get; init; }

        protected override Size MeasureOverride(Size availableSize)
        {
            // Reserve a small horizontal margin during Measure (when width is finite) so
            // fractional-DPI Grid/Border pixel rounding during Arrange can never narrow the
            // text area below the measured width and introduce an extra wrapped line.
            double measureWidth = double.IsFinite(availableSize.Width) && availableSize.Width > 4
                ? availableSize.Width - 2.0
                : availableSize.Width;
            var measured = base.MeasureOverride(new Size(measureWidth, double.PositiveInfinity));
            return new Size(measured.Width, Math.Ceiling(measured.Height) + 1);
        }
    }

    internal static Control? BuildTableControl(EpubContentBlock block, EpubReaderViewModel vm, int chapterBlockIndex,
        Dictionary<(string Text, string FontFamily, double FontSize, double LineHeight, FontWeight Weight), double>? cellWidthCache = null)
    {
        var rows = block.TableRows;
        if (rows is null || rows.Count == 0) return null;

        int colCount = rows.Max(r => r.Cells.Count);
        if (colCount == 0) return null;

        // Compute max text length per column.
        var maxLens = new int[colCount];
        foreach (var r in rows)
        {
            for (int c = 0; c < r.Cells.Count; c++)
            {
                int len = r.Cells[c].Inlines.Sum(s => s.Text.Length);
                if (len > maxLens[c]) maxLens[c] = len;
            }
        }

        Color fgColor = (vm.PageTextBrush as ISolidColorBrush)?.Color ?? Colors.Gray;
        var borderBrush = new SolidColorBrush(Color.FromArgb(65, fgColor.R, fgColor.G, fgColor.B));
        var headerBg = new SolidColorBrush(Color.FromArgb(36, fgColor.R, fgColor.G, fgColor.B));
        var zebraBg = new SolidColorBrush(Color.FromArgb(14, fgColor.R, fgColor.G, fgColor.B));

        double cellFontSize = Math.Max(11, vm.FontSize * 0.90);
        double cellLineHeight = Math.Ceiling(cellFontSize * vm.LineHeight);
        int padH = colCount >= 6 ? 6 : 10;
        int cellPaddingH = padH * 2;
        double totalTableWidth = Math.Floor(Math.Max(200, vm.EffectiveColumnWidth - 2));

        var cellTbs = new SelectableTextBlock[rows.Count, colCount];
        var cellTexts = new string[rows.Count, colCount];
        for (int r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            for (int c = 0; c < colCount; c++)
            {
                var cell = c < row.Cells.Count ? row.Cells[c] : new EpubTableCell([]);
                var align = cell.Alignment switch
                {
                    EpubTableAlignment.Center => TextAlignment.Center,
                    EpubTableAlignment.Right => TextAlignment.Right,
                    _ => TextAlignment.Left
                };
                FontWeight baseWeight = row.IsHeader ? vm.TableHeaderWeight : vm.BaseTextWeight;
                string cellText = string.Concat(cell.Inlines.Select(s => s.Text));
                cellTexts[r, c] = cellText;
                var cellHighlights = CollectTextHighlights(cellText, vm, chapterBlockIndex, isTableCell: true);
                var tb = BuildSingleSelectableText(
                    cell.Inlines,
                    vm,
                    cellFontSize,
                    baseWeight,
                    new Thickness(0),
                    align,
                    double.NaN,
                    highlights: cellHighlights,
                    target: new TableCellTextBlock
                    {
                        RowIndex = r,
                        ColumnIndex = c,
                        CellIndex = r * colCount + c
                    });
                tb.LineHeight = cellLineHeight;
                tb.Tag = chapterBlockIndex;
                tb.HorizontalAlignment = HorizontalAlignment.Stretch;
                tb.VerticalAlignment = VerticalAlignment.Center;
                cellTbs[r, c] = tb;
            }
        }

        var shortNaturalWidths = new double?[colCount];
        if (colCount > 1)
        {
            for (int c = 0; c < colCount; c++)
            {
                if (maxLens[c] > 12) continue;
                double maxW = 0;
                for (int r = 0; r < rows.Count; r++)
                {
                    var tb = cellTbs[r, c];
                    // EBOOK-08 / EPUB-06: usar cellText + FontFamily en la clave (tb.Text es null con Inlines).
                    var key = BuildCellWidthCacheKey(
                        cellTexts[r, c],
                        vm.ReaderFontFamily.Name,
                        cellFontSize,
                        cellLineHeight,
                        rows[r].IsHeader ? vm.TableHeaderWeight : vm.BaseTextWeight);
                    double natW = 0;
                    if (cellWidthCache is null || !cellWidthCache.TryGetValue(key, out natW))
                    {
                        tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        natW = tb.DesiredSize.Width;
                        cellWidthCache?[key] = natW;
                    }
                    if (natW > maxW) maxW = natW;
                }
                shortNaturalWidths[c] = maxW;
            }
        }

        var colWidths = ComputeTableColumnWidths(maxLens, shortNaturalWidths, totalTableWidth, cellPaddingH);

        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        for (int c = 0; c < colCount; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition(colWidths[c], GridUnitType.Star));
        for (int r = 0; r < rows.Count; r++)
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        for (int r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            for (int c = 0; c < colCount; c++)
            {
                int borderLeft = c > 0 ? 1 : 0;
                var tb = cellTbs[r, c];
                tb.InvalidateMeasure();

                IBrush? cellBg = row.IsHeader
                    ? headerBg
                    : (r % 2 == 0 ? zebraBg : Brushes.Transparent);

                var cellBorder = new Border
                {
                    Background = cellBg,
                    BorderBrush = borderBrush,
                    BorderThickness = new Thickness(borderLeft, r > 0 ? 1 : 0, 0, 0),
                    Padding = new Thickness(padH, 6),
                    Child = tb
                };
                Grid.SetRow(cellBorder, r);
                Grid.SetColumn(cellBorder, c);
                grid.Children.Add(cellBorder);
            }
        }

        return new Border
        {
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Margin = new Thickness(0, 6, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = grid
        };
    }

    private static bool HasLinksOrSuperscripts(EpubContentBlock block)
    {
        foreach (var s in block.Inlines)
        {
            if (!string.IsNullOrEmpty(s.LinkHref) || s.IsSuperscript)
                return true;
        }
        return false;
    }

    private static bool HasCssInlineStyles(EpubContentBlock block)
    {
        foreach (var s in block.Inlines)
        {
            if (!string.IsNullOrEmpty(s.ColorHex) ||
                !string.IsNullOrEmpty(s.BackgroundHex) ||
                s.Strikethrough ||
                s.SmallCaps ||
                (s.FontScale.HasValue && Math.Abs(s.FontScale.Value - 1.0) > 0.02))
                return true;
        }
        return false;
    }

    private static Control CreateTextBlock(
        EpubContentBlock block,
        EpubReaderViewModel vm,
        double fontSize,
        FontWeight baseWeight,
        Thickness margin,
        string? prefix = null,
        bool forceLeftAlign = false,
        double? widthOverride = null,
        int chapterBlockIndex = -1,
        EpubBlockKind? prevBlockKind = null)
    {
        var style = vm.EffectiveRespectPublisherCss ? block.Style : null;
        double effFontSize = style?.FontScale is double fs ? fontSize * fs : fontSize;
        double targetWidth = widthOverride ?? Math.Max(100, vm.EffectiveColumnWidth - margin.Left - margin.Right);
        if (style?.HasBoxDecoration == true && widthOverride is null && block.Kind is not EpubBlockKind.Quote)
        {
            double boxExtra = (style.PaddingLeftPx ?? 12) + (style.PaddingRightPx ?? 12) + (style.BorderLeftPx ?? 0) + (style.BorderRightPx ?? 0);
            targetWidth = Math.Max(100, targetWidth - boxExtra);
        }

        var highlights = CollectBlockHighlights(block, vm, chapterBlockIndex, prefix);

        // Determine effective text alignment
        TextAlignment alignment = forceLeftAlign
            ? TextAlignment.Left
            : (vm.JustifyText ? TextAlignment.Justify : TextAlignment.Left);
        if (style is not null && style.TextAlign != EpubTextAlign.Inherit)
        {
            alignment = style.TextAlign switch
            {
                EpubTextAlign.Left => TextAlignment.Left,
                EpubTextAlign.Center => TextAlignment.Center,
                EpubTextAlign.Right => TextAlignment.Right,
                EpubTextAlign.Justify => TextAlignment.Justify,
                _ => alignment
            };
        }

        // Determine first-line indent (never re-indent continuation pages, headings, quotes, or centered/right blocks)
        double indentPx = 0;
        if (block.Kind == EpubBlockKind.Paragraph &&
            !block.ContinuesFromPreviousPage &&
            alignment is TextAlignment.Left or TextAlignment.Justify)
        {
            if (style?.TextIndentEm is double cssIndent)
            {
                indentPx = cssIndent * effFontSize;
            }
            else if (vm.EffectiveFirstLineIndent > 0.01 &&
                     prevBlockKind is not (EpubBlockKind.Heading1 or EpubBlockKind.Heading2 or EpubBlockKind.Heading3 or EpubBlockKind.Divider))
            {
                indentPx = vm.EffectiveFirstLineIndent * effFontSize;
            }
        }

        Color pageBg = vm.PageBackgroundColor;
        IBrush fgBrush = vm.PageTextBrush;
        if (style is not null && !string.IsNullOrEmpty(style.ColorHex) && Color.TryParse(style.ColorHex, out var rawBlockFg))
            fgBrush = new SolidColorBrush(EpubContrastHelper.EnsureReadableForeground(rawBlockFg, pageBg));

        bool hasCssInline = vm.EffectiveRespectPublisherCss && HasCssInlineStyles(block);
        bool hasLinksOrSup = HasLinksOrSuperscripts(block);
        bool isTtsTrackedBlock = vm.TtsTrackingModeIndex > 0 && vm.TtsActiveBlock is not null && ReferenceEquals(block, vm.TtsActiveBlock);
        bool useRichControl =
            alignment == TextAlignment.Justify ||
            alignment is TextAlignment.Center or TextAlignment.Right ||
            indentPx > 0.1 ||
            hasCssInline ||
            hasLinksOrSup ||
            isTtsTrackedBlock;

        if (!useRichControl)
        {
            var stb = BuildSingleSelectableText(block.Inlines, vm, effFontSize, baseWeight, margin, TextAlignment.Left, targetWidth, prefix, highlights);
            stb.Foreground = fgBrush;
            stb.Tag = chapterBlockIndex;
            return stb;
        }

        EpubHyphenator? hyphenator = (vm.EffectiveHyphenation && alignment == TextAlignment.Justify)
            ? EpubHyphenator.GetForLanguage(vm.EffectiveLanguage)
            : null;

        var jpc = new JustifiedParagraphControl(
            block.Inlines,
            vm.ReaderFontFamily,
            effFontSize,
            effFontSize * vm.LineHeight,
            baseWeight,
            fgBrush,
            targetWidth,
            margin,
            prefix,
            justifyLastLine: block.ContinuesOnNextPage && alignment == TextAlignment.Justify,
            alignment: alignment,
            firstLineIndent: indentPx,
            hyphenator: hyphenator,
            applyInlineColors: vm.EffectiveRespectPublisherCss,
            pageBgColor: pageBg)
        {
            Tag = chapterBlockIndex
        };
        if (highlights.Count > 0)
            jpc.SetHighlights(highlights);
        return jpc;
    }

    private static List<(int Start, int End, IBrush Brush)> CollectBlockHighlights(
        EpubContentBlock block,
        EpubReaderViewModel vm,
        int chapterBlockIndex,
        string? prefix)
    {
        string fullText = (prefix ?? "") + EpubReaderViewModel.ExtractRawText(block);
        return CollectTextHighlights(fullText, vm, chapterBlockIndex);
    }

    private static List<(int Start, int End, IBrush Brush)> CollectTextHighlights(
        string fullText,
        EpubReaderViewModel vm,
        int chapterBlockIndex,
        bool isTableCell = false)
        => CollectTextHighlightsCore(
            fullText,
            vm.ShowHighlights ? vm.Highlights : null,
            vm.CurrentChapterIndex,
            chapterBlockIndex,
            vm.IsSearchOpen ? vm.SearchQuery : null,
            vm.SearchCaseSensitive,
            isTableCell);

    internal static List<(int Start, int End, IBrush Brush)> CollectTextHighlightsCore(
        string fullText,
        IReadOnlyList<LupasReader.Data.EbookHighlightEntry>? highlights,
        int currentChapterIndex,
        int chapterBlockIndex,
        string? searchQuery,
        bool searchCaseSensitive,
        bool isTableCell = false)
    {
        var list = new List<(int Start, int End, IBrush Brush)>();
        if (string.IsNullOrEmpty(fullText)) return list;

        if (highlights is not null)
        {
            foreach (var h in highlights)
            {
                if (h.ChapterIndex != currentChapterIndex)
                    continue;
                if (!Color.TryParse(h.ColorHex, out var col))
                    continue;

                var brush = new SolidColorBrush(Color.FromArgb(110, col.R, col.G, col.B));
                int hStartBlock = h.BlockIndex;
                int hEndBlock = h.EffectiveEndBlockIndex;

                if (isTableCell)
                {
                    if (hStartBlock != chapterBlockIndex && (hStartBlock < 0 || hEndBlock < chapterBlockIndex || hStartBlock > chapterBlockIndex))
                        continue;
                    if (string.IsNullOrWhiteSpace(h.SelectedText))
                        continue;

                    string trimmedCell = fullText.Trim();
                    if (h.SelectedText.Contains('\t') || h.SelectedText.Contains('\n'))
                    {
                        foreach (var seg in h.SelectedText.Split(['\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                        {
                            string tSeg = seg.Trim();
                            if (tSeg.Length == 0) continue;
                            int segIdx = fullText.IndexOf(tSeg, StringComparison.Ordinal);
                            if (segIdx >= 0)
                                list.Add((segIdx, segIdx + tSeg.Length, brush));
                        }
                        continue;
                    }

                    if (hStartBlock == chapterBlockIndex && hEndBlock == chapterBlockIndex &&
                        h.EndChar > h.StartChar && h.EndChar <= fullText.Length)
                    {
                        string slice = fullText[h.StartChar..h.EndChar].Trim();
                        if (string.Equals(slice, h.SelectedText.Trim(), StringComparison.Ordinal))
                            list.Add((h.StartChar, h.EndChar, brush));
                    }
                    else if (hStartBlock >= 0 && hEndBlock > hStartBlock &&
                             trimmedCell.Length > 0 &&
                             h.SelectedText.Contains(trimmedCell, StringComparison.Ordinal))
                    {
                        list.Add((0, fullText.Length, brush));
                    }
                    continue;
                }

                if (hStartBlock >= 0 && hEndBlock > hStartBlock)
                {
                    if (chapterBlockIndex < hStartBlock || chapterBlockIndex > hEndBlock)
                        continue;

                    int segStart = chapterBlockIndex == hStartBlock
                        ? Math.Clamp(h.StartChar, 0, fullText.Length)
                        : 0;
                    int segEnd = chapterBlockIndex == hEndBlock
                        ? Math.Clamp(h.EndChar, 0, fullText.Length)
                        : fullText.Length;

                    if (segEnd > segStart)
                        list.Add((segStart, segEnd, brush));
                    continue;
                }

                bool matched = false;

                if (chapterBlockIndex >= 0 && hStartBlock == chapterBlockIndex &&
                    h.EndChar > h.StartChar && h.EndChar <= fullText.Length)
                {
                    string slice = fullText[h.StartChar..h.EndChar].Trim();
                    if (string.Equals(slice, h.SelectedText.Trim(), StringComparison.Ordinal))
                    {
                        list.Add((h.StartChar, h.EndChar, brush));
                        matched = true;
                    }
                }

                if (!matched && !string.IsNullOrWhiteSpace(h.SelectedText) &&
                    (hStartBlock == chapterBlockIndex || hStartBlock < 0))
                {
                    int firstIdx = fullText.IndexOf(h.SelectedText, StringComparison.Ordinal);
                    if (firstIdx >= 0)
                    {
                        int secondIdx = fullText.IndexOf(h.SelectedText, firstIdx + 1, StringComparison.Ordinal);
                        if (secondIdx < 0)
                        {
                            // Unique match in block — safe fallback.
                            list.Add((firstIdx, firstIdx + h.SelectedText.Length, brush));
                        }
                        else if (h.StartChar > 0)
                        {
                            // Disambiguate repeated text using proximity to saved StartChar; reject ties.
                            int bestIdx = firstIdx;
                            int bestDist = Math.Abs(firstIdx - h.StartChar);
                            bool tied = false;
                            int pos = secondIdx;
                            while (pos >= 0)
                            {
                                int dist = Math.Abs(pos - h.StartChar);
                                if (dist < bestDist)
                                {
                                    bestDist = dist;
                                    bestIdx = pos;
                                    tied = false;
                                }
                                else if (dist == bestDist)
                                {
                                    tied = true;
                                }
                                pos = fullText.IndexOf(h.SelectedText, pos + 1, StringComparison.Ordinal);
                            }
                            if (!tied)
                                list.Add((bestIdx, bestIdx + h.SelectedText.Length, brush));
                        }
                    }
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            var cmp = searchCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            int pos = 0;
            while ((pos = fullText.IndexOf(searchQuery, pos, cmp)) >= 0)
            {
                list.Add((pos, pos + searchQuery.Length, SearchMatchBrush));
                pos += Math.Max(1, searchQuery.Length);
            }
        }

        return list;
    }

    private static SelectableTextBlock BuildSingleSelectableText(
        IReadOnlyList<EpubInlineSpan> spans,
        EpubReaderViewModel vm,
        double fontSize,
        FontWeight baseWeight,
        Thickness margin,
        TextAlignment alignment,
        double width,
        string? prefix = null,
        IReadOnlyList<(int Start, int End, IBrush Brush)>? highlights = null,
        SelectableTextBlock? target = null)
    {
        var tb = target ?? new ReaderSelectableTextBlock();
        tb.FontFamily = vm.ReaderFontFamily;
        tb.FontSize = fontSize;
        tb.LineHeight = fontSize * vm.LineHeight;
        tb.FontWeight = baseWeight;
        tb.Foreground = vm.PageTextBrush;
        tb.TextWrapping = TextWrapping.Wrap;
        tb.TextAlignment = alignment;
        tb.Width = width;
        tb.Margin = margin;

        var inlines = tb.Inlines ??= new InlineCollection();
        int offset = 0;
        if (!string.IsNullOrEmpty(prefix))
        {
            inlines.Add(new Run(prefix));
            offset += prefix.Length;
        }

        foreach (var span in spans)
        {
            if (highlights is null || highlights.Count == 0)
            {
                inlines.Add(BuildStyledRun(span, span.Text, null));
                offset += span.Text.Length;
                continue;
            }

            int spanStart = offset;
            int spanEnd = spanStart + span.Text.Length;
            var boundaries = new SortedSet<int> { spanStart, spanEnd };
            foreach (var h in highlights)
            {
                if (h.Start > spanStart && h.Start < spanEnd) boundaries.Add(h.Start);
                if (h.End > spanStart && h.End < spanEnd) boundaries.Add(h.End);
            }

            var pts = boundaries.ToArray();
            for (int i = 0; i < pts.Length - 1; i++)
            {
                int segS = pts[i];
                int segE = pts[i + 1];
                if (segE <= segS) continue;
                IBrush? bg = null;
                foreach (var h in highlights)
                {
                    if (h.Start <= segS && h.End >= segE)
                        bg = h.Brush;
                }
                inlines.Add(BuildStyledRun(span, span.Text[(segS - spanStart)..(segE - spanStart)], bg));
            }
            offset = spanEnd;
        }

        return tb;
    }

    private static Run BuildStyledRun(EpubInlineSpan span, string text, IBrush? background)
    {
        var run = new Run(text);
        if (span.Bold) run.FontWeight = FontWeight.Bold;
        if (span.Italic) run.FontStyle = FontStyle.Italic;
        if (span.Underline) run.TextDecorations = TextDecorations.Underline;
        if (span.Code) run.FontFamily = MonospaceFontFamily;
        if (background is not null) run.Background = background;
        return run;
    }
}
