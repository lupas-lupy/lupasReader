using System.ComponentModel;
using System.Diagnostics;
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
using LupasReader.Data;
using LupasReader.Services.Epub;
using LupasReader.Services.Translation;
using LupasReader.ViewModels;
using LupasReader.Views.Helpers;
using Microsoft.Extensions.DependencyInjection;

namespace LupasReader.Views;

public partial class EpubReaderView : UserControl
{
    private const double EdgeRevealZonePx = 16.0;

    private EpubReaderViewModel? _vm;
    private bool _isResizingToc;
    private Point _resizeStartPos;
    private double _resizeStartWidth;
    private Point? _paginatedPressPos;
    private bool _hadSelectionOnPress;
    private readonly FloatingPanelDragHelper _ttsDrag;
    private readonly TranslateTransform _ttsSettingsTransform = new(14, 126);
    private readonly FloatingPanelDragHelper _dictionaryDrag;
    private readonly TranslateTransform _selectionToolbarTransform = new(0, 12);
    private Control? _activeSelectionControl;
    private readonly DispatcherTimer _topHideTimer;
    private readonly DispatcherTimer _bottomHideTimer;
    private readonly DispatcherTimer _resizeDebounceTimer;
    private double _pendingViewportWidth;
    private double _pendingViewportHeight;
    private double _lastViewportWidth = double.NaN;
    private TranslationWindowViewModel? _translationVm;
    private readonly FloatingPanelDragHelper _translationDrag;
    private readonly FloatingPanelDragHelper _optionsDrag;
    private readonly TranslateTransform _footnoteTransform = new();
    private readonly EpubBlockRenderer _blockRenderer = new();
    private ContextMenu? _sharedTextContextMenu;
    private MenuItem? _ctxCopyItem;
    private MenuItem? _ctxDictItem;
    private MenuItem? _ctxTranslateItem;
    private MenuItem? _ctxGoogleItem;
    private MenuItem? _ctxDeepLItem;
    private MenuItem? _ctxBingItem;
    private TranslationModelInventory? _cachedTranslationInventory;
    private DateTime _translationInventoryUtc = DateTime.MinValue;
    private bool _translationInventoryRefreshing;
    private static readonly TimeSpan TranslationInventoryCacheTtl = TimeSpan.FromSeconds(10);

    private (int StartBlockIndex, int StartSubIndex, int StartChar, int EndBlockIndex, int EndSubIndex, int EndChar, string SelectedText)? _pendingSelection;
    private EbookHighlightEntry? _editingHighlightNote;

    // Cross-block free-text selection coordinator state.
    private readonly record struct SelectableBlockRef(Control Control, int BlockIndex, int SubIndex, bool IsJustified);
    private readonly DispatcherTimer _autoScrollTimer;
    private bool _crossSelActive;
    private bool _crossSelMoved;
    private bool _crossSelMultiClick;
    private int _crossSelAnchorBlock = -1;
    private int _crossSelAnchorSub;
    private int _crossSelAnchorChar;
    private int _crossSelAnchorWordStart;
    private int _crossSelAnchorWordEnd;
    private int _crossSelClickCount = 1;
    private int _crossSelLastStartBlock = -1;
    private int _crossSelLastStartSub;
    private int _crossSelLastStartChar;
    private int _crossSelLastEndBlock = -1;
    private int _crossSelLastEndSub;
    private int _crossSelLastEndChar;
    private Point _crossSelPressHostPos;
    private Point _crossSelLastHostPos;
    private Control? _crossSelStartControl;
    private int _lastRenderedChapter = -1;
    private int _lastRenderedPage = -1;
    private bool _preserveSelectionOnNextRender;
    private (int BlockIndex, string? TargetText, int StartChar)? _pendingScrollTarget;
    private bool _contentUpdatePending;
    private Control? _activeTtsControl;
    private JustifiedParagraphControl? _activeTtsParagraph;
    private double _lastTtsLineY = double.NaN;

    // U5: modo scroll renderizado por chunks con ventana visible (placeholders con altura estimada).
    private const int ScrollChunkSize = 40;
    private sealed class ScrollChunk
    {
        public int StartBlock;
        public int Count;
        public double EstimatedHeight;
        public Control? Rendered;
        public Border? Placeholder;
    }
    private List<ScrollChunk>? _scrollChunks;
    private bool _scrollWindowUpdating;

    public EpubReaderView()
    {
        InitializeComponent();
        _ttsDrag = new FloatingPanelDragHelper(
            RootGrid,
            TtsPlayerPanel,
            margin: 12,
            onPositionChanged: () =>
            {
                if (_vm?.IsTtsSettingsOpen == true)
                    PositionTtsSettingsPanel();
            });
        _ttsDrag.Transform.X = 14;
        _ttsDrag.Transform.Y = 50;

        _dictionaryDrag = new FloatingPanelDragHelper(
            RootGrid,
            DictionaryPanel,
            margin: 12,
            defaultPlacement: (host, panel) => new Point(host.Width - panel.Width - 16, 54));

        _translationDrag = new FloatingPanelDragHelper(
            RootGrid,
            TranslationPanel,
            margin: 12,
            defaultPlacement: (host, panel) => new Point((host.Width - panel.Width) / 2.0, Math.Max(54, (host.Height - panel.Height) / 2.0)));

        _optionsDrag = new FloatingPanelDragHelper(
            RootGrid,
            OptionsPanel,
            margin: 12,
            defaultPlacement: (host, panel) => new Point(Math.Max(12, host.Width - panel.Width - 14), 50));

        TtsSettingsPanel.RenderTransform = _ttsSettingsTransform;
        FootnotePopup.RenderTransform = _footnoteTransform;
        SelectionToolbar.RenderTransform = _selectionToolbarTransform;
        RootGrid.AddHandler(PointerPressedEvent, OnRootPointerPressedTunnel, RoutingStrategies.Tunnel, handledEventsToo: true);
        RootGrid.SizeChanged += (_, _) =>
        {
            if (TranslationPanel.IsVisible)
                PositionOrClampTranslationPanel();
            if (OptionsPanel.IsVisible)
                PositionOrClampOptionsPanel();
        };
        AttachedToVisualTree += (_, _) =>
        {
            if (_vm is not null && ScrollBlocksPanel.Children.Count == 0 && PaginatedBlocksPanel.Children.Count == 0)
                RenderBlocks();
        };
        ChapterScroll.ScrollChanged += (_, _) =>
        {
            if (SelectionToolbar.IsVisible && _activeSelectionControl is not null)
                UpdateSelectionToolbarPosition();
            if (_vm?.IsScrollMode == true && _scrollChunks is not null && !_scrollWindowUpdating)
            {
                _scrollWindowUpdating = true;
                try { RenderScrollWindow(); }
                finally { _scrollWindowUpdating = false; }
            }
        };

        _topHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _topHideTimer.Tick += (_, _) => OnHideTimerTick(isTop: true);

        _bottomHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _bottomHideTimer.Tick += (_, _) => OnHideTimerTick(isTop: false);

        _resizeDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _resizeDebounceTimer.Tick += (_, _) =>
        {
            _resizeDebounceTimer.Stop();
            ApplyPendingViewportResize();
        };

        _autoScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _autoScrollTimer.Tick += OnAutoScrollTick;

        DetachedFromVisualTree += (_, _) =>
        {
            _topHideTimer.Stop();
            _bottomHideTimer.Stop();
            _resizeDebounceTimer.Stop();
            _autoScrollTimer.Stop();
            _crossSelActive = false;
            _crossSelStartControl = null;
            ScrollBlocksPanel.Children.Clear();
            PaginatedBlocksPanel.Children.Clear();
            _scrollChunks = null;
            _blockRenderer.ClearAndDisposeRenderedBitmaps();
            _activeSelectionControl = null;
            _activeTtsControl = null;
            _activeTtsParagraph = null;
            _pendingSelection = null;
            _editingHighlightNote = null;
            _pendingScrollTarget = null;
            _translationVm?.Dispose();
            _translationVm = null;
            TranslationPanel.DataContext = null;
        };

        DataContextChanged += (_, _) => AttachVm(DataContext as EpubReaderViewModel);
        ReadingHost.SizeChanged += (_, e) =>
        {
            if (_vm is null) return;
            _pendingViewportWidth = e.NewSize.Width;
            _pendingViewportHeight = e.NewSize.Height;
            _resizeDebounceTimer.Stop();
            _resizeDebounceTimer.Start();
        };

        AddHandler(PointerMovedEvent, OnRootPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerExitedEvent, OnRootPointerExited, RoutingStrategies.Tunnel, handledEventsToo: true);
        ReadingHost.AddHandler(PointerPressedEvent, OnReadingHostPointerPressedTunnel, RoutingStrategies.Tunnel);
        ReadingHost.AddHandler(PointerMovedEvent, OnReadingHostPointerMovedTunnel, RoutingStrategies.Tunnel);
        ReadingHost.AddHandler(PointerReleasedEvent, OnReadingHostPointerReleasedTunnel, RoutingStrategies.Tunnel);
        ReadingHost.AddHandler(PointerCaptureLostEvent, OnReadingHostPointerCaptureLost, RoutingStrategies.Bubble);
        ReadingHost.ContextRequested += OnReadingHostContextRequested;
    }

    private void AttachVm(EpubReaderViewModel? vm)
    {
        if (_vm is not null)
        {
            _vm.ContentUpdated -= OnContentUpdated;
            _vm.TtsSpeechPositionChanged -= OnTtsSpeechPositionChanged;
            _vm.ScrollToBlockRequested -= OnScrollToBlockRequested;
            _vm.ScrollRestoreRequested -= OnScrollRestoreRequested;
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.PageHeightMeasurer = null;
            _vm.ReadCurrentScrollOffset = null;
        }

        _vm = vm;
        _blockRenderer.ClearImageSizeCache();
        _pendingScrollTarget = null;
        _contentUpdatePending = false;
        _lastViewportWidth = double.NaN;
        if (_vm is not null)
        {
            _vm.ContentUpdated += OnContentUpdated;
            _vm.TtsSpeechPositionChanged += OnTtsSpeechPositionChanged;
            _vm.ScrollToBlockRequested += OnScrollToBlockRequested;
            _vm.ScrollRestoreRequested += OnScrollRestoreRequested;
            _vm.PropertyChanged += OnVmPropertyChanged;
            _vm.PageHeightMeasurer = blocks => _blockRenderer.MeasurePageHeight(blocks, _vm);
            _vm.ReadCurrentScrollOffset = () => ChapterScroll.Offset.Y;
            _lastViewportWidth = ReadingHost.Bounds.Width;
            _vm.UpdateViewportSize(ReadingHost.Bounds.Width, ReadingHost.Bounds.Height);
            RenderBlocks();
            UpdateFullscreenBarsOverlay();
            ApplyBarsLayoutMode();
        }
        else
        {
            ScrollBlocksPanel.Children.Clear();
            PaginatedBlocksPanel.Children.Clear();
            _blockRenderer.ClearAndDisposeRenderedBitmaps();
        }
    }

    private void ApplyPendingViewportResize()
    {
        if (_vm is null) return;
        bool widthChanged = double.IsNaN(_lastViewportWidth) || Math.Abs(_pendingViewportWidth - _lastViewportWidth) > 0.5;
        _lastViewportWidth = _pendingViewportWidth;
        _preserveSelectionOnNextRender = true;
        _vm.UpdateViewportSize(_pendingViewportWidth, _pendingViewportHeight);
        if (_vm.IsScrollMode && ((_vm.JustifyText && widthChanged) || _vm.IsFullPageFirstImage))
            RenderBlocks();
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
        else if (root is Decorator { Child: Control dChild })
        {
            DisposeParagraphLayouts(dChild);
        }
        else if (root is ContentControl { Content: Control ccChild })
        {
            DisposeParagraphLayouts(ccChild);
        }
    }

