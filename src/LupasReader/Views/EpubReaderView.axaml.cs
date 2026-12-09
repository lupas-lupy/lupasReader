using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LupasReader.Controls;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;

namespace LupasReader.Views;

public partial class EpubReaderView : UserControl
{
    private const double EdgeRevealZonePx = 16.0;

    private EpubReaderViewModel? _vm;
    private bool _isResizingToc;
    private Point _resizeStartPos;
    private double _resizeStartWidth;
    private Point? _paginatedPressPos;
    private readonly DispatcherTimer _topHideTimer;
    private readonly DispatcherTimer _bottomHideTimer;
    private readonly Dictionary<string, Size?> _imageSizeCache = new(StringComparer.OrdinalIgnoreCase);

    public EpubReaderView()
    {
        InitializeComponent();

        _topHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _topHideTimer.Tick += (_, _) => OnHideTimerTick(isTop: true);

        _bottomHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _bottomHideTimer.Tick += (_, _) => OnHideTimerTick(isTop: false);

        DataContextChanged += (_, _) => AttachVm(DataContext as EpubReaderViewModel);
        ReadingHost.SizeChanged += (_, e) =>
        {
            if (_vm is null) return;
            _vm.UpdateViewportSize(e.NewSize.Width, e.NewSize.Height);
            if (_vm.IsScrollMode && (_vm.JustifyText || _vm.IsFullPageFirstImage))
                RenderBlocks();
        };

        AddHandler(PointerMovedEvent, OnRootPointerMoved, RoutingStrategies.Tunnel);
        PointerExited += OnRootPointerExited;
        ReadingHost.AddHandler(PointerPressedEvent, (_, args) =>
        {
            if (args.Source is Visual v &&
                (v is SelectableTextBlock || v.FindAncestorOfType<SelectableTextBlock>() is not null ||
                 v is JustifiedParagraphControl || v.FindAncestorOfType<JustifiedParagraphControl>() is not null))
            {
                return;
            }
            ReadingHost.Focus();
        }, RoutingStrategies.Tunnel);
    }

    private void AttachVm(EpubReaderViewModel? vm)
    {
        if (_vm is not null)
        {
            _vm.ContentUpdated -= OnContentUpdated;
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.PageHeightMeasurer = null;
        }

        _vm = vm;
        _imageSizeCache.Clear();
        if (_vm is not null)
        {
            _vm.ContentUpdated += OnContentUpdated;
            _vm.PropertyChanged += OnVmPropertyChanged;
            _vm.PageHeightMeasurer = blocks => MeasurePageHeight(blocks, _vm);
            _vm.UpdateViewportSize(ReadingHost.Bounds.Width, ReadingHost.Bounds.Height);
            RenderBlocks();
            UpdateFullscreenBarsOverlay();
        }
        else
        {
            ScrollBlocksPanel.Children.Clear();
            PaginatedBlocksPanel.Children.Clear();
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null) return;
        if (e.PropertyName is nameof(EpubReaderViewModel.ShowBars) or nameof(EpubReaderViewModel.IsFullscreen))
        {
            Dispatcher.UIThread.Post(UpdateFullscreenBarsOverlay);
        }
        else if (e.PropertyName == nameof(EpubReaderViewModel.IsOptionsOpen) && !_vm.IsOptionsOpen)
        {
            Dispatcher.UIThread.Post(() => ReadingHost.Focus(), DispatcherPriority.Input);
        }
        else if (e.PropertyName == nameof(EpubReaderViewModel.PagePadding) && _vm.IsScrollMode && _vm.IsFullPageFirstImage)
        {
            Dispatcher.UIThread.Post(RenderBlocks);
        }
    }

    private void OnContentUpdated()
    {
        Dispatcher.UIThread.Post(() =>
        {
            RenderBlocks();
            if (_vm?.IsScrollMode == true)
                ChapterScroll.Offset = new Vector(0, 0);
        });
    }

    private void RenderBlocks()
    {
        if (_vm is null) return;
        var targetPanel = _vm.IsPaginatedMode ? PaginatedBlocksPanel : ScrollBlocksPanel;
        var otherPanel = _vm.IsPaginatedMode ? ScrollBlocksPanel : PaginatedBlocksPanel;
        otherPanel.Children.Clear();
        targetPanel.Children.Clear();

        PopulateBlocksPanel(targetPanel, _vm.VisibleBlocks, _vm, forMeasurement: false);

        foreach (var jpc in targetPanel.GetVisualDescendants().OfType<JustifiedParagraphControl>())
        {
            var current = jpc;
            current.SelectionStarted += () =>
            {
                foreach (var other in targetPanel.GetVisualDescendants().OfType<JustifiedParagraphControl>())
                {
                    if (!ReferenceEquals(other, current))
                        other.ClearSelection();
                }
                foreach (var stb in targetPanel.GetVisualDescendants().OfType<SelectableTextBlock>())
                {
                    stb.ClearSelection();
                }
            };
        }
    }

    public async Task<bool> TryCopySelectedTextAsync()
    {
        if (_vm is null) return false;
        var targetPanel = _vm.IsPaginatedMode ? PaginatedBlocksPanel : ScrollBlocksPanel;

        var selectedParts = new List<string>();
        foreach (var ctrl in targetPanel.GetVisualDescendants())
        {
            if (ctrl is JustifiedParagraphControl jpc && jpc.HasSelection)
                selectedParts.Add(jpc.SelectedText);
            else if (ctrl is SelectableTextBlock stb && !string.IsNullOrEmpty(stb.SelectedText))
                selectedParts.Add(stb.SelectedText);
        }

        if (selectedParts.Count == 0) return false;

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return false;

        await clipboard.SetTextAsync(string.Join(Environment.NewLine + Environment.NewLine, selectedParts));
        return true;
    }

    private void PopulateBlocksPanel(
        Panel panel,
        IReadOnlyList<EpubContentBlock> blocks,
        EpubReaderViewModel vm,
        bool forMeasurement)
    {
        var textRunGroup = new List<EpubContentBlock>();

        void FlushTextGroup()
        {
            if (textRunGroup.Count == 0) return;
            panel.Children.Add(BuildGroupedSelectableText(textRunGroup, vm));
            textRunGroup.Clear();
        }

        foreach (var block in blocks)
        {
            if (vm.JustifyText || block.Kind is EpubBlockKind.Image or EpubBlockKind.Quote or EpubBlockKind.Divider)
            {
                FlushTextGroup();
                Control? ctrl;
                if (block.Kind == EpubBlockKind.Image && forMeasurement)
                {
                    ctrl = TryGetImageSize(vm, block.ImagePath, out var imgSize)
                        ? new Border { Height = ComputeInlineImageHeight(imgSize, vm), Margin = new Thickness(0, 8) }
                        : null;
                }
                else
                {
                    ctrl = BuildBlockControl(block, vm);
                }
                if (ctrl is not null)
                    panel.Children.Add(ctrl);
            }
            else
            {
                textRunGroup.Add(block);
            }
        }

        FlushTextGroup();
    }