    private static bool IsLayoutAffectingProperty(string? name) =>
        name is nameof(EpubReaderViewModel.FontSize)
            or nameof(EpubReaderViewModel.LineHeight)
            or nameof(EpubReaderViewModel.FontChoiceIndex)
            or nameof(EpubReaderViewModel.ReaderFontFamily)
            or nameof(EpubReaderViewModel.MarginTop)
            or nameof(EpubReaderViewModel.MarginBottom)
            or nameof(EpubReaderViewModel.ParagraphSpacing)
            or nameof(EpubReaderViewModel.FirstLineIndent)
            or nameof(EpubReaderViewModel.MaxReadingWidth)
            or nameof(EpubReaderViewModel.JustifyText)
            or nameof(EpubReaderViewModel.UsableViewportHeight)
            or nameof(EpubReaderViewModel.UsableViewportWidth);

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null) return;
        if (IsLayoutAffectingProperty(e.PropertyName))
        {
            // EBOOK-08/09: las medidas cacheadas dependen de la config de layout.
            _blockRenderer.InvalidateMeasurements();
            _scrollChunkHeights.Clear();
        }

        if (e.PropertyName is nameof(EpubReaderViewModel.ShowBars) or nameof(EpubReaderViewModel.IsFullscreen))
        {
            Dispatcher.UIThread.Post(() =>
            {
                UpdateFullscreenBarsOverlay();
                ApplyBarsLayoutMode();
            });
        }
        else if (e.PropertyName == nameof(EpubReaderViewModel.IsOptionsOpen))
        {
            if (_vm.IsOptionsOpen)
                Dispatcher.UIThread.Post(PositionOrClampOptionsPanel, DispatcherPriority.Loaded);
            else
                Dispatcher.UIThread.Post(FocusReadingSurface, DispatcherPriority.Input);
        }
        else if (e.PropertyName == nameof(EpubReaderViewModel.IsSearchOpen))
        {
            if (_vm.IsSearchOpen)
                Dispatcher.UIThread.Post(() => { SearchBox.Focus(); SearchBox.SelectAll(); }, DispatcherPriority.Input);
            else
                Dispatcher.UIThread.Post(FocusReadingSurface, DispatcherPriority.Input);
        }
        else if (e.PropertyName == nameof(EpubReaderViewModel.ShowHighlights))
        {
            _preserveSelectionOnNextRender = true;
        }
        else if (e.PropertyName == nameof(EpubReaderViewModel.IsTtsSettingsOpen))
        {
            if (_vm.IsTtsSettingsOpen)
                Dispatcher.UIThread.Post(PositionTtsSettingsPanel, DispatcherPriority.Loaded);
            else
                Dispatcher.UIThread.Post(FocusReadingSurface, DispatcherPriority.Input);
        }
        else if (e.PropertyName == nameof(EpubReaderViewModel.IsTtsBarOpen))
        {
            if (_vm.IsTtsBarOpen)
                Dispatcher.UIThread.Post(ClampTtsPlayerPosition, DispatcherPriority.Loaded);
            else
                Dispatcher.UIThread.Post(FocusReadingSurface, DispatcherPriority.Input);
        }
        else if (e.PropertyName == nameof(EpubReaderViewModel.IsMetadataOpen) && !_vm.IsMetadataOpen)
        {
            Dispatcher.UIThread.Post(FocusReadingSurface, DispatcherPriority.Input);
        }
        else if (e.PropertyName == nameof(EpubReaderViewModel.IsFootnotePopupOpen) && !_vm.IsFootnotePopupOpen)
        {
            Dispatcher.UIThread.Post(FocusReadingSurface, DispatcherPriority.Input);
        }
        else if (e.PropertyName == nameof(EpubReaderViewModel.IsTocVisible) && !_vm.IsTocVisible)
        {
            Dispatcher.UIThread.Post(FocusReadingSurface, DispatcherPriority.Input);
        }
        else if (e.PropertyName == nameof(EpubReaderViewModel.IsDictionaryOpen))
        {
            if (_vm.IsDictionaryOpen)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    PositionOrClampDictionaryPanel();
                    if (!HasAnyTextSelection())
                        DictionaryQueryBox.Focus();
                }, DispatcherPriority.Loaded);
            }
            else
            {
                Dispatcher.UIThread.Post(RestoreSelectionFocusOrReadingHost, DispatcherPriority.Input);
            }
        }
        else if (e.PropertyName == nameof(EpubReaderViewModel.PagePadding) && _vm.IsScrollMode && _vm.IsFullPageFirstImage)
        {
            Dispatcher.UIThread.Post(RenderBlocks);
        }
    }

    private void OnScrollToBlockRequested(int blockIndex, string? targetText, int startChar)
    {
        _pendingScrollTarget = (blockIndex, targetText, startChar);
        if (!_contentUpdatePending)
            Dispatcher.UIThread.Post(ScrollToPendingBlock, DispatcherPriority.Background);
    }

    internal static double ComputeScrollOffsetToShowTarget(
        double targetTop,
        double targetHeight,
        double currentOffsetY,
        double viewportHeight,
        double extentHeight)
    {
        double maxOffset = Math.Max(0, extentHeight - viewportHeight);
        if (maxOffset <= 0 || viewportHeight <= 0)
            return 0;

        double targetBottom = targetTop + Math.Max(0, targetHeight);
        double margin = Math.Min(48.0, viewportHeight * 0.15);
        if (targetTop >= currentOffsetY + margin && targetBottom <= currentOffsetY + viewportHeight - margin)
            return Math.Clamp(currentOffsetY, 0, maxOffset);

        return Math.Clamp(targetTop - Math.Min(120.0, viewportHeight * 0.25), 0, maxOffset);
    }

    private Control? FindScrollTargetControl(int blockIndex, string? targetText)
    {
        Control? firstMatch = null;
        bool hasTargetText = !string.IsNullOrWhiteSpace(targetText);

        foreach (var ctrl in ScrollBlocksPanel.GetVisualDescendants().OfType<Control>())
        {
            if (ctrl.Tag is not int idx || idx != blockIndex)
                continue;

            firstMatch ??= ctrl;
            if (!hasTargetText)
                return ctrl;

            if (ctrl is SelectableTextBlock stb)
            {
                string plain = stb.Inlines is { Count: > 0 }
                    ? string.Concat(stb.Inlines.OfType<Run>().Select(r => r.Text))
                    : (stb.Text ?? "");
                if (plain.Contains(targetText!, StringComparison.OrdinalIgnoreCase))
                    return ctrl;
            }
        }

        return firstMatch;
    }

    private void ScrollToPendingBlock()
    {
        if (_pendingScrollTarget is not { } target || _vm?.IsScrollMode != true) return;
        _pendingScrollTarget = null;

        ChapterScroll.UpdateLayout();

        var matched = FindScrollTargetControl(target.BlockIndex, target.TargetText);
        if (matched is null && _scrollChunks is not null && EnsureChunkForBlock(target.BlockIndex))
            matched = FindScrollTargetControl(target.BlockIndex, target.TargetText);
        if (matched is null) return;

        var pos = matched.TranslatePoint(new Point(0, 0), ScrollBlocksPanel);
        if (pos.HasValue && ChapterScroll.Viewport.Height > 0 && ChapterScroll.Extent.Height > ChapterScroll.Viewport.Height)
        {
            double targetY = pos.Value.Y;
            double targetH = matched.Bounds.Height;
            if (targetH > ChapterScroll.Viewport.Height * 0.75 && target.StartChar > 0)
            {
                string? blockText = _vm.GetChapterBlockPlainText(target.BlockIndex);
                if (!string.IsNullOrEmpty(blockText))
                {
                    double ratio = Math.Clamp((double)target.StartChar / blockText.Length, 0.0, 1.0);
                    targetY += targetH * ratio;
                    targetH = Math.Min(targetH, ChapterScroll.Viewport.Height * 0.3);
                }
            }

            double desiredY = ComputeScrollOffsetToShowTarget(
                targetY,
                Math.Min(targetH, ChapterScroll.Viewport.Height),
                ChapterScroll.Offset.Y,
                ChapterScroll.Viewport.Height,
                ChapterScroll.Extent.Height);
            ChapterScroll.Offset = new Vector(ChapterScroll.Offset.X, desiredY);
            return;
        }

        matched.BringIntoView();
    }

    private void OnTtsSpeechPositionChanged()
    {
        if (_vm is null) return;
        ApplyTtsProgressToActiveControl();
        if (_vm.IsScrollMode && _vm.TtsAutoScroll)
            ScrollToActiveTtsLine(onlyIfLineChanged: true);
    }

    private void ApplyTtsProgressToActiveControl()
    {
        if (_vm is null || _activeTtsParagraph is not { } jpc) return;
        if (_vm.IsTtsTrackingActive)
        {
            jpc.SetTtsProgress(
                _vm.TtsWordStart + jpc.PrefixLength,
                _vm.TtsWordLength,
                showWord: _vm.TtsTrackingModeIndex >= 2,
                dimRead: _vm.TtsDimReadText);
        }
        else
        {
            jpc.ClearTtsProgress();
        }
    }

    private void ScrollToActiveTtsLine(bool onlyIfLineChanged = false)
    {
        if (_vm?.IsScrollMode != true || !_vm.TtsAutoScroll) return;
        if (_activeTtsParagraph is { } jpc && jpc.GetTtsLineBounds() is { } lineBounds)
        {
            var pos = jpc.TranslatePoint(new Point(0, lineBounds.Y), ScrollBlocksPanel);
            if (pos.HasValue && ChapterScroll.Viewport.Height > 0 && ChapterScroll.Extent.Height > ChapterScroll.Viewport.Height)
            {
                double lineY = pos.Value.Y;
                if (onlyIfLineChanged && !double.IsNaN(_lastTtsLineY) && Math.Abs(lineY - _lastTtsLineY) < 1.0)
                    return;
                _lastTtsLineY = lineY;

                double desiredY = ComputeScrollOffsetToShowTarget(
                    lineY,
                    lineBounds.Height,
                    ChapterScroll.Offset.Y,
                    ChapterScroll.Viewport.Height,
                    ChapterScroll.Extent.Height);
                if (Math.Abs(desiredY - ChapterScroll.Offset.Y) > 1.0)
                    ChapterScroll.Offset = new Vector(ChapterScroll.Offset.X, desiredY);
                return;
            }
        }

        if (!onlyIfLineChanged && _activeTtsControl is { } ttsCtrl)
            ttsCtrl.BringIntoView();
    }

    private static JustifiedParagraphControl? FindChildJustifiedParagraph(Control root)
    {
        if (root is JustifiedParagraphControl jpc) return jpc;
        if (root is Border { Child: Control child })
            return FindChildJustifiedParagraph(child);
        if (root is Decorator { Child: Control decChild })
            return FindChildJustifiedParagraph(decChild);
        if (root is Panel panel)
        {
            foreach (var c in panel.Children)
            {
                if (c is Control cc && FindChildJustifiedParagraph(cc) is { } found)
                    return found;
            }
        }
        return null;
    }

    private void OnContentUpdated()
    {
        _contentUpdatePending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _contentUpdatePending = false;
            bool chapterChanged = _vm is not null && _lastRenderedChapter != _vm.CurrentChapterIndex;
            double savedOffsetY = _vm?.IsScrollMode == true ? ChapterScroll.Offset.Y : 0;
            RenderBlocks();
            ApplyTtsProgressToActiveControl();
            if (_vm?.IsScrollMode == true)
            {
                if (_pendingScrollTarget is not null)
                    Dispatcher.UIThread.Post(ScrollToPendingBlock, DispatcherPriority.Background);
                else if (_vm.IsTtsPlaying)
                {
                    if (_vm.TtsAutoScroll && _activeTtsControl is not null)
                        Dispatcher.UIThread.Post(() => ScrollToActiveTtsLine(onlyIfLineChanged: false), DispatcherPriority.Background);
                }
                else if (!chapterChanged)
                {
                    // Mantener la posición de lectura en re-renders dentro del mismo capítulo
                    // (p. ej. al crear un subrayado o nota), sin saltar al inicio.
                    ChapterScroll.UpdateLayout();
                    double maxY = Math.Max(0, ChapterScroll.Extent.Height - ChapterScroll.Viewport.Height);
                    ChapterScroll.Offset = new Vector(0, Math.Clamp(savedOffsetY, 0, maxY));
                }
                else
                    ChapterScroll.Offset = new Vector(0, 0);
            }
        });
    }

    private void RenderBlocks()
    {
        if (_vm is null) return;
        var savedSelection = _pendingSelection;
        bool shouldRestoreSelection = savedSelection is not null &&
            _lastRenderedChapter == _vm.CurrentChapterIndex &&
            (_lastRenderedPage == _vm.CurrentPageInChapter || _preserveSelectionOnNextRender);
        _preserveSelectionOnNextRender = false;
        _lastRenderedChapter = _vm.CurrentChapterIndex;
        _lastRenderedPage = _vm.CurrentPageInChapter;

        var targetPanel = _vm.IsPaginatedMode ? PaginatedBlocksPanel : ScrollBlocksPanel;
        var otherPanel = _vm.IsPaginatedMode ? ScrollBlocksPanel : PaginatedBlocksPanel;
        otherPanel.Children.Clear();
        targetPanel.Children.Clear();
        _blockRenderer.ClearAndDisposeRenderedBitmaps();
        _activeSelectionControl = null;
        _activeTtsControl = null;
        _activeTtsParagraph = null;
        _lastTtsLineY = double.NaN;

        SelectionToolbar.IsVisible = false;
        _pendingSelection = null;

        if (_vm.IsPaginatedMode)
        {
            _scrollChunks = null;
            _blockRenderer.PopulateBlocksPanel(targetPanel, _vm.VisibleBlocks, _vm, forMeasurement: false, out _activeTtsControl);
            WireTextBlockControls(targetPanel, targetPanel);
        }
        else
        {
            var forced = new List<int>();
            if (savedSelection is { } sel0)
            {
                int sChunk = ChunkIndexForBlock(sel0.StartBlockIndex);
                int eChunk = ChunkIndexForBlock(sel0.EndBlockIndex);
                if (sChunk >= 0 && eChunk >= sChunk)
                {
                    for (int ci = sChunk; ci <= eChunk; ci++)
                        forced.Add(ci);
                }
                else if (sChunk >= 0)
                {
                    forced.Add(sChunk);
                }
            }
            if (_pendingScrollTarget is { } tgt) forced.Add(ChunkIndexForBlock(tgt.BlockIndex));
            BuildScrollChunks(forced);
            RenderScrollWindow();
        }

        if (_activeTtsControl is not null)
        {
            _activeTtsParagraph = _activeTtsControl as JustifiedParagraphControl
                ?? _activeTtsControl.GetVisualDescendants().OfType<JustifiedParagraphControl>().FirstOrDefault()
                ?? FindChildJustifiedParagraph(_activeTtsControl);
            ApplyTtsProgressToActiveControl();
        }

        if (shouldRestoreSelection && savedSelection is { } sel)
        {
            ApplyCrossBlockSelectionRange(targetPanel, sel.StartBlockIndex, sel.StartChar, sel.EndBlockIndex, sel.EndChar, out var firstCtrl, out string combinedText, sel.StartSubIndex, sel.EndSubIndex);
            if (firstCtrl is not null && !string.IsNullOrEmpty(combinedText))
            {
                _pendingSelection = (sel.StartBlockIndex, sel.StartSubIndex, sel.StartChar, sel.EndBlockIndex, sel.EndSubIndex, sel.EndChar, combinedText);
                ShowSelectionToolbarNear(firstCtrl);
                if (!_vm.IsSearchOpen && ReadingHost.IsEffectivelyVisible)
                    Dispatcher.UIThread.Post(() => ReadingHost.Focus(), DispatcherPriority.Input);
            }
        }
    }

    private void WireTextBlockControls(Panel container, Panel targetPanel)
    {
        foreach (var jpc in container.GetVisualDescendants().OfType<JustifiedParagraphControl>())
        {
            var current = jpc;
            current.ExternalSelectionManaged = current.Tag is int tagIdx && tagIdx >= 0;
            current.SelectionStarted += () => ClearOtherSelections(targetPanel, current);
            current.ContextRequested += OnTextControlContextRequested;
            current.LinkClicked += (href, isFootnoteRef, localPt) => HandleLinkClicked(current, href, isFootnoteRef, localPt);
            current.SelectionCompleted += () =>
            {
                if (current.HasSelection && current.Tag is int chBlkIdx)
                {
                    _pendingSelection = (chBlkIdx, 0, current.SelectionStart, chBlkIdx, 0, current.SelectionEnd, current.SelectedText);
                    ShowSelectionToolbarNear(current);
                }
                else
                {
                    SelectionToolbar.IsVisible = false;
                    _pendingSelection = null;
                }
            };
        }

        foreach (var stb in container.GetVisualDescendants().OfType<SelectableTextBlock>())
        {
            var current = stb;
            bool isManaged = current.Tag is int tagIdx && tagIdx >= 0;
            if (current is EpubBlockRenderer.ReaderSelectableTextBlock rstb)
                rstb.ExternalSelectionManaged = isManaged;
            current.ContextFlyout = null;
            current.ContextRequested += OnTextControlContextRequested;
            if (!isManaged)
            {
                current.AddHandler(PointerPressedEvent, (_, e) =>
                {
                    if (e.GetCurrentPoint(current).Properties.IsLeftButtonPressed)
                        ClearOtherSelections(targetPanel, current);
                }, RoutingStrategies.Tunnel, handledEventsToo: true);
                current.PointerReleased += (_, e) =>
                {
                    if (e.InitialPressMouseButton != MouseButton.Left)
                        return;
                    if (!string.IsNullOrWhiteSpace(current.SelectedText))
                    {
                        // UI-02: coincidencia única o nada (-1); nunca adivinar la
                        // primera ocurrencia de un texto repetido.
                        int chBlkIdx = _vm?.ResolveUniqueBlockIndexByText(current.SelectedText.Trim()) ?? -1;
                        int s = Math.Min(current.SelectionStart, current.SelectionEnd);
                        int end = Math.Max(current.SelectionStart, current.SelectionEnd);
                        int subIdx = GetControlSubIndex(current);
                        _pendingSelection = (chBlkIdx, subIdx, s, chBlkIdx, subIdx, end, current.SelectedText);
                        ShowSelectionToolbarNear(current);
                    }
                    else if (SelectionToolbar.IsVisible)
                    {
                        SelectionToolbar.IsVisible = false;
                        _pendingSelection = null;
                    }
                };
            }
        }
    }

    // ═══ U5: chunks con ventana visible para el modo scroll ═══

    // EBOOK-09: cache de altura estimada/real por chunk (se invalida al cambiar layout).
    private readonly Dictionary<(int Start, int Count), (EpubContentBlock First, double Height)> _scrollChunkHeights = new();

    internal static void ReplacePlaceholderInPlace<T>(IList<T> children, T? placeholder, int fallbackIndex, T rendered)
    {
        int slot = placeholder is not null ? children.IndexOf(placeholder) : -1;
        if (slot >= 0)
        {
            children[slot] = rendered;
        }
        else if (fallbackIndex >= 0 && fallbackIndex < children.Count)
        {
            children[fallbackIndex] = rendered;
        }
        else
        {
            children.Add(rendered);
        }
    }

    internal static HashSet<int> ComputeScrollChunksToRender(
        IReadOnlyList<double> chunkHeights,
        double offset,
        double viewport,
        IEnumerable<int> forcedIndexes,
        int ttsChunkIndex)
    {
        double buffer = viewport > 0 ? viewport : 800;
        double y = 0;
        var toRender = new HashSet<int>();
        for (int i = 0; i < chunkHeights.Count; i++)
        {
            double top = y;
            double bottom = y + chunkHeights[i];
            if (bottom >= offset - buffer && top <= offset + viewport + buffer)
                toRender.Add(i);
            y = bottom;
        }

        foreach (int idx in forcedIndexes)
        {
            if (idx >= 0 && idx < chunkHeights.Count)
                toRender.Add(idx);
        }

        if (ttsChunkIndex >= 0 && ttsChunkIndex < chunkHeights.Count)
            toRender.Add(ttsChunkIndex);

        return toRender;
    }

    internal static double ComputeScrollOffsetCorrection(
        IReadOnlyList<(double EstimatedHeight, double? ActualHeight)> chunks,
        double offset)
    {
        double correction = 0;
        double cum = 0;
        foreach (var (prevEst, actualOpt) in chunks)
        {
            double top = cum;
            cum += prevEst;
            if (actualOpt is not { } actual || actual <= 0)
                continue;
            double delta = actual - prevEst;
            if (Math.Abs(delta) > 0.5 && top + prevEst <= offset + 1)
                correction += delta;
        }
        return correction;
    }

    private void BuildScrollChunks(List<int> forcedChunkIndexes)
    {
        _forcedChunkIndexes = forcedChunkIndexes;
        _scrollChunks = new List<ScrollChunk>();
        var panel = ScrollBlocksPanel;
        panel.Children.Clear();
        var blocks = _vm!.VisibleBlocks;
        for (int start = 0; start < blocks.Count; start += ScrollChunkSize)
        {
            int count = Math.Min(ScrollChunkSize, blocks.Count - start);
            var slice = blocks.Skip(start).Take(count).ToList();
            var key = (start, count);
            double est;
            if (_scrollChunkHeights.TryGetValue(key, out var cached) && ReferenceEquals(cached.First, slice[0]))
            {
                est = cached.Height;
            }
            else
            {
                // EPUB-04: estimación aritmética O(N) sin construir controles Avalonia de todo el capítulo.
                est = Math.Max(40, EpubHtmlParser.EstimateBlocksHeight(
                    slice,
                    _vm.EffectiveColumnWidth,
                    _vm.FontSize,
                    _vm.LineHeight,
                    _vm.UsableViewportHeight));
                _scrollChunkHeights[key] = (slice[0], est);
            }
            var ph = new Border { Height = est };
            _scrollChunks.Add(new ScrollChunk { StartBlock = start, Count = count, EstimatedHeight = est, Placeholder = ph });
            panel.Children.Add(ph);
        }
    }

    private List<int> _forcedChunkIndexes = [];

    private int ChunkIndexForBlock(int blockIndex)
    {
        if (_scrollChunks is null) return -1;
        for (int i = 0; i < _scrollChunks.Count; i++)
        {
            var c = _scrollChunks[i];
            if (blockIndex >= c.StartBlock && blockIndex < c.StartBlock + c.Count) return i;
        }
        return -1;
    }

    private void RenderScrollWindow()
    {
        if (_scrollChunks is null || _vm is null) return;

        double offset = ChapterScroll.Offset.Y;
        double viewport = ChapterScroll.Viewport.Height;
        int ttsIdx = _vm.TtsActiveBlock is not null
            ? ChunkIndexForBlock(_vm.GetChapterBlockIndex(_vm.TtsActiveBlock))
            : -1;
        var heights = new double[_scrollChunks.Count];
        for (int i = 0; i < _scrollChunks.Count; i++)
            heights[i] = _scrollChunks[i].EstimatedHeight;

        var toRender = ComputeScrollChunksToRender(heights, offset, viewport, _forcedChunkIndexes, ttsIdx);
        _forcedChunkIndexes = [];

        bool renderedAny = false;
        foreach (int i in toRender)
        {
            if (i >= 0 && i < _scrollChunks.Count && _scrollChunks[i].Rendered is null)
            {
                RenderChunk(i);
                renderedAny = true;
            }
        }

        // EPUB-04: si ningún chunk nuevo entró en la ventana, no tocar el árbol visual ni forzar UpdateLayout().
        if (!renderedAny)
            return;

        // Corrige el offset por la diferencia entre alturas estimadas y reales
        // de los chunks totalmente por encima del viewport, para que la lectura no salte.
        ChapterScroll.UpdateLayout();
        var correctionInput = new (double EstimatedHeight, double? ActualHeight)[_scrollChunks.Count];
        var blocks = _vm.VisibleBlocks;
        for (int i = 0; i < _scrollChunks.Count; i++)
        {
            var c = _scrollChunks[i];
            double prevEst = c.EstimatedHeight;
            double? actualOpt = null;
            if (c.Rendered is not null)
            {
                double actual = c.Rendered.Bounds.Height;
                if (actual > 0)
                {
                    actualOpt = actual;
                    if (Math.Abs(actual - prevEst) > 0.5)
                    {
                        c.EstimatedHeight = actual;
                        if (c.StartBlock >= 0 && c.StartBlock < blocks.Count)
                            _scrollChunkHeights[(c.StartBlock, c.Count)] = (blocks[c.StartBlock], actual);
                    }
                }
            }
            correctionInput[i] = (prevEst, actualOpt);
        }

        double correction = ComputeScrollOffsetCorrection(correctionInput, offset);
        if (Math.Abs(correction) > 0.5 && offset > 0)
            ChapterScroll.Offset = new Vector(ChapterScroll.Offset.X, Math.Max(0, offset + correction));
    }

    private void RenderChunk(int i)
    {
        if (_scrollChunks is null || _vm is null) return;
        var c = _scrollChunks[i];
        if (c.Rendered is not null) return;

        var slice = _vm.VisibleBlocks.Skip(c.StartBlock).Take(c.Count).ToList();
        var sp = new StackPanel { Spacing = 12, Width = _vm.EffectiveColumnWidth };
        _blockRenderer.PopulateBlocksPanel(sp, slice, _vm, forMeasurement: false, out Control? tts);
        if (tts is not null)
        {
            _activeTtsControl = tts;
            _activeTtsParagraph = tts as JustifiedParagraphControl
                ?? tts.GetVisualDescendants().OfType<JustifiedParagraphControl>().FirstOrDefault()
                ?? FindChildJustifiedParagraph(tts);
        }
        ReplacePlaceholderInPlace(ScrollBlocksPanel.Children, c.Placeholder, i, sp);
        c.Rendered = sp;
        c.Placeholder = null;
        WireTextBlockControls(sp, ScrollBlocksPanel);
    }

    private bool EnsureChunkForBlock(int blockIndex)
    {
        int idx = ChunkIndexForBlock(blockIndex);
        if (idx < 0 || _scrollChunks is null || _vm is null) return false;
        var c = _scrollChunks[idx];
        if (c.Rendered is not null) return true;
        RenderChunk(idx);
        ChapterScroll.UpdateLayout();
        if (c.Rendered is not null && c.Rendered.Bounds.Height > 0)
        {
            c.EstimatedHeight = c.Rendered.Bounds.Height;
            if (c.StartBlock >= 0 && c.StartBlock < _vm.VisibleBlocks.Count)
                _scrollChunkHeights[(c.StartBlock, c.Count)] = (_vm.VisibleBlocks[c.StartBlock], c.EstimatedHeight);
        }
        return true;
    }

    private void ClearOtherSelections(Panel targetPanel, Control except)
    {
        SelectionToolbar.IsVisible = false;
        foreach (var other in targetPanel.GetVisualDescendants().OfType<JustifiedParagraphControl>())
        {
            if (!ReferenceEquals(other, except))
                other.ClearSelection();
        }
        foreach (var stb in targetPanel.GetVisualDescendants().OfType<SelectableTextBlock>())
        {
            if (!ReferenceEquals(stb, except))
                stb.ClearSelection();
        }
    }

    private static int GetSelectableTextLength(SelectableTextBlock stb)
    {
        if (stb.Inlines is { Count: > 0 })
        {
            int total = 0;
            foreach (var run in stb.Inlines.OfType<Run>())
                total += run.Text?.Length ?? 0;
            return total;
        }
        return stb.Text?.Length ?? 0;
    }

    private void OnTextControlContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        OpenSharedTextContextMenu();
        e.Handled = true;
    }

    private void OnReadingHostContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (!HasAnyTextSelection() && _pendingSelection is null)
            return;
        OpenSharedTextContextMenu();
        e.Handled = true;
    }

    private void OpenSharedTextContextMenu()
    {
        // Hide the floating SelectionToolbar without clearing _pendingSelection or visual selection,
        // so the context menu appears cleanly without overlapping or losing the selected text.
        SelectionToolbar.IsVisible = false;
        var menu = EnsureSharedTextContextMenu();
        if (menu.IsOpen)
            menu.Close();
        menu.Open(ReadingHost);
    }

    // ═══ Coordinador de selección libre multipárrafo ═══

    private Panel GetActiveBlocksPanel()
        => _vm?.IsPaginatedMode == true ? PaginatedBlocksPanel : ScrollBlocksPanel;

    private static int GetControlSubIndex(Control ctrl)
        => ctrl is EpubBlockRenderer.TableCellTextBlock tc ? tc.CellIndex : 0;

    private static int CompareBlockPos(int blockA, int subA, int blockB, int subB)
    {
        int cmp = blockA.CompareTo(blockB);
        return cmp != 0 ? cmp : subA.CompareTo(subB);
    }

    private static Control GetHitBoxControl(Control ctrl)
        => ctrl is EpubBlockRenderer.TableCellTextBlock && ctrl.Parent is Border cellBorder
            ? cellBorder
            : ctrl;

    private static string JoinSelectedParts(List<(Control Control, int BlockIndex, string Text)> parts)
    {
        if (parts.Count == 0)
            return string.Empty;
        if (parts.Count == 1)
            return parts[0].Text;

        var sb = new System.Text.StringBuilder(parts[0].Text);
        for (int i = 1; i < parts.Count; i++)
        {
            var prev = parts[i - 1];
            var curr = parts[i];
            if (prev.Control is EpubBlockRenderer.TableCellTextBlock prevCell &&
                curr.Control is EpubBlockRenderer.TableCellTextBlock currCell &&
                prev.BlockIndex == curr.BlockIndex)
            {
                sb.Append(prevCell.RowIndex == currCell.RowIndex ? "\t" : Environment.NewLine);
            }
            else
            {
                sb.Append(Environment.NewLine);
                sb.Append(Environment.NewLine);
            }
            sb.Append(curr.Text);
        }
        return sb.ToString();
    }

    private static List<SelectableBlockRef> CollectSelectableBlocks(Panel targetPanel)
    {
        var result = new List<SelectableBlockRef>();
        foreach (var ctrl in targetPanel.GetVisualDescendants().OfType<Control>())
        {
            if (ctrl is JustifiedParagraphControl jpc && jpc.Tag is int jIdx && jIdx >= 0)
                result.Add(new SelectableBlockRef(jpc, jIdx, SubIndex: 0, IsJustified: true));
            else if (ctrl is SelectableTextBlock stb && stb.Tag is int sIdx && sIdx >= 0)
                result.Add(new SelectableBlockRef(stb, sIdx, SubIndex: GetControlSubIndex(stb), IsJustified: false));
        }
        return result;
    }

    private static Control? FindManagedTextControl(Visual? source, out int blockIndex, out int subIndex, out bool isJustified)
    {
        blockIndex = -1;
        subIndex = 0;
        isJustified = false;
        if (source is null) return null;

        var jpc = source as JustifiedParagraphControl ?? source.FindAncestorOfType<JustifiedParagraphControl>();
        if (jpc is not null && jpc.Tag is int jIdx && jIdx >= 0)
        {
            blockIndex = jIdx;
            subIndex = 0;
            isJustified = true;
            return jpc;
        }

        var stb = source as SelectableTextBlock ?? source.FindAncestorOfType<SelectableTextBlock>();
        if (stb is null && source is Border { Child: EpubBlockRenderer.TableCellTextBlock cellTb })
            stb = cellTb;
        if (stb is not null && stb.Tag is int sIdx && sIdx >= 0)
        {
            blockIndex = sIdx;
            subIndex = GetControlSubIndex(stb);
            isJustified = false;
            return stb;
        }

        return null;
    }

    private static int GetControlTextLength(Control ctrl) => ctrl switch
    {
        JustifiedParagraphControl jpc => jpc.TextLength,
        SelectableTextBlock stb => GetSelectableTextLength(stb),
        _ => 0
    };

    private static int HitTestInControl(Control ctrl, Point localPt)
    {
        if (ctrl is JustifiedParagraphControl jpc)
            return jpc.HitTestCharIndex(localPt);

        if (ctrl is SelectableTextBlock stb)
        {
            int len = GetSelectableTextLength(stb);
            if (len <= 0) return 0;
            var hit = stb.TextLayout.HitTestPoint(new Point(Math.Max(0, localPt.X), Math.Max(0, localPt.Y)));
            return Math.Clamp(hit.TextPosition, 0, len);
        }

        return 0;
    }

    private static void SetSelectionInControl(Control ctrl, int start, int end)
    {
        int len = GetControlTextLength(ctrl);
        int s = Math.Clamp(Math.Min(start, end), 0, len);
        int e = Math.Clamp(Math.Max(start, end), 0, len);

        if (ctrl is JustifiedParagraphControl jpc)
        {
            jpc.SetSelection(s, e);
        }
        else if (ctrl is SelectableTextBlock stb)
        {
            if (s == e)
            {
                stb.ClearSelection();
            }
            else
            {
                stb.SelectionStart = s;
                stb.SelectionEnd = e;
            }
        }
    }

    private static void ClearSelectionInControl(Control ctrl)
    {
        if (ctrl is JustifiedParagraphControl jpc)
            jpc.ClearSelection();
        else if (ctrl is SelectableTextBlock stb)
            stb.ClearSelection();
    }

    private void OnReadingHostPointerPressedTunnel(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null || SelectionToolbar.IsPointerOver)
            return;

        var props = e.GetCurrentPoint(ReadingHost).Properties;
        if (!props.IsLeftButtonPressed)
            return;

        var ctrl = FindManagedTextControl(e.Source as Visual, out int blockIdx, out int subIdx, out bool isJustified);
        if (ctrl is null)
        {
            if (e.Source is Visual v &&
                (v is SelectableTextBlock || v.FindAncestorOfType<SelectableTextBlock>() is not null ||
                 v is JustifiedParagraphControl || v.FindAncestorOfType<JustifiedParagraphControl>() is not null))
            {
                _hadSelectionOnPress = HasAnyTextSelection();
                return;
            }
            ReadingHost.Focus();
            return;
        }

        var hostPos = e.GetPosition(ReadingHost);
        var localPos = e.GetPosition(ctrl);

        _paginatedPressPos = null;
        _hadSelectionOnPress = HasAnyTextSelection();
        ClearAllTextSelections();
        ReadingHost.Focus();

        _crossSelActive = true;
        _crossSelMoved = false;
        _crossSelClickCount = e.ClickCount;
        _crossSelMultiClick = e.ClickCount >= 2;
        _crossSelAnchorBlock = blockIdx;
        _crossSelAnchorSub = subIdx;
        _crossSelAnchorChar = HitTestInControl(ctrl, localPos);
        _crossSelPressHostPos = hostPos;
        _crossSelLastHostPos = hostPos;
        _crossSelStartControl = ctrl;

        _crossSelLastStartBlock = blockIdx;
        _crossSelLastStartSub = subIdx;
        _crossSelLastEndBlock = blockIdx;
        _crossSelLastEndSub = subIdx;
        _crossSelLastStartChar = _crossSelAnchorChar;
        _crossSelLastEndChar = _crossSelAnchorChar;

        if (e.ClickCount >= 3)
        {
            int len = GetControlTextLength(ctrl);
            _crossSelAnchorWordStart = 0;
            _crossSelAnchorWordEnd = len;
            _crossSelLastStartChar = 0;
            _crossSelLastEndChar = len;
            SetSelectionInControl(ctrl, 0, len);
            e.Handled = true;
        }
        else if (e.ClickCount == 2)
        {
            var (ws, we) = GetWordBoundsInControl(ctrl, localPos, isJustified);
            _crossSelAnchorWordStart = ws;
            _crossSelAnchorWordEnd = we;
            _crossSelLastStartChar = ws;
            _crossSelLastEndChar = we;
            SetSelectionInControl(ctrl, ws, we);
            e.Handled = true;
        }
        else
        {
            SetSelectionInControl(ctrl, _crossSelAnchorChar, _crossSelAnchorChar);
            // Prevent SelectableTextBlock's internal handler from fighting the coordinator.
            e.Handled = true;
        }

        e.Pointer.Capture(ReadingHost);
    }

    private static (int Start, int End) GetWordBoundsInControl(Control ctrl, Point localPos, bool isJustified)
    {
        if (isJustified && ctrl is JustifiedParagraphControl jpc)
            return jpc.GetWordBoundsAtPoint(localPos);

        if (ctrl is SelectableTextBlock stb)
        {
            string text = stb.Inlines is { Count: > 0 }
                ? string.Concat(stb.Inlines.OfType<Run>().Select(r => r.Text))
                : (stb.Text ?? "");
            if (text.Length == 0) return (0, 0);
            int idx = Math.Clamp(HitTestInControl(stb, localPos), 0, text.Length - 1);
            static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
            if (IsWordChar(text[idx]))
            {
                int s = idx;
                while (s > 0 && IsWordChar(text[s - 1])) s--;
                int e = idx + 1;
                while (e < text.Length && IsWordChar(text[e])) e++;
                return (s, e);
            }
            if (char.IsWhiteSpace(text[idx]))
            {
                int s = idx;
                while (s > 0 && char.IsWhiteSpace(text[s - 1])) s--;
                int e = idx + 1;
                while (e < text.Length && char.IsWhiteSpace(text[e])) e++;
                return (s, e);
            }
            return (idx, idx + 1);
        }

        return (0, 0);
    }

    private void OnReadingHostPointerMovedTunnel(object? sender, PointerEventArgs e)
    {
        if (!_crossSelActive || _vm is null)
            return;

        if (!e.GetCurrentPoint(ReadingHost).Properties.IsLeftButtonPressed)
        {
            FinishCrossBlockSelection(e.GetPosition(ReadingHost), e.Pointer);
            return;
        }

        var hostPos = e.GetPosition(ReadingHost);
        _crossSelLastHostPos = hostPos;
        double dx = hostPos.X - _crossSelPressHostPos.X;
        double dy = hostPos.Y - _crossSelPressHostPos.Y;
        if (!_crossSelMoved && dx * dx + dy * dy > 16.0)
            _crossSelMoved = true;

        if (_crossSelMoved || _crossSelMultiClick)
        {
            UpdateCrossBlockSelection(hostPos);
            UpdateAutoScrollState(hostPos);
            e.Handled = true;
        }
    }

    private void OnReadingHostPointerReleasedTunnel(object? sender, PointerReleasedEventArgs e)
    {
        if (!_crossSelActive)
            return;

        FinishCrossBlockSelection(e.GetPosition(ReadingHost), e.Pointer);
        if (_crossSelMoved || _crossSelMultiClick)
            e.Handled = true;
    }

    private void OnReadingHostPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (!_crossSelActive)
            return;

        _autoScrollTimer.Stop();
        _crossSelActive = false;
        FinalizePendingSelectionFromCoordinator();
    }

    internal static int ComputePaginatedClickTurnDelta(double x, double hostWidth)
    {
        if (hostWidth <= 0) return 0;
        if (x < hostWidth * 0.35) return -1;
        if (x > hostWidth * 0.65) return 1;
        return 0;
    }

    private void FinishCrossBlockSelection(Point hostPos, IPointer pointer)
    {
        _autoScrollTimer.Stop();
        _crossSelLastHostPos = hostPos;
        if (ReferenceEquals(pointer.Captured, ReadingHost))
            pointer.Capture(null);

        bool wasMoved = _crossSelMoved;
        bool wasMultiClick = _crossSelMultiClick;
        var startCtrl = _crossSelStartControl;
        _crossSelActive = false;
        _crossSelStartControl = null;

        if (wasMoved)
            UpdateCrossBlockSelection(hostPos);

        string selectedText = GetSelectedText();
        if (!wasMultiClick && !wasMoved && string.IsNullOrEmpty(selectedText) && startCtrl is JustifiedParagraphControl jpc)
        {
            var localPt = ReadingHost.TranslatePoint(hostPos, jpc) ?? jpc.TranslatePoint(new Point(0, 0), jpc) ?? default;
            if (jpc.GetLinkAt(localPt) is { } link)
            {
                jpc.RaiseLinkClicked(link.Href, link.IsFootnoteRef, localPt);
                return;
            }
        }

        if (!wasMultiClick && !wasMoved && string.IsNullOrEmpty(selectedText) &&
            !_hadSelectionOnPress && _vm is not null && _vm.IsPaginatedMode && _vm.ClickToTurnPage)
        {
            int delta = ComputePaginatedClickTurnDelta(hostPos.X, ReadingHost.Bounds.Width);
            if (delta < 0)
            {
                FinalizePendingSelectionFromCoordinator();
                _vm.PrevStep();
                return;
            }
            if (delta > 0)
            {
                FinalizePendingSelectionFromCoordinator();
                _vm.NextStep();
                return;
            }
        }

        FinalizePendingSelectionFromCoordinator();
    }

    private void FinalizePendingSelectionFromCoordinator()
    {
        string text = GetSelectedText();
        if (!string.IsNullOrEmpty(text) && _crossSelLastStartBlock >= 0 && _crossSelLastEndBlock >= 0)
        {
            _pendingSelection = (
                _crossSelLastStartBlock,
                _crossSelLastStartSub,
                _crossSelLastStartChar,
                _crossSelLastEndBlock,
                _crossSelLastEndSub,
                _crossSelLastEndChar,
                text);
            var targetPanel = GetActiveBlocksPanel();
            Control? firstSelected = null;
            foreach (var br in CollectSelectableBlocks(targetPanel))
            {
                if ((br.Control is JustifiedParagraphControl jpc && jpc.HasSelection) ||
                    (br.Control is SelectableTextBlock stb && !string.IsNullOrEmpty(stb.SelectedText)))
                {
                    firstSelected = br.Control;
                    break;
                }
            }
            if (firstSelected is not null)
                ShowSelectionToolbarNear(firstSelected);
        }
        else
        {
            SelectionToolbar.IsVisible = false;
            _pendingSelection = null;
        }
    }

    private void UpdateAutoScrollState(Point hostPos)
    {
        if (_vm?.IsScrollMode != true || !_crossSelActive)
        {
            _autoScrollTimer.Stop();
            return;
        }

        const double edgeZone = 28.0;
        double hostH = ReadingHost.Bounds.Height;
        bool nearEdge = hostH > 0 && (hostPos.Y < edgeZone || hostPos.Y > hostH - edgeZone);
        if (nearEdge)
        {
            if (!_autoScrollTimer.IsEnabled)
                _autoScrollTimer.Start();
        }
        else
        {
            _autoScrollTimer.Stop();
        }
    }

    private void OnAutoScrollTick(object? sender, EventArgs e)
    {
        if (!_crossSelActive || _vm?.IsScrollMode != true)
        {
            _autoScrollTimer.Stop();
            return;
        }

        const double edgeZone = 28.0;
        double hostH = ReadingHost.Bounds.Height;
        double delta = 0;
        if (_crossSelLastHostPos.Y < edgeZone)
            delta = -Math.Max(6.0, (edgeZone - _crossSelLastHostPos.Y) * 0.75);
        else if (_crossSelLastHostPos.Y > hostH - edgeZone)
            delta = Math.Max(6.0, (_crossSelLastHostPos.Y - (hostH - edgeZone)) * 0.75);

        if (Math.Abs(delta) < 0.1)
        {
            _autoScrollTimer.Stop();
            return;
        }

        double maxY = Math.Max(0, ChapterScroll.Extent.Height - ChapterScroll.Viewport.Height);
        double nextY = Math.Clamp(ChapterScroll.Offset.Y + delta, 0, maxY);
        if (Math.Abs(nextY - ChapterScroll.Offset.Y) > 0.1)
        {
            ChapterScroll.Offset = new Vector(ChapterScroll.Offset.X, nextY);
            UpdateCrossBlockSelection(_crossSelLastHostPos);
        }
    }

    private void UpdateCrossBlockSelection(Point hostPos)
    {
        var targetPanel = GetActiveBlocksPanel();
        var blocks = CollectSelectableBlocks(targetPanel);
        if (blocks.Count == 0) return;

        // Locate the focus block and char offset by 2D bounds (supporting table cells side-by-side).
        SelectableBlockRef focusRef = blocks[0];
        int focusChar = 0;
        bool found = false;

        double firstTop = double.MaxValue;
        double lastBottom = double.MinValue;
        SelectableBlockRef firstRef = blocks[0];
        SelectableBlockRef lastRef = blocks[^1];
        SelectableBlockRef? rowCandidate = null;

        for (int i = 0; i < blocks.Count; i++)
        {
            var br = blocks[i];
            var hitBox = GetHitBoxControl(br.Control);
            var tl = hitBox.TranslatePoint(new Point(0, 0), ReadingHost);
            if (!tl.HasValue) continue;
            double left = tl.Value.X;
            double top = tl.Value.Y;
            double right = left + hitBox.Bounds.Width;
            double bottom = top + hitBox.Bounds.Height;

            if (top < firstTop) { firstTop = top; firstRef = br; }
            if (bottom >= lastBottom) { lastBottom = bottom; lastRef = br; }

            if (hostPos.Y >= top && hostPos.Y <= bottom)
            {
                if (hostPos.X <= right)
                {
                    focusRef = br;
                    var local = ReadingHost.TranslatePoint(hostPos, br.Control) ?? new Point(hostPos.X - left, hostPos.Y - top);
                    focusChar = HitTestInControl(br.Control, local);
                    found = true;
                    break;
                }
                rowCandidate = br;
                continue;
            }
            if (hostPos.Y < top)
            {
                if (rowCandidate is { } rc)
                {
                    focusRef = rc;
                    var local = ReadingHost.TranslatePoint(hostPos, rc.Control)
                        ?? new Point(rc.Control.Bounds.Width, Math.Max(0, rc.Control.Bounds.Height - 1));
                    focusChar = HitTestInControl(rc.Control, local);
                    found = true;
                    break;
                }
                focusRef = br;
                focusChar = 0;
                found = true;
                break;
            }
        }

        if (!found)
        {
            if (rowCandidate is { } rc)
            {
                focusRef = rc;
                var local = ReadingHost.TranslatePoint(hostPos, rc.Control)
                    ?? new Point(rc.Control.Bounds.Width, Math.Max(0, rc.Control.Bounds.Height - 1));
                focusChar = HitTestInControl(rc.Control, local);
            }
            else if (hostPos.Y < firstTop)
            {
                focusRef = firstRef;
                focusChar = 0;
            }
            else
            {
                focusRef = lastRef;
                focusChar = GetControlTextLength(lastRef.Control);
            }
        }

        int startBlock = _crossSelAnchorBlock;
        int startSub = _crossSelAnchorSub;
        int startChar = _crossSelAnchorChar;
        int endBlock = focusRef.BlockIndex;
        int endSub = focusRef.SubIndex;
        int endChar = focusChar;

        int posCmp = CompareBlockPos(endBlock, endSub, startBlock, startSub);
        if (_crossSelMultiClick && posCmp == 0)
        {
            if (_crossSelClickCount >= 3)
            {
                startChar = 0;
                endChar = GetControlTextLength(focusRef.Control);
            }
            else
            {
                var (ws, we) = GetWordBoundsInControl(focusRef.Control, ReadingHost.TranslatePoint(hostPos, focusRef.Control) ?? default, focusRef.IsJustified);
                startChar = Math.Min(_crossSelAnchorWordStart, ws);
                endChar = Math.Max(_crossSelAnchorWordEnd, we);
            }
        }
        else if (posCmp < 0 || (posCmp == 0 && endChar < startChar))
        {
            (startBlock, endBlock) = (endBlock, startBlock);
            (startSub, endSub) = (endSub, startSub);
            (startChar, endChar) = (endChar, startChar);
        }

        _crossSelLastStartBlock = startBlock;
        _crossSelLastStartSub = startSub;
        _crossSelLastStartChar = startChar;
        _crossSelLastEndBlock = endBlock;
        _crossSelLastEndSub = endSub;
        _crossSelLastEndChar = endChar;

        ApplyCrossBlockSelectionRange(targetPanel, startBlock, startChar, endBlock, endChar, out _, out _, startSub, endSub);
    }

    internal void ApplyCrossBlockSelectionRange(
        Panel targetPanel,
        int startBlock,
        int startChar,
        int endBlock,
        int endChar,
        out Control? firstSelectedControl,
        out string combinedText,
        int startSub = 0,
        int endSub = 0)
    {
        firstSelectedControl = null;
        var selectedParts = new List<(Control Control, int BlockIndex, string Text)>();
        var blocks = CollectSelectableBlocks(targetPanel);

        foreach (var br in blocks)
        {
            int cmpStart = CompareBlockPos(br.BlockIndex, br.SubIndex, startBlock, startSub);
            int cmpEnd = CompareBlockPos(br.BlockIndex, br.SubIndex, endBlock, endSub);
            if (cmpStart < 0 || cmpEnd > 0)
            {
                ClearSelectionInControl(br.Control);
                continue;
            }

            int len = GetControlTextLength(br.Control);
            int s = cmpStart == 0 ? Math.Clamp(startChar, 0, len) : 0;
            int e = cmpEnd == 0 ? Math.Clamp(endChar, 0, len) : len;

            SetSelectionInControl(br.Control, s, e);
            if (e > s)
            {
                firstSelectedControl ??= br.Control;
                if (br.Control is JustifiedParagraphControl jpc && jpc.HasSelection)
                    selectedParts.Add((br.Control, br.BlockIndex, jpc.SelectedText));
                else if (br.Control is SelectableTextBlock stb && !string.IsNullOrEmpty(stb.SelectedText))
                    selectedParts.Add((br.Control, br.BlockIndex, stb.SelectedText));
            }
        }

        combinedText = JoinSelectedParts(selectedParts);
    }

    public void FocusReadingSurface()
    {
        if (!IsEffectivelyVisible) return;
        RestoreSelectionFocusOrReadingHost();
    }

    private void RestoreSelectionFocusOrReadingHost()
    {
        if (_vm is null) return;
        if (ReadingHost.IsEffectivelyVisible)
            ReadingHost.Focus();
        else if (IsEffectivelyVisible)
            Focus();
    }

    private string GetSelectedText()
    {
        if (_vm is null) return string.Empty;
        var targetPanel = _vm.IsPaginatedMode ? PaginatedBlocksPanel : ScrollBlocksPanel;

        var selectedParts = new List<(Control Control, int BlockIndex, string Text)>();
        foreach (var ctrl in targetPanel.GetVisualDescendants())
        {
            if (ctrl is JustifiedParagraphControl jpc && jpc.HasSelection)
                selectedParts.Add((jpc, jpc.Tag is int jIdx ? jIdx : -1, jpc.SelectedText));
            else if (ctrl is SelectableTextBlock stb && !string.IsNullOrEmpty(stb.SelectedText))
                selectedParts.Add((stb, stb.Tag is int sIdx ? sIdx : -1, stb.SelectedText));
        }

        return JoinSelectedParts(selectedParts);
    }

    public async Task<bool> TryCopySelectedTextAsync()
    {
        string text = GetSelectedText();
        if (string.IsNullOrEmpty(text))
            text = _pendingSelection?.SelectedText ?? string.Empty;
        if (string.IsNullOrEmpty(text)) return false;

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return false;

        await clipboard.SetTextAsync(text);
        return true;
    }

    private ContextMenu EnsureSharedTextContextMenu()
    {
        if (_sharedTextContextMenu is not null)
            return _sharedTextContextMenu;

        _ctxCopyItem = new MenuItem { Header = _vm?.Loc["epub.copySelection"] ?? "Copy" };
        _ctxCopyItem.Click += async (_, _) =>
        {
            try
            {
                await TryCopySelectedTextAsync();
            }
            catch (Exception ex)
            {
                _vm?.Log?.Warn("EPUB", $"Error copiando selección desde menú contextual: {ex.Message}");
            }
            HideSelectionToolbar();
        };

        _ctxDictItem = new MenuItem { Header = _vm?.Loc["epub.dictionary"] ?? "Dictionary" };
        _ctxDictItem.Click += (_, _) =>
        {
            var sel = GetSelectedText();
            if (string.IsNullOrWhiteSpace(sel))
                sel = _pendingSelection?.SelectedText ?? string.Empty;
            HideSelectionToolbar();
            if (!string.IsNullOrWhiteSpace(sel))
                _vm?.LookupWord(sel);
        };

        _ctxGoogleItem = new MenuItem { Header = _vm?.Loc["epub.translateGoogle"] ?? "Google Translate" };
        _ctxGoogleItem.Click += (_, _) => OpenTranslationInBrowser("google");

        _ctxDeepLItem = new MenuItem { Header = _vm?.Loc["epub.translateDeepL"] ?? "DeepL" };
        _ctxDeepLItem.Click += (_, _) => OpenTranslationInBrowser("deepl");

        _ctxBingItem = new MenuItem { Header = _vm?.Loc["epub.translateBing"] ?? "Bing Translator" };
        _ctxBingItem.Click += (_, _) => OpenTranslationInBrowser("bing");

        _ctxTranslateItem = new MenuItem
        {
            Header = _vm?.Loc["epub.translateSelection"] ?? "Translate",
            Items = { _ctxGoogleItem, _ctxDeepLItem, _ctxBingItem }
        };

        _sharedTextContextMenu = new ContextMenu
        {
            Placement = PlacementMode.Pointer,
            Items = { _ctxCopyItem, _ctxDictItem, new Separator(), _ctxTranslateItem }
        };
        _sharedTextContextMenu.Opening += OnTextContextMenuOpening;
        return _sharedTextContextMenu;
    }

    private void OnTextContextMenuOpening(object? sender, EventArgs e)
    {
        if (_ctxCopyItem is null || _ctxDictItem is null || _ctxTranslateItem is null)
            return;

        _ctxCopyItem.Header = _vm?.Loc["epub.copySelection"] ?? "Copy";
        _ctxDictItem.Header = _vm?.Loc["epub.dictionary"] ?? "Dictionary";
        _ctxTranslateItem.Header = _vm?.Loc["epub.translateSelection"] ?? "Translate";
        if (_ctxGoogleItem is not null) _ctxGoogleItem.Header = _vm?.Loc["epub.translateGoogle"] ?? "Google Translate";
        if (_ctxDeepLItem is not null) _ctxDeepLItem.Header = _vm?.Loc["epub.translateDeepL"] ?? "DeepL";
        if (_ctxBingItem is not null) _ctxBingItem.Header = _vm?.Loc["epub.translateBing"] ?? "Bing Translator";

        bool hasSelection = !string.IsNullOrWhiteSpace(GetSelectedText()) ||
                            !string.IsNullOrWhiteSpace(_pendingSelection?.SelectedText);
        _ctxCopyItem.IsEnabled = hasSelection;
        _ctxDictItem.IsEnabled = hasSelection;
        _ctxTranslateItem.IsEnabled = hasSelection;

        PopulateTranslationMenuItems(_cachedTranslationInventory);

        if (_cachedTranslationInventory is null || DateTime.UtcNow - _translationInventoryUtc > TranslationInventoryCacheTtl)
            RefreshTranslationInventoryAsync();
    }

    private void RefreshTranslationInventoryAsync()
    {
        if (_translationInventoryRefreshing) return;
        _translationInventoryRefreshing = true;
        _ = Task.Run(() =>
        {
            TranslationModelInventory? inv = null;
            try
            {
                inv = TranslationModelDiscovery.DiscoverModels();
            }
            catch (Exception ex)
            {
                _vm?.Log?.Warn("Translation", "Error al descubrir modelos de traducción", ex);
            }
            Dispatcher.UIThread.Post(() =>
            {
                _translationInventoryRefreshing = false;
                if (inv is null) return;
                _cachedTranslationInventory = inv;
                _translationInventoryUtc = DateTime.UtcNow;
                if (_sharedTextContextMenu?.IsOpen == true)
                    PopulateTranslationMenuItems(inv);
            });
        });
    }

    private void PopulateTranslationMenuItems(TranslationModelInventory? inventory)
    {
        if (_ctxTranslateItem is null || _ctxGoogleItem is null || _ctxDeepLItem is null || _ctxBingItem is null)
            return;

        _ctxTranslateItem.Items.Clear();
        if (inventory is { HasAnyModel: true })
        {
            string localSuffix = _vm?.Loc["epub.translateLocalSuffix"] ?? "Local";
            string bridgeSuffix = _vm?.Loc["epub.translateLocalBridgeSuffix"] ?? "Local, vía EN";

            foreach (var model in inventory.Models)
            {
                if (model.Descriptor.Kind != TranslationModelKind.OpusMt)
                    continue;

                string targetId = model.Descriptor.Id;
                var item = new MenuItem { Header = $"{model.Descriptor.DisplayName} ({localSuffix})" };
                item.Click += (_, _) => OpenLocalTranslationWindow(inventory, targetId);
                _ctxTranslateItem.Items.Add(item);
            }

            foreach (var bridge in inventory.BridgePairs)
            {
                string targetId = $"bridge:{bridge.SourceLang}-{bridge.TargetLang}";
                var item = new MenuItem
                {
                    Header = $"{bridge.SourceLang.ToUpperInvariant()} → {bridge.TargetLang.ToUpperInvariant()} ({bridgeSuffix})"
                };
                item.Click += (_, _) => OpenLocalTranslationWindow(inventory, targetId);
                _ctxTranslateItem.Items.Add(item);
            }

            if (inventory.HasNllb)
            {
                var nllbItem = new MenuItem
                {
                    Header = _vm?.Loc["epub.translateNllb"] ?? "NLLB-200 (Multilingüe)..."
                };
                nllbItem.Click += (_, _) => OpenLocalTranslationWindow(inventory, "nllb-200");
                _ctxTranslateItem.Items.Add(nllbItem);
            }

            _ctxTranslateItem.Items.Add(new Separator());
        }

        _ctxTranslateItem.Items.Add(_ctxGoogleItem);
        _ctxTranslateItem.Items.Add(_ctxDeepLItem);
        _ctxTranslateItem.Items.Add(_ctxBingItem);
    }

    private void OpenLocalTranslationWindow(TranslationModelInventory inventory, string targetId)
    {
        string text = GetSelectedText();
        if (string.IsNullOrWhiteSpace(text))
            text = _pendingSelection?.SelectedText ?? string.Empty;
        HideSelectionToolbar();
        if (string.IsNullOrWhiteSpace(text) || _vm is null) return;

        var translationService = (Application.Current as App)?.Services?.GetService<ITranslationService>();
        if (translationService is null) return;

        if (_translationVm is null)
        {
            _translationVm = new TranslationWindowViewModel(
                translationService,
                _vm.Loc,
                (Application.Current as App)?.Services?.GetService<LupasReader.Services.LogService>())
            {
                CopyToClipboardRequested = async copied =>
                {
                    try
                    {
                        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                        if (clipboard is not null)
                            await clipboard.SetTextAsync(copied);
                    }
                    catch (Exception ex)
                    {
                        _vm?.Log?.Warn("Translation", $"Error copiando traducción al portapapeles: {ex.Message}");
                    }
                }
            };
            TranslationPanel.DataContext = _translationVm;
        }

        TranslationPanel.IsVisible = true;
        Dispatcher.UIThread.Post(PositionOrClampTranslationPanel, DispatcherPriority.Loaded);

        string? defaultNllbTgt = _vm.Loc.CurrentLanguage;
        _translationVm.StartTranslation(text, inventory, targetId, nllbTgtShort: defaultNllbTgt);
    }

    private void HideSelectionToolbar()
    {
        SelectionToolbar.IsVisible = false;
        _pendingSelection = null;
        _activeSelectionControl = null;
    }

    private void OpenTranslationInBrowser(string provider)
    {
        string text = GetSelectedText();
        if (string.IsNullOrWhiteSpace(text))
            text = _pendingSelection?.SelectedText ?? string.Empty;
        HideSelectionToolbar();
        if (string.IsNullOrWhiteSpace(text)) return;

        string targetLang = _vm?.Loc.CurrentLanguage ?? "es";
        string url = BuildTranslationUrl(provider, text, targetLang);
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _vm?.Log?.Warn("Translation", $"No se pudo abrir la traducción en el navegador: {ex.Message}", ex);
            _vm?.ShowHud(ex.Message, force: true);
        }
    }

    public static string BuildTranslationUrl(string provider, string text, string targetLang)
    {
        string lang = string.IsNullOrWhiteSpace(targetLang) ? "es" : targetLang.Trim().ToLowerInvariant();
        string encoded = Uri.EscapeDataString(text.Trim());
        return provider.ToLowerInvariant() switch
        {
            "deepl" => $"https://www.deepl.com/translator#auto/{Uri.EscapeDataString(lang)}/{encoded}",
            "bing" => $"https://www.bing.com/translator?from=auto&to={Uri.EscapeDataString(lang)}&text={encoded}",
            _ => $"https://translate.google.com/?sl=auto&tl={Uri.EscapeDataString(lang)}&text={encoded}&op=translate"
        };
    }

    internal static double[] ComputeTableColumnWidths(
        int[] maxLens,
        double?[] shortNaturalWidths,
        double totalTableWidth,
        int cellPaddingH)
        => EpubBlockRenderer.ComputeTableColumnWidths(maxLens, shortNaturalWidths, totalTableWidth, cellPaddingH);

    private static Control? BuildTableControl(EpubContentBlock block, EpubReaderViewModel vm, int chapterBlockIndex)
        => EpubBlockRenderer.BuildTableControl(block, vm, chapterBlockIndex);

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

    // UI-03: si se pierde la captura (Alt+Tab, diálogo del sistema, cancelación),
    // PointerReleased puede no llegar; sin este handler el tirador queda en modo
    // "redimensionando" y responde al hover.
    private void TocSplitter_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _isResizingToc = false;
    }

    private void ReadingArea_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null) return;
        var pt = e.GetCurrentPoint(ReadingHost);
        if (!pt.Properties.IsLeftButtonPressed) return;
        _paginatedPressPos = pt.Position;
        _hadSelectionOnPress = HasAnyTextSelection();
    }

    private void ReadingArea_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_paginatedPressPos is not { } start || _vm is null)
        {
            _paginatedPressPos = null;
            return;
        }

        _paginatedPressPos = null;
        if (e.InitialPressMouseButton != MouseButton.Left) return;

        var end = e.GetPosition(ReadingHost);
        if (double.Hypot(end.X - start.X, end.Y - start.Y) >= 6)
            return;

        if (_hadSelectionOnPress)
        {
            ClearAllTextSelections();
            return;
        }

        if (HasAnyTextSelection())
            return;

        if (!_vm.IsPaginatedMode || !_vm.ClickToTurnPage)
            return;

        int delta = ComputePaginatedClickTurnDelta(end.X, ReadingHost.Bounds.Width);
        if (delta < 0)
            _vm.PrevStep();
        else if (delta > 0)
            _vm.NextStep();
    }

    private bool HasAnyTextSelection()
    {
        return PaginatedBlocksPanel.GetVisualDescendants().OfType<SelectableTextBlock>().Any(tb => !string.IsNullOrEmpty(tb.SelectedText)) ||
               PaginatedBlocksPanel.GetVisualDescendants().OfType<JustifiedParagraphControl>().Any(j => j.HasSelection) ||
               ScrollBlocksPanel.GetVisualDescendants().OfType<SelectableTextBlock>().Any(tb => !string.IsNullOrEmpty(tb.SelectedText)) ||
               ScrollBlocksPanel.GetVisualDescendants().OfType<JustifiedParagraphControl>().Any(j => j.HasSelection);
    }

    private void ClearAllTextSelections()
    {
        foreach (var jpc in RootGrid.GetVisualDescendants().OfType<JustifiedParagraphControl>())
            jpc.ClearSelection();
        foreach (var stb in RootGrid.GetVisualDescendants().OfType<SelectableTextBlock>())
            stb.ClearSelection();
        SelectionToolbar.IsVisible = false;
        _activeSelectionControl = null;
        _pendingSelection = null;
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

    private void OnScrollRestoreRequested(double offsetY)
    {
        Dispatcher.UIThread.Post(() =>
        {
            double maxY = Math.Max(0, ChapterScroll.Extent.Height - ChapterScroll.Viewport.Height);
            ChapterScroll.Offset = new Vector(0, Math.Clamp(offsetY, 0, maxY));
        }, DispatcherPriority.Loaded);
    }

    private void OnRootPointerPressedTunnel(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null) return;
        var props = e.GetCurrentPoint(this).Properties;
        if (props.PointerUpdateKind == PointerUpdateKind.XButton1Pressed && _vm.CanJumpBack)
        {
            _vm.JumpBackCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (_vm.IsFootnotePopupOpen && (props.IsLeftButtonPressed || props.IsRightButtonPressed))
        {
            if (e.Source is Visual v && IsVisualInside(v, FootnotePopup))
                return;

            var hitJpc = e.Source as JustifiedParagraphControl
                         ?? (e.Source as Visual)?.FindAncestorOfType<JustifiedParagraphControl>();
            bool clickedAnotherLink = props.IsLeftButtonPressed &&
                                      hitJpc is not null &&
                                      hitJpc.HasLinkAt(e.GetPosition(hitJpc));

            _vm.CloseFootnotePopup();
            if (!clickedAnotherLink)
            {
                FocusReadingSurface();
                Dispatcher.UIThread.Post(FocusReadingSurface, DispatcherPriority.Input);
                e.Handled = true;
            }
        }
    }

    private static bool IsVisualInside(Visual node, Visual container)
    {
        Visual? cur = node;
        while (cur is not null)
        {
            if (ReferenceEquals(cur, container)) return true;
            cur = cur.GetVisualParent();
        }
        return false;
    }

    private void HandleLinkClicked(Control source, string href, bool isFootnoteRef, Point localPt)
    {
        if (_vm is null || string.IsNullOrWhiteSpace(href)) return;

        if (EpubHtmlParser.IsExternalUrl(href))
        {
            try
            {
                Process.Start(new ProcessStartInfo(href) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _vm.Log?.Warn("EPUB", $"No se pudo abrir el enlace externo '{href}': {ex.Message}", ex);
                _vm.ShowHud(ex.Message, force: true);
            }
            return;
        }

        var (targetChapter, fragment, footnoteText, isFootnoteTarget) = _vm.Book.ResolveInternalLink(_vm.CurrentChapterIndex, href);
        if ((isFootnoteRef || isFootnoteTarget) && !string.IsNullOrWhiteSpace(footnoteText))
        {
            string title = _vm.Loc["epub.footnoteTitle"];
            _vm.OpenFootnotePopup(title, footnoteText, targetChapter, fragment);
            PositionFootnotePopupNear(source, localPt);
            Dispatcher.UIThread.Post(() => PositionFootnotePopupNear(source, localPt), DispatcherPriority.Loaded);
            return;
        }

        if (targetChapter >= 0)
        {
            _vm.NavigateToInternalTarget(targetChapter, fragment, ChapterScroll.Offset.Y);
        }
    }

    private void PositionFootnotePopupNear(Control source, Point localPt)
    {
        const double margin = 12;
        double rootW = RootGrid.Bounds.Width > 0 ? RootGrid.Bounds.Width : 900;
        double rootH = RootGrid.Bounds.Height > 0 ? RootGrid.Bounds.Height : 650;
        double popW = FootnotePopup.Bounds.Width > 0 ? FootnotePopup.Bounds.Width : 400;
        double popH = FootnotePopup.Bounds.Height > 0 ? FootnotePopup.Bounds.Height : 160;

        var rootPt = source.TranslatePoint(localPt, RootGrid) ?? new Point(rootW * 0.5 - popW * 0.5, rootH * 0.4);
        double x = Math.Clamp(rootPt.X - popW * 0.35, margin, Math.Max(margin, rootW - popW - margin));
        double y = rootPt.Y + 24;
        if (y + popH > rootH - margin)
            y = Math.Max(margin, rootPt.Y - popH - 16);

        _footnoteTransform.X = x;
        _footnoteTransform.Y = y;
    }

    private void PositionOrClampOptionsPanel()
    {
        double rootH = RootGrid.Bounds.Height > 0 ? RootGrid.Bounds.Height : 650;
        OptionsPanel.MaxHeight = Math.Max(260, rootH - 64);
        _optionsDrag.EnsurePlacedAndClamped();
    }

    private void OptionsHeader_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Control c && c.FindAncestorOfType<Button>() is not null) return;
        _optionsDrag.BeginDrag(sender, e);
    }

    private void OptionsHeader_PointerMoved(object? sender, PointerEventArgs e)
        => _optionsDrag.UpdateDrag(e);

    private void OptionsHeader_PointerReleased(object? sender, PointerReleasedEventArgs e)
        => _optionsDrag.EndDrag(e);

    public bool TryCloseTransientOverlay()
    {
        if (_vm is null) return false;
        if (_vm.IsMetadataOpen)
        {
            _vm.IsMetadataOpen = false;
            FocusReadingSurface();
            return true;
        }
        if (TranslationPanel.IsVisible)
        {
            _translationVm?.Cancel();
            TranslationPanel.IsVisible = false;
            FocusReadingSurface();
            return true;
        }
        if (_vm.IsFootnotePopupOpen)
        {
            _vm.CloseFootnotePopup();
            FocusReadingSurface();
            return true;
        }
        if (_vm.IsDictionaryOpen)
        {
            _vm.IsDictionaryOpen = false;
            FocusReadingSurface();
            return true;
        }
        if (_vm.IsTtsSettingsOpen)
        {
            _vm.IsTtsSettingsOpen = false;
            FocusReadingSurface();
            return true;
        }
        if (_vm.IsSearchOpen)
        {
            _vm.CloseSearch();
            FocusReadingSurface();
            return true;
        }
        if (_vm.IsOptionsOpen)
        {
            _vm.IsOptionsOpen = false;
            FocusReadingSurface();
            return true;
        }
        return false;
    }

    private void NightBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (this.FindAncestorOfType<MainWindow>()?.DataContext is MainWindowViewModel mvm)
            mvm.ToggleNightFilterCommand.Execute(null);
    }

    private void SearchBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        if (e.Key == Key.Enter || e.Key == Key.Return)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                _ = _vm.FindPrev();
            else
                _ = _vm.FindNext();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm.CloseSearch();
            FocusReadingSurface();
            e.Handled = true;
        }
    }

    private void HighlightColor_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || _pendingSelection is not { } sel) return;
        string hex = (sender as Button)?.Tag as string ?? "#FFE066";
        var toAdd = sel;
        ClearAllTextSelections();
        _vm.AddHighlight(toAdd.StartBlockIndex, toAdd.StartChar, toAdd.EndChar, hex, toAdd.SelectedText, endBlockIndex: toAdd.EndBlockIndex);
        ReadingHost.Focus();
    }

    public bool IsNoteModalOpen => NoteModalOverlay.IsVisible;

    public void CloseNoteModal()
    {
        _editingHighlightNote = null;
        NoteModalOverlay.IsVisible = false;
        ReadingHost.Focus();
    }

    private void SelectionNote_Click(object? sender, RoutedEventArgs e)
    {
        if (_pendingSelection is null) return;
        _editingHighlightNote = null;
        NoteInputBox.Text = "";
        _activeSelectionControl = null;
        SelectionToolbar.IsVisible = false;
        NoteModalOverlay.IsVisible = true;
        Dispatcher.UIThread.Post(() => NoteInputBox.Focus(), DispatcherPriority.Input);
    }

    private async void SelectionCopy_Click(object? sender, RoutedEventArgs e)
    {
        string textToCopy = GetSelectedText();
        if (string.IsNullOrEmpty(textToCopy))
            textToCopy = _pendingSelection?.SelectedText ?? string.Empty;

        HideSelectionToolbar();

        if (!string.IsNullOrEmpty(textToCopy))
        {
            try
            {
                var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                if (clipboard is not null)
                    await clipboard.SetTextAsync(textToCopy);
            }
            catch (Exception ex)
            {
                _vm?.Log?.Warn("EPUB", $"Error copiando selección: {ex.Message}");
            }
        }

        if (ReadingHost.IsEffectivelyVisible)
            ReadingHost.Focus();
    }

    private void AnnotationEditNote_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is EbookHighlightEntry entry)
        {
            _editingHighlightNote = entry;
            _pendingSelection = null;
            NoteInputBox.Text = entry.Note;
            NoteModalOverlay.IsVisible = true;
            Dispatcher.UIThread.Post(() => NoteInputBox.Focus(), DispatcherPriority.Input);
            e.Handled = true;
        }
    }

    private void NoteSave_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        string note = NoteInputBox.Text ?? "";
        if (_editingHighlightNote is not null)
        {
            _vm.UpdateHighlightNote(_editingHighlightNote.Id, note);
        }
        else if (_pendingSelection is { } sel)
        {
            _vm.AddHighlight(sel.StartBlockIndex, sel.StartChar, sel.EndChar, "#FFE066", sel.SelectedText, note, endBlockIndex: sel.EndBlockIndex);
        }

        _editingHighlightNote = null;
        _pendingSelection = null;
        NoteModalOverlay.IsVisible = false;
        ReadingHost.Focus();
    }

    private void NoteCancel_Click(object? sender, RoutedEventArgs e) => CloseNoteModal();

    private void TtsPlayPause_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (!_vm.IsTtsPlaying && TryFindSelectionForTts(out int visibleIdx, out int startChar))
        {
            _vm.StartSpeakingFromSelection(visibleIdx, startChar);
            return;
        }
        _vm.TtsPlayPauseCommand.Execute(null);
    }

    private bool TryFindSelectionForTts(out int visibleBlockIndex, out int startChar)
    {
        visibleBlockIndex = -1;
        startChar = 0;
        if (_vm is null) return false;

        var targetPanel = _vm.IsPaginatedMode ? PaginatedBlocksPanel : ScrollBlocksPanel;
        foreach (var ctrl in targetPanel.GetVisualDescendants())
        {
            if (ctrl is JustifiedParagraphControl jpc && jpc.HasSelection && jpc.Tag is int chIdx1)
            {
                visibleBlockIndex = FindVisibleIndexByChapterBlock(chIdx1);
                startChar = Math.Max(0, jpc.SelectionStart - jpc.PrefixLength);
                return visibleBlockIndex >= 0;
            }
            if (ctrl is SelectableTextBlock stb && !string.IsNullOrEmpty(stb.SelectedText) && stb.Tag is int chIdx2)
            {
                visibleBlockIndex = FindVisibleIndexByChapterBlock(chIdx2);
                if (visibleBlockIndex < 0) return false;
                int prefixLen = _vm.VisibleBlocks[visibleBlockIndex].Kind == EpubBlockKind.ListItem ? 2 : 0;
                startChar = Math.Max(0, Math.Min(stb.SelectionStart, stb.SelectionEnd) - prefixLen);
                return true;
            }
        }
        return false;
    }

    private int FindVisibleIndexByChapterBlock(int chapterBlockIndex)
    {
        if (_vm is null) return -1;
        for (int i = 0; i < _vm.VisibleBlocks.Count; i++)
        {
            if (_vm.GetChapterBlockIndex(_vm.VisibleBlocks[i]) == chapterBlockIndex)
                return i;
        }
        return -1;
    }

    private void TtsHeader_PointerPressed(object? sender, PointerPressedEventArgs e)
        => _ttsDrag.BeginDrag(sender, e);

    private void TtsHeader_PointerMoved(object? sender, PointerEventArgs e)
        => _ttsDrag.UpdateDrag(e);

    private void TtsHeader_PointerReleased(object? sender, PointerReleasedEventArgs e)
        => _ttsDrag.EndDrag(e);

    private void ClampTtsPlayerPosition()
    {
        _ttsDrag.Clamp();
        if (_vm?.IsTtsSettingsOpen == true)
            PositionTtsSettingsPanel();
    }

    private void PositionTtsSettingsPanel()
    {
        const double margin = 12;
        const double gap = 6;
        double rootW = RootGrid.Bounds.Width > 0 ? RootGrid.Bounds.Width : 900;
        double rootH = RootGrid.Bounds.Height > 0 ? RootGrid.Bounds.Height : 600;
        double playerH = TtsPlayerPanel.Bounds.Height > 0 ? TtsPlayerPanel.Bounds.Height : 72;
        double cfgW = TtsSettingsPanel.Bounds.Width > 0 ? TtsSettingsPanel.Bounds.Width : 580;
        double cfgH = TtsSettingsPanel.Bounds.Height > 0 ? TtsSettingsPanel.Bounds.Height : 330;

        double targetX = Math.Clamp(_ttsDrag.Transform.X, margin, Math.Max(margin, rootW - cfgW - margin));
        double belowY = _ttsDrag.Transform.Y + playerH + gap;
        double targetY;

        if (belowY + cfgH + margin <= rootH)
        {
            targetY = belowY;
        }
        else
        {
            double aboveY = _ttsDrag.Transform.Y - cfgH - gap;
            targetY = aboveY >= margin
                ? aboveY
                : Math.Clamp(rootH - cfgH - margin, margin, Math.Max(margin, rootH - cfgH - margin));
        }

        _ttsSettingsTransform.X = targetX;
        _ttsSettingsTransform.Y = targetY;
    }

    private void BookmarkItem_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Border { DataContext: EbookBookmarkEntry entry } &&
            e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _vm.GoToBookmarkCommand.Execute(entry);
        }
    }

    private void HighlightItem_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Border { DataContext: EbookHighlightEntry entry } &&
            e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _vm.GoToHighlightCommand.Execute(entry);
        }
    }

    private void ExportAudioChapter_Click(object? sender, RoutedEventArgs e)
        => _ = OpenAudioExportDialogAsync(isWholeBook: false);

    private void ExportAudioBook_Click(object? sender, RoutedEventArgs e)
        => _ = OpenAudioExportDialogAsync(isWholeBook: true);

    private async System.Threading.Tasks.Task OpenAudioExportDialogAsync(bool isWholeBook)
    {
        if (_vm is null) return;
        try
        {
            _vm.TtsStopCommand.Execute(null);
            // Cerrar el panel flotante de configuración de voz si está abierto para evitar duplicar ventanas
            if (_vm.IsTtsSettingsOpen)
                _vm.IsTtsSettingsOpen = false;

            var dialogVm = _vm.CreateAudioExportViewModel(isWholeBook);
            if (dialogVm is null) return;

            var owner = TopLevel.GetTopLevel(this) as Window;
            var win = new AudioExportWindow { DataContext = dialogVm };

            dialogVm.OpenVoiceSettingsAsync = async () =>
            {
                var ttsWin = new TtsSettingsWindow { DataContext = _vm };
                await ttsWin.ShowDialog(win);
                var snap = _vm.GetCurrentTtsVoiceSnapshot();
                dialogVm.UpdateVoiceSettings(snap.VoiceId, snap.VoiceDisplayName, snap.Rate, snap.Volume, snap.Pitch, snap.ParagraphPauseMs);
            };

            if (owner is not null)
                await win.ShowDialog(owner);
            else
                win.Show();
        }
        catch (Exception ex)
        {
            _vm.Log?.Error("AudioExport", $"Error abriendo diálogo de exportación de audio: {ex.Message}", ex);
        }
    }

    private void ShowSelectionToolbarNear(Control targetControl)
    {
        _activeSelectionControl = targetControl;
        SelectionToolbar.IsVisible = true;
        UpdateSelectionToolbarPosition();
        Dispatcher.UIThread.Post(UpdateSelectionToolbarPosition, DispatcherPriority.Loaded);
    }

    private void UpdateSelectionToolbarPosition()
    {
        if (!SelectionToolbar.IsVisible)
            return;

        const double margin = 12;
        const double gap = 8;

        double hostW = ReadingHost.Bounds.Width > 0 ? ReadingHost.Bounds.Width : 900;
        double hostH = ReadingHost.Bounds.Height > 0 ? ReadingHost.Bounds.Height : 600;
        double barW = SelectionToolbar.Bounds.Width;
        double barH = SelectionToolbar.Bounds.Height;
        if (barW <= 0 || barH <= 0)
        {
            SelectionToolbar.Measure(Size.Infinity);
            if (barW <= 0) barW = SelectionToolbar.DesiredSize.Width > 0 ? SelectionToolbar.DesiredSize.Width : 280;
            if (barH <= 0) barH = SelectionToolbar.DesiredSize.Height > 0 ? SelectionToolbar.DesiredSize.Height : 40;
        }

        double maxX = Math.Max(margin, hostW - barW - margin);
        double maxY = Math.Max(margin, hostH - barH - margin);
        Rect? unionHostSel = GetCombinedSelectionBoundsInHost();
        if (unionHostSel is { } u)
        {
            double selCenterX = (u.Left + u.Right) * 0.5;
            _selectionToolbarTransform.X = Math.Clamp(selCenterX - barW * 0.5, margin, maxX);

            double aboveY = u.Top - barH - gap;
            _selectionToolbarTransform.Y = aboveY >= margin
                ? Math.Clamp(aboveY, margin, maxY)
                : Math.Clamp(u.Bottom + gap, margin, maxY);
            return;
        }

        Rect? localSel = GetSelectionBoundsInControl(_activeSelectionControl);
        if (localSel is { } r && _activeSelectionControl is not null)
        {
            var topLeftPt = _activeSelectionControl.TranslatePoint(new Point(r.Left, r.Top), ReadingHost);
            var botRightPt = _activeSelectionControl.TranslatePoint(new Point(r.Right, r.Bottom), ReadingHost);
            if (topLeftPt is { } tl && botRightPt is { } br)
            {
                double selCenterX = (tl.X + br.X) * 0.5;
                _selectionToolbarTransform.X = Math.Clamp(selCenterX - barW * 0.5, margin, maxX);

                double aboveY = tl.Y - barH - gap;
                _selectionToolbarTransform.Y = aboveY >= margin
                    ? Math.Clamp(aboveY, margin, maxY)
                    : Math.Clamp(br.Y + gap, margin, maxY);
                return;
            }
        }

        _selectionToolbarTransform.X = Math.Clamp((hostW - barW) * 0.5, margin, maxX);
        _selectionToolbarTransform.Y = margin;
    }

    private Rect? GetCombinedSelectionBoundsInHost()
    {
        if (_vm is null) return null;
        var targetPanel = _vm.IsPaginatedMode ? PaginatedBlocksPanel : ScrollBlocksPanel;
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        bool any = false;

        foreach (var ctrl in targetPanel.GetVisualDescendants().OfType<Control>())
        {
            Rect? local = null;
            if (ctrl is JustifiedParagraphControl jpc && jpc.HasSelection)
                local = jpc.GetSelectionBounds();
            else if (ctrl is SelectableTextBlock stb && !string.IsNullOrEmpty(stb.SelectedText))
                local = GetSelectionBoundsInControl(stb);

            if (local is not { } r) continue;
            var tl = ctrl.TranslatePoint(new Point(r.Left, r.Top), ReadingHost);
            var br = ctrl.TranslatePoint(new Point(r.Right, r.Bottom), ReadingHost);
            if (tl is not { } p1 || br is not { } p2) continue;

            minX = Math.Min(minX, Math.Min(p1.X, p2.X));
            minY = Math.Min(minY, Math.Min(p1.Y, p2.Y));
            maxX = Math.Max(maxX, Math.Max(p1.X, p2.X));
            maxY = Math.Max(maxY, Math.Max(p1.Y, p2.Y));
            any = true;
        }

        return any ? new Rect(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY)) : null;
    }

    private static Rect? GetSelectionBoundsInControl(Control? control)
    {
        if (control is JustifiedParagraphControl jpc)
            return jpc.GetSelectionBounds();

        if (control is SelectableTextBlock stb && !string.IsNullOrEmpty(stb.SelectedText))
        {
            int s = Math.Min(stb.SelectionStart, stb.SelectionEnd);
            int e = Math.Max(stb.SelectionStart, stb.SelectionEnd);
            if (e > s)
            {
                double minX = double.MaxValue;
                double maxX = double.MinValue;
                double minY = double.MaxValue;
                double maxY = double.MinValue;
                foreach (var rect in stb.TextLayout.HitTestTextRange(s, e - s))
                {
                    minX = Math.Min(minX, rect.Left);
                    maxX = Math.Max(maxX, rect.Right);
                    minY = Math.Min(minY, rect.Top);
                    maxY = Math.Max(maxY, rect.Bottom);
                }
                if (maxY > minY)
                {
                    if (maxX <= minX) { minX = 0; maxX = stb.Bounds.Width; }
                    return new Rect(minX, minY, Math.Max(1, maxX - minX), maxY - minY);
                }
            }
        }

        return null;
    }

    private void SelectionToolbar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }

    private void SelectionToolbar_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        e.Handled = true;
    }

    private void SelectionDictionary_Click(object? sender, RoutedEventArgs e)
    {
        var sel = _pendingSelection?.SelectedText;
        if (string.IsNullOrWhiteSpace(sel))
            sel = GetSelectedText();
        if (!string.IsNullOrWhiteSpace(sel))
            _vm?.LookupWord(sel);
    }

    private void DictionaryHeader_PointerPressed(object? sender, PointerPressedEventArgs e)
        => _dictionaryDrag.BeginDrag(sender, e);

    private void DictionaryHeader_PointerMoved(object? sender, PointerEventArgs e)
        => _dictionaryDrag.UpdateDrag(e);

    private void DictionaryHeader_PointerReleased(object? sender, PointerReleasedEventArgs e)
        => _dictionaryDrag.EndDrag(e);

    private void PositionOrClampDictionaryPanel()
        => _dictionaryDrag.EnsurePlacedAndClamped();

    private void DictionaryQuery_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _vm?.SearchDictionaryCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _vm is not null)
        {
            _vm.IsDictionaryOpen = false;
            FocusReadingSurface();
            e.Handled = true;
        }
    }

    private void MetadataBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _vm?.CloseMetadataCommand.Execute(null);
    }

    private void CloseTranslationPanel_Click(object? sender, RoutedEventArgs e)
    {
        _translationVm?.Cancel();
        TranslationPanel.IsVisible = false;
    }

    private void TranslationHeader_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Control c && c.FindAncestorOfType<Button>() is not null) return;
        _translationDrag.BeginDrag(sender, e);
    }

    private void TranslationHeader_PointerMoved(object? sender, PointerEventArgs e)
        => _translationDrag.UpdateDrag(e);

    private void TranslationHeader_PointerReleased(object? sender, PointerReleasedEventArgs e)
        => _translationDrag.EndDrag(e);

    private void TranslationResize_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control handle) return;
        string dir = handle.Tag?.ToString() ?? "SE";
        _translationDrag.BeginResize(
            sender,
            e,
            resizeRight: dir.Contains('E', StringComparison.Ordinal),
            resizeBottom: dir.Contains('S', StringComparison.Ordinal),
            minWidth: TranslationPanel.MinWidth,
            minHeight: TranslationPanel.MinHeight);
    }

    private void TranslationResize_PointerMoved(object? sender, PointerEventArgs e)
        => _translationDrag.UpdateResize(e);

    private void TranslationResize_PointerReleased(object? sender, PointerReleasedEventArgs e)
        => _translationDrag.EndResize(e);

    private void PositionOrClampTranslationPanel()
    {
        const double margin = 12;
        double rootW = RootGrid.Bounds.Width > 0 ? RootGrid.Bounds.Width : 900;
        double rootH = RootGrid.Bounds.Height > 0 ? RootGrid.Bounds.Height : 600;

        if (TranslationPanel.Width > rootW - margin * 2)
            TranslationPanel.Width = Math.Max(TranslationPanel.MinWidth, rootW - margin * 2);
        if (TranslationPanel.Height > rootH - margin * 2)
            TranslationPanel.Height = Math.Max(TranslationPanel.MinHeight, rootH - margin * 2);

        _translationDrag.EnsurePlacedAndClamped();
    }
    private void ApplyBarsLayoutMode()
    {
        if (_vm is null) return;
        if (_vm.ShowBars)
        {
            Grid.SetRow(MainReadingGrid, 1);
            Grid.SetRowSpan(MainReadingGrid, 1);
        }
        else
        {
            Grid.SetRow(MainReadingGrid, 0);
            Grid.SetRowSpan(MainReadingGrid, 3);
        }
    }
}