    private double MeasurePageHeight(IReadOnlyList<EpubContentBlock> blocks, EpubReaderViewModel vm)
    {
        if (blocks.Count == 0) return 0;
        double colWidth = vm.EffectiveColumnWidth;
        var panel = new StackPanel
        {
            Spacing = 12,
            Width = colWidth
        };
        PopulateBlocksPanel(panel, blocks, vm, forMeasurement: true);
        panel.Measure(new Size(colWidth, double.PositiveInfinity));
        return panel.DesiredSize.Height;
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

        var bytes = vm.Book.ReadResourceBytes(imagePath);
        if (bytes is null || bytes.Length == 0)
        {
            _imageSizeCache[imagePath] = null;
            return false;
        }

        try
        {
            using var ms = new MemoryStream(bytes);
            using var bmp = new Bitmap(ms);
            size = bmp.Size;
            _imageSizeCache[imagePath] = size;
            return size.Width > 0 && size.Height > 0;
        }
        catch
        {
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

    private static SelectableTextBlock BuildGroupedSelectableText(IReadOnlyList<EpubContentBlock> group, EpubReaderViewModel vm)
    {
        var tb = new SelectableTextBlock
        {
            FontFamily = vm.ReaderFontFamily,
            FontSize = vm.FontSize,
            LineHeight = vm.FontSize * vm.LineHeight,
            Foreground = vm.PageTextBrush,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = vm.JustifyText ? TextAlignment.Justify : TextAlignment.Left
        };

        var inlines = tb.Inlines ??= new InlineCollection();
        for (int b = 0; b < group.Count; b++)
        {
            var block = group[b];
            if (b > 0)
            {
                inlines.Add(new Run("\n\n"));
            }

            double scale = block.Kind switch
            {
                EpubBlockKind.Heading1 => 1.55,
                EpubBlockKind.Heading2 => 1.32,
                EpubBlockKind.Heading3 => 1.15,
                _ => 1.0
            };
            FontWeight blockWeight = block.Kind switch
            {
                EpubBlockKind.Heading1 or EpubBlockKind.Heading2 => FontWeight.Bold,
                EpubBlockKind.Heading3 => FontWeight.SemiBold,
                _ => FontWeight.Normal
            };

            if (block.Kind == EpubBlockKind.ListItem)
            {
                inlines.Add(new Run("• ")
                {
                    FontSize = vm.FontSize * scale,
                    FontWeight = blockWeight
                });
            }

            foreach (var span in block.Inlines)
            {
                var run = new Run(span.Text)
                {
                    FontSize = vm.FontSize * scale,
                    FontWeight = span.Bold ? FontWeight.Bold : blockWeight
                };
                if (span.Italic) run.FontStyle = FontStyle.Italic;
                if (span.Underline) run.TextDecorations = TextDecorations.Underline;
                if (span.Code)
                    run.FontFamily = new FontFamily("Cascadia Code, Consolas, Courier New, monospace");
                inlines.Add(run);
            }
        }

        return tb;
    }

    private Control? BuildBlockControl(EpubContentBlock block, EpubReaderViewModel vm)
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

            case EpubBlockKind.Image:
                if (string.IsNullOrEmpty(block.ImagePath)) return null;
                var bytes = vm.Book.ReadResourceBytes(block.ImagePath);
                if (bytes is null || bytes.Length == 0) return null;
                try
                {
                    using var ms = new MemoryStream(bytes);
                    var bmp = new Bitmap(ms);
                    if (!_imageSizeCache.ContainsKey(block.ImagePath))
                        _imageSizeCache[block.ImagePath] = bmp.Size;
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
                catch
                {
                    return null;
                }

            case EpubBlockKind.Quote:
            {
                var tb = CreateTextBlock(block, vm, vm.FontSize * 0.96, FontWeight.Normal, new Thickness(0), widthOverride: Math.Max(100, vm.EffectiveColumnWidth - 31));
                return new Border
                {
                    Background = vm.PageQuoteBgBrush,
                    BorderBrush = vm.PageMutedBrush,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    CornerRadius = new CornerRadius(0, 6, 6, 0),
                    Padding = new Thickness(14, 10),
                    Child = tb
                };
            }

            case EpubBlockKind.ListItem:
            {
                var tb = CreateTextBlock(block, vm, vm.FontSize, FontWeight.Normal, new Thickness(18, 2, 0, 2), prefix: "• ");
                return tb;
            }

            case EpubBlockKind.Heading1:
                return CreateTextBlock(block, vm, vm.FontSize * 1.55, FontWeight.Bold, new Thickness(0, 10, 0, 4), forceLeftAlign: true);

            case EpubBlockKind.Heading2:
                return CreateTextBlock(block, vm, vm.FontSize * 1.32, FontWeight.Bold, new Thickness(0, 8, 0, 3), forceLeftAlign: true);

            case EpubBlockKind.Heading3:
                return CreateTextBlock(block, vm, vm.FontSize * 1.15, FontWeight.SemiBold, new Thickness(0, 6, 0, 2), forceLeftAlign: true);

            default:
                return CreateTextBlock(block, vm, vm.FontSize, FontWeight.Normal, new Thickness(0, 0, 0, 2));
        }
    }

    private static Control CreateTextBlock(
        EpubContentBlock block,
        EpubReaderViewModel vm,
        double fontSize,
        FontWeight baseWeight,
        Thickness margin,
        string? prefix = null,
        bool forceLeftAlign = false,
        double? widthOverride = null)
    {
        double targetWidth = widthOverride ?? Math.Max(100, vm.EffectiveColumnWidth - margin.Left - margin.Right);

        if (forceLeftAlign || !vm.JustifyText)
            return BuildSingleSelectableText(block.Inlines, vm, fontSize, baseWeight, margin, TextAlignment.Left, targetWidth, prefix);

        return new JustifiedParagraphControl(
            block.Inlines,
            vm.ReaderFontFamily,
            fontSize,
            fontSize * vm.LineHeight,
            baseWeight,
            vm.PageTextBrush,
            targetWidth,
            margin,
            prefix,
            justifyLastLine: block.ContinuesOnNextPage);
    }

    private static SelectableTextBlock BuildSingleSelectableText(
        IReadOnlyList<EpubInlineSpan> spans,
        EpubReaderViewModel vm,
        double fontSize,
        FontWeight baseWeight,
        Thickness margin,
        TextAlignment alignment,
        double width,
        string? prefix = null)
    {
        var tb = new SelectableTextBlock
        {
            FontFamily = vm.ReaderFontFamily,
            FontSize = fontSize,
            LineHeight = fontSize * vm.LineHeight,
            FontWeight = baseWeight,
            Foreground = vm.PageTextBrush,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = alignment,
            Width = width,
            Margin = margin
        };

        var inlines = tb.Inlines ??= new InlineCollection();
        if (!string.IsNullOrEmpty(prefix))
            inlines.Add(new Run(prefix));

        foreach (var span in spans)
        {
            var run = new Run(span.Text);
            if (span.Bold) run.FontWeight = FontWeight.Bold;
            if (span.Italic) run.FontStyle = FontStyle.Italic;
            if (span.Underline) run.TextDecorations = TextDecorations.Underline;
            if (span.Code)
                run.FontFamily = new FontFamily("Cascadia Code, Consolas, Courier New, monospace");
            inlines.Add(run);
        }

        return tb;
    }

    private void UpdateFullscreenBarsOverlay()
    {
        if (_vm is null) return;
        _topHideTimer.Stop();
        _bottomHideTimer.Stop();

        if (_vm.ShowBars)
        {
            TopToolbar.Opacity = 1;
            TopToolbar.IsHitTestVisible = true;
            BottomBar.Opacity = 1;
            BottomBar.IsHitTestVisible = true;
        }
        else
        {
            TopToolbar.Opacity = 0;
            TopToolbar.IsHitTestVisible = false;
            BottomBar.Opacity = 0;
            BottomBar.IsHitTestVisible = false;
        }
    }

    private void OnRootPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_vm is null || _vm.ShowBars) return;
        var pos = e.GetPosition(RootGrid);
        double h = RootGrid.Bounds.Height;
        if (h <= 0) return;

        bool inTopZone = pos.Y <= EdgeRevealZonePx || (TopToolbar.IsHitTestVisible && pos.Y <= TopToolbar.Bounds.Height + 6);
        bool inBottomZone = pos.Y >= h - EdgeRevealZonePx || (BottomBar.IsHitTestVisible && pos.Y >= h - BottomBar.Bounds.Height - 6);

        if (inTopZone)
        {
            _topHideTimer.Stop();
            TopToolbar.Opacity = 1;
            TopToolbar.IsHitTestVisible = true;
        }
        else if (TopToolbar.IsHitTestVisible && !_topHideTimer.IsEnabled)
        {
            _topHideTimer.Start();
        }

        if (inBottomZone)
        {
            _bottomHideTimer.Stop();
            BottomBar.Opacity = 1;
            BottomBar.IsHitTestVisible = true;
        }
        else if (BottomBar.IsHitTestVisible && !_bottomHideTimer.IsEnabled)
        {
            _bottomHideTimer.Start();
        }
    }

    private void OnRootPointerExited(object? sender, PointerEventArgs e)
    {
        if (_vm is null || _vm.ShowBars) return;
        if (TopToolbar.IsHitTestVisible && !_topHideTimer.IsEnabled) _topHideTimer.Start();
        if (BottomBar.IsHitTestVisible && !_bottomHideTimer.IsEnabled) _bottomHideTimer.Start();
    }

    private void OnHideTimerTick(bool isTop)
    {
        var timer = isTop ? _topHideTimer : _bottomHideTimer;
        timer.Stop();
        if (_vm is null || _vm.ShowBars) return;
        if (isTop && _vm.IsOptionsOpen) return;
        var bar = isTop ? TopToolbar : BottomBar;
        bar.Opacity = 0;
        bar.IsHitTestVisible = false;
    }

    private void TocTree_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_vm is null) return;
        if (TocTree.SelectedItem is EpubTocItem item)
            _vm.GoToTocItem(item);
    }

    private void TocSplitter_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _isResizingToc = true;
        _resizeStartPos = e.GetPosition(this);
        _resizeStartWidth = _vm.TocWidth;
        e.Pointer.Capture(sender as IInputElement);
        e.Handled = true;
    }

    private void TocSplitter_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isResizingToc || _vm is null) return;
        var delta = e.GetPosition(this).X - _resizeStartPos.X;
        _vm.SetTocWidth(_resizeStartWidth + delta, persist: false);
    }

    private void TocSplitter_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isResizingToc || _vm is null) return;
        _isResizingToc = false;
        e.Pointer.Capture(null);
        var delta = e.GetPosition(this).X - _resizeStartPos.X;
        _vm.SetTocWidth(_resizeStartWidth + delta, persist: true);
    }

    private void PaginatedArea_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null || !_vm.IsPaginatedMode) return;
        var pt = e.GetCurrentPoint(ReadingHost);
        if (!pt.Properties.IsLeftButtonPressed) return;
        _paginatedPressPos = pt.Position;
    }

    private void PaginatedArea_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_paginatedPressPos is not { } start || _vm is not { IsPaginatedMode: true })
        {
            _paginatedPressPos = null;
            return;
        }

        _paginatedPressPos = null;
        if (e.InitialPressMouseButton != MouseButton.Left) return;

        var end = e.GetPosition(ReadingHost);
        if (double.Hypot(end.X - start.X, end.Y - start.Y) >= 6)
            return;

        if (PaginatedBlocksPanel.GetVisualDescendants().OfType<SelectableTextBlock>().Any(tb => !string.IsNullOrEmpty(tb.SelectedText)) ||
            PaginatedBlocksPanel.GetVisualDescendants().OfType<JustifiedParagraphControl>().Any(j => j.HasSelection))
            return;

        if (end.X < ReadingHost.Bounds.Width * 0.35)
            _vm.PrevStep();
        else
            _vm.NextStep();
    }

    private void PaginatedArea_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_vm is null || !_vm.IsPaginatedMode) return;
        if (e.Delta.Y < 0) _vm.NextStep();
        else if (e.Delta.Y > 0) _vm.PrevStep();
        e.Handled = true;
    }

    private void ProgressTrack_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null || ProgressTrack.Bounds.Width <= 0) return;
        if (!e.GetCurrentPoint(ProgressTrack).Properties.IsLeftButtonPressed) return;
        double ratio = Math.Clamp(e.GetPosition(ProgressTrack).X / ProgressTrack.Bounds.Width, 0, 1);
        _vm.SetProgressRatio(ratio);
        e.Handled = true;
    }

    private void OptionsBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is not null)
            _vm.IsOptionsOpen = false;
        ReadingHost.Focus();
        e.Handled = true;
    }

    private void NightBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (this.FindAncestorOfType<MainWindow>()?.DataContext is MainWindowViewModel mvm)
            mvm.ToggleNightFilterCommand.Execute(null);
    }
}
