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
using Microsoft.Extensions.DependencyInjection;

namespace LupasReader.Views;

public partial class EpubReaderView : UserControl
{
    private const double EdgeRevealZonePx = 16.0;
    private static readonly IBrush SearchMatchBrush = new SolidColorBrush(Color.FromArgb(145, 255, 210, 63));
    private static readonly IBrush TtsHighlightBrush = new SolidColorBrush(Color.FromArgb(78, 123, 97, 255));
    private static readonly IBrush TtsHighlightSoftBrush = new SolidColorBrush(Color.FromArgb(26, 123, 97, 255));
    private static readonly IBrush TtsHighlightBorderBrush = new SolidColorBrush(Color.FromArgb(220, 145, 120, 255));

    private EpubReaderViewModel? _vm;
    private bool _isResizingToc;
    private Point _resizeStartPos;
    private double _resizeStartWidth;
    private Point? _paginatedPressPos;
    private bool _hadSelectionOnPress;
    private bool _isDraggingTts;
    private Point _ttsDragStartPointer;
    private Point _ttsDragStartOffset;
    private readonly TranslateTransform _ttsPlayerTransform = new(14, 50);
    private readonly TranslateTransform _ttsSettingsTransform = new(14, 126);
    private bool _isDraggingDictionary;
    private Point _dictionaryDragStartPointer;
    private Point _dictionaryDragStartOffset;
    private bool _dictionaryPositioned;
    private readonly TranslateTransform _dictionaryTransform = new(0, 54);
    private readonly TranslateTransform _selectionToolbarTransform = new(0, 12);
    private Control? _activeSelectionControl;
    private readonly DispatcherTimer _topHideTimer;
    private TranslationWindowViewModel? _translationVm;
    private readonly TranslateTransform _translationTransform = new(0, 54);
    private bool _translationPositioned;
    private bool _isDraggingTranslation;
    private Point _translationDragStartPointer;
    private Point _translationDragStartOffset;
    private bool _isResizingTranslation;
    private string _translationResizeDir = "";
    private Point _translationResizeStartPointer;
    private Size _translationResizeStartSize;
    private readonly TranslateTransform _optionsTransform = new();
    private readonly TranslateTransform _footnoteTransform = new();
    private bool _isDraggingOptions;
    private bool _optionsPositioned;
    private Point _optionsDragStartPointer;
    private Point _optionsDragStartOffset;
    private readonly DispatcherTimer _bottomHideTimer;
    private readonly Dictionary<string, Size?> _imageSizeCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Bitmap> _renderedBitmaps = [];

    private (int ChapterBlockIndex, int StartChar, int EndChar, string SelectedText)? _pendingSelection;
    private EbookHighlightEntry? _editingHighlightNote;
    private int _lastRenderedChapter = -1;
    private int _lastRenderedPage = -1;
    private bool _preserveSelectionOnNextRender;
    private (int BlockIndex, string? TargetText, int StartChar)? _pendingScrollTarget;
    private bool _contentUpdatePending;
    private Control? _activeTtsControl;
    private JustifiedParagraphControl? _activeTtsParagraph;
    private double _lastTtsLineY = double.NaN;

    public EpubReaderView()
    {
        InitializeComponent();
        TtsPlayerPanel.RenderTransform = _ttsPlayerTransform;
        TtsSettingsPanel.RenderTransform = _ttsSettingsTransform;
        DictionaryPanel.RenderTransform = _dictionaryTransform;
        TranslationPanel.RenderTransform = _translationTransform;
        OptionsPanel.RenderTransform = _optionsTransform;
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
        };

        _topHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _topHideTimer.Tick += (_, _) => OnHideTimerTick(isTop: true);

        _bottomHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _bottomHideTimer.Tick += (_, _) => OnHideTimerTick(isTop: false);

        DetachedFromVisualTree += (_, _) =>
        {
            _topHideTimer.Stop();
            _bottomHideTimer.Stop();
            ScrollBlocksPanel.Children.Clear();
            PaginatedBlocksPanel.Children.Clear();
            ClearAndDisposeRenderedBitmaps();
            _translationVm?.Dispose();
            _translationVm = null;
            TranslationPanel.DataContext = null;
        };

        DataContextChanged += (_, _) => AttachVm(DataContext as EpubReaderViewModel);
        ReadingHost.SizeChanged += (_, e) =>
        {
            if (_vm is null) return;
            _preserveSelectionOnNextRender = true;
            _vm.UpdateViewportSize(e.NewSize.Width, e.NewSize.Height);
            if (_vm.IsScrollMode && (_vm.JustifyText || _vm.IsFullPageFirstImage))
                RenderBlocks();
        };

        AddHandler(PointerMovedEvent, OnRootPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerExitedEvent, OnRootPointerExited, RoutingStrategies.Tunnel, handledEventsToo: true);
        ReadingHost.AddHandler(PointerPressedEvent, (_, args) =>
        {
            if (SelectionToolbar.IsPointerOver)
                return;
            if (args.Source is Visual v &&
                (v is SelectableTextBlock || v.FindAncestorOfType<SelectableTextBlock>() is not null ||
                 v is JustifiedParagraphControl || v.FindAncestorOfType<JustifiedParagraphControl>() is not null))
            {
                return;
            }
            if (_vm?.IsFootnotePopupOpen == true && !FootnotePopup.IsPointerOver)
                _vm.CloseFootnotePopup();
            ReadingHost.Focus();
        }, RoutingStrategies.Tunnel);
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
        _imageSizeCache.Clear();
        _pendingScrollTarget = null;
        _contentUpdatePending = false;
        if (_vm is not null)
        {
            _vm.ContentUpdated += OnContentUpdated;
            _vm.TtsSpeechPositionChanged += OnTtsSpeechPositionChanged;
            _vm.ScrollToBlockRequested += OnScrollToBlockRequested;
            _vm.ScrollRestoreRequested += OnScrollRestoreRequested;
            _vm.PropertyChanged += OnVmPropertyChanged;
            _vm.PageHeightMeasurer = blocks => MeasurePageHeight(blocks, _vm);
            _vm.ReadCurrentScrollOffset = () => ChapterScroll.Offset.Y;
            _vm.UpdateViewportSize(ReadingHost.Bounds.Width, ReadingHost.Bounds.Height);
            RenderBlocks();
            UpdateFullscreenBarsOverlay();
            ApplyBarsLayoutMode();
        }
        else
        {
            ScrollBlocksPanel.Children.Clear();
            PaginatedBlocksPanel.Children.Clear();
            ClearAndDisposeRenderedBitmaps();
        }
    }

    private void ClearAndDisposeRenderedBitmaps()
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
        else if (root is Decorator { Child: Control dChild })
        {
            DisposeParagraphLayouts(dChild);
        }
        else if (root is ContentControl { Content: Control ccChild })
        {
            DisposeParagraphLayouts(ccChild);
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null) return;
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
        ClearAndDisposeRenderedBitmaps();
        _activeTtsControl = null;
        _activeTtsParagraph = null;
        _lastTtsLineY = double.NaN;

        SelectionToolbar.IsVisible = false;
        _pendingSelection = null;

        PopulateBlocksPanel(targetPanel, _vm.VisibleBlocks, _vm, forMeasurement: false);

        if (_activeTtsControl is not null)
        {
            _activeTtsParagraph = _activeTtsControl as JustifiedParagraphControl
                ?? _activeTtsControl.GetVisualDescendants().OfType<JustifiedParagraphControl>().FirstOrDefault()
                ?? FindChildJustifiedParagraph(_activeTtsControl);
            ApplyTtsProgressToActiveControl();
        }

        foreach (var jpc in targetPanel.GetVisualDescendants().OfType<JustifiedParagraphControl>())
        {
            var current = jpc;
            current.SelectionStarted += () =>
            {
                SelectionToolbar.IsVisible = false;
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
            current.ContextMenu = CreateTextContextMenu();
            current.LinkClicked += (href, isFootnoteRef, localPt) => HandleLinkClicked(current, href, isFootnoteRef, localPt);
            current.SelectionCompleted += () =>
            {
                if (current.HasSelection && current.Tag is int chBlkIdx)
                {
                    _pendingSelection = (chBlkIdx, current.SelectionStart, current.SelectionEnd, current.SelectedText);
                    ShowSelectionToolbarNear(current);
                }
                else
                {
                    SelectionToolbar.IsVisible = false;
                    _pendingSelection = null;
                }
            };
        }

        foreach (var stb in targetPanel.GetVisualDescendants().OfType<SelectableTextBlock>())
        {
            var current = stb;
            current.ContextMenu = CreateTextContextMenu();
            current.PointerReleased += (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(current.SelectedText))
                {
                    int chBlkIdx = current.Tag is int idx ? idx : -1;
                    if (chBlkIdx < 0 && _vm is not null)
                    {
                        foreach (var vb in _vm.VisibleBlocks)
                        {
                            if (EpubReaderViewModel.ExtractPlainText(vb).Contains(current.SelectedText.Trim(), StringComparison.Ordinal))
                            {
                                chBlkIdx = _vm.GetChapterBlockIndex(vb);
                                break;
                            }
                        }
                    }
                    int s = Math.Min(current.SelectionStart, current.SelectionEnd);
                    int end = Math.Max(current.SelectionStart, current.SelectionEnd);
                    _pendingSelection = (chBlkIdx, s, end, current.SelectedText);
                    ShowSelectionToolbarNear(current);
                }
                else if (SelectionToolbar.IsVisible)
                {
                    SelectionToolbar.IsVisible = false;
                    _pendingSelection = null;
                }
            };
        }

        if (shouldRestoreSelection && savedSelection is { } sel)
        {
            bool restored = false;
            foreach (var jpc in targetPanel.GetVisualDescendants().OfType<JustifiedParagraphControl>())
            {
                if (jpc.Tag is int idx && idx == sel.ChapterBlockIndex)
                {
                    jpc.SetSelection(sel.StartChar, sel.EndChar);
                    if (jpc.HasSelection)
                    {
                        _pendingSelection = (idx, jpc.SelectionStart, jpc.SelectionEnd, jpc.SelectedText);
                        ShowSelectionToolbarNear(jpc);
                        restored = true;
                    }
                    break;
                }
            }

            if (!restored)
            {
                foreach (var stb in targetPanel.GetVisualDescendants().OfType<SelectableTextBlock>())
                {
                    if (stb.Tag is int idx && idx == sel.ChapterBlockIndex)
                    {
                        int len = stb.Text?.Length ?? int.MaxValue;
                        int s = Math.Clamp(sel.StartChar, 0, len);
                        int e = Math.Clamp(sel.EndChar, 0, len);
                        if (e > s)
                        {
                            stb.SelectionStart = s;
                            stb.SelectionEnd = e;
                            _pendingSelection = (idx, s, e, sel.SelectedText);
                            ShowSelectionToolbarNear(stb);
                            if (!_vm.IsSearchOpen)
                                Dispatcher.UIThread.Post(() => stb.Focus(), DispatcherPriority.Input);
                        }
                        break;
                    }
                }
            }
        }
    }

    public void FocusReadingSurface()
    {
        if (!IsEffectivelyVisible) return;
        RestoreSelectionFocusOrReadingHost();
    }

    private void RestoreSelectionFocusOrReadingHost()
    {
        if (_vm is null) return;
        var targetPanel = _vm.IsPaginatedMode ? PaginatedBlocksPanel : ScrollBlocksPanel;
        foreach (var stb in targetPanel.GetVisualDescendants().OfType<SelectableTextBlock>())
        {
            if (!string.IsNullOrEmpty(stb.SelectedText))
            {
                stb.Focus();
                return;
            }
        }
        if (ReadingHost.IsEffectivelyVisible)
            ReadingHost.Focus();
        else if (IsEffectivelyVisible)
            Focus();
    }

    private string GetSelectedText()
    {
        if (_vm is null) return string.Empty;
        var targetPanel = _vm.IsPaginatedMode ? PaginatedBlocksPanel : ScrollBlocksPanel;

        var selectedParts = new List<string>();
        foreach (var ctrl in targetPanel.GetVisualDescendants())
        {
            if (ctrl is JustifiedParagraphControl jpc && jpc.HasSelection)
                selectedParts.Add(jpc.SelectedText);
            else if (ctrl is SelectableTextBlock stb && !string.IsNullOrEmpty(stb.SelectedText))
                selectedParts.Add(stb.SelectedText);
        }

        return selectedParts.Count == 0
            ? string.Empty
            : string.Join(Environment.NewLine + Environment.NewLine, selectedParts);
    }

    public async Task<bool> TryCopySelectedTextAsync()
    {
        string text = GetSelectedText();
        if (string.IsNullOrEmpty(text)) return false;

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return false;

        await clipboard.SetTextAsync(text);
        return true;
    }

    private ContextMenu CreateTextContextMenu()
    {
        var copyItem = new MenuItem
        {
            Header = _vm?.Loc["epub.copySelection"] ?? "Copy"
        };
        copyItem.Click += async (_, _) =>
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

        var dictItem = new MenuItem { Header = _vm?.Loc["epub.dictionary"] ?? "Dictionary" };
        dictItem.Click += (_, _) =>
        {
            var sel = GetSelectedText();
            HideSelectionToolbar();
            if (!string.IsNullOrWhiteSpace(sel))
                _vm?.LookupWord(sel);
        };

        var googleItem = new MenuItem { Header = _vm?.Loc["epub.translateGoogle"] ?? "Google Translate" };
        googleItem.Click += (_, _) => OpenTranslationInBrowser("google");

        var deeplItem = new MenuItem { Header = _vm?.Loc["epub.translateDeepL"] ?? "DeepL" };
        deeplItem.Click += (_, _) => OpenTranslationInBrowser("deepl");

        var bingItem = new MenuItem { Header = _vm?.Loc["epub.translateBing"] ?? "Bing Translator" };
        bingItem.Click += (_, _) => OpenTranslationInBrowser("bing");

        var translateItem = new MenuItem
        {
            Header = _vm?.Loc["epub.translateSelection"] ?? "Translate",
            Items = { googleItem, deeplItem, bingItem }
        };

        var menu = new ContextMenu
        {
            Items = { copyItem, dictItem, new Separator(), translateItem }
        };
        menu.Opening += (_, _) =>
        {
            bool hasSelection = !string.IsNullOrWhiteSpace(GetSelectedText());
            copyItem.IsEnabled = hasSelection;
            dictItem.IsEnabled = hasSelection;
            translateItem.IsEnabled = hasSelection;

            translateItem.Items.Clear();
            var inventory = TranslationModelDiscovery.DiscoverModels();
            if (inventory.HasAnyModel)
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
                    translateItem.Items.Add(item);
                }

                foreach (var bridge in inventory.BridgePairs)
                {
                    string targetId = $"bridge:{bridge.SourceLang}-{bridge.TargetLang}";
                    var item = new MenuItem
                    {
                        Header = $"{bridge.SourceLang.ToUpperInvariant()} → {bridge.TargetLang.ToUpperInvariant()} ({bridgeSuffix})"
                    };
                    item.Click += (_, _) => OpenLocalTranslationWindow(inventory, targetId);
                    translateItem.Items.Add(item);
                }

                if (inventory.HasNllb)
                {
                    var nllbItem = new MenuItem
                    {
                        Header = _vm?.Loc["epub.translateNllb"] ?? "NLLB-200 (Multilingüe)..."
                    };
                    nllbItem.Click += (_, _) => OpenLocalTranslationWindow(inventory, "nllb-200");
                    translateItem.Items.Add(nllbItem);
                }

                translateItem.Items.Add(new Separator());
            }

            translateItem.Items.Add(googleItem);
            translateItem.Items.Add(deeplItem);
            translateItem.Items.Add(bingItem);
        };
        return menu;
    }

    private void OpenLocalTranslationWindow(TranslationModelInventory inventory, string targetId)
    {
        string text = GetSelectedText();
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
        HideSelectionToolbar();
        if (string.IsNullOrWhiteSpace(text)) return;

        string targetLang = _vm?.Loc.CurrentLanguage ?? "es";
        string url = BuildTranslationUrl(provider, text, targetLang);
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Ignore shell open failures on restricted environments.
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

        bool needsIndividualBlocks = vm.JustifyText ||
                                     vm.EffectiveFirstLineIndent > 0.01 ||
                                     Math.Abs(vm.EffectiveParagraphSpacing - 6) > 0.1 ||
                                     vm.EffectiveRespectPublisherCss ||
                                     blocks.Any(HasLinksOrSuperscripts);

        EpubBlockKind? prevBlockKind = null;
        foreach (var block in blocks)
        {
            var prevKind = prevBlockKind;
            prevBlockKind = block.Kind;
            int visibleIdx = -1;
            if (!forMeasurement)
            {
                for (int vi = 0; vi < vm.VisibleBlocks.Count; vi++)
                {
                    if (ReferenceEquals(vm.VisibleBlocks[vi], block)) { visibleIdx = vi; break; }
                }
            }

            if (forMeasurement)
            {
                if (needsIndividualBlocks || block.Kind is EpubBlockKind.Image or EpubBlockKind.Quote or EpubBlockKind.Divider or EpubBlockKind.Table)
                {
                    FlushTextGroup();
                    Control? ctrl = block.Kind == EpubBlockKind.Image
                        ? (TryGetImageSize(vm, block.ImagePath, out var imgSize)
                            ? new Border { Height = ComputeInlineImageHeight(imgSize, vm), Margin = new Thickness(0, 8) }
                            : null)
                        : BuildBlockControl(block, vm, -1, false, prevKind);
                    if (ctrl is not null)
                        panel.Children.Add(ctrl);
                }
                else
                {
                    textRunGroup.Add(block);
                }
                continue;
            }

            bool isCurrentTtsBlock = vm.TtsActiveBlock is not null && ReferenceEquals(block, vm.TtsActiveBlock);
            bool isTtsActive = vm.TtsHighlightParagraph && isCurrentTtsBlock;
            int chapterBlockIndex = vm.GetChapterBlockIndex(block);

            bool hasChapterHighlights = vm.Highlights.Any(h => h.ChapterIndex == vm.CurrentChapterIndex);
            if (needsIndividualBlocks ||
                !string.IsNullOrWhiteSpace(vm.SearchQuery) ||
                isCurrentTtsBlock ||
                hasChapterHighlights ||
                block.Kind is EpubBlockKind.Image or EpubBlockKind.Quote or EpubBlockKind.Divider or EpubBlockKind.Table)
            {
                FlushTextGroup();
                Control? ctrl = BuildBlockControl(block, vm, chapterBlockIndex, isTtsActive, prevKind);
                if (ctrl is not null)
                {
                    if (isCurrentTtsBlock)
                        _activeTtsControl = ctrl;
                    panel.Children.Add(ctrl);
                }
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
        try
        {
            PopulateBlocksPanel(panel, blocks, vm, forMeasurement: true);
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
            FontWeight = vm.BaseTextWeight,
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
                EpubBlockKind.Heading3 => vm.Heading3Weight,
                _ => vm.BaseTextWeight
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
                return BuildTableControl(block, vm, chapterBlockIndex);

            case EpubBlockKind.Image:
                if (string.IsNullOrEmpty(block.ImagePath)) return null;
                var bytes = vm.Book.ReadResourceBytes(block.ImagePath);
                if (bytes is null || bytes.Length == 0) return null;
                try
                {
                    using var ms = new MemoryStream(bytes);
                    var bmp = new Bitmap(ms);
                    _renderedBitmaps.Add(bmp);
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
                var tb = CreateTextBlock(block, vm, vm.FontSize, vm.BaseTextWeight, new Thickness(18, 2, 0, 2), prefix: "• ", chapterBlockIndex: chapterBlockIndex, prevBlockKind: prevBlockKind);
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

    private sealed class TableCellTextBlock : SelectableTextBlock
    {
        protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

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

        protected override Size ArrangeOverride(Size finalSize)
        {
            // Pass PositiveInfinity height so Avalonia's TextLayout never drops the last line
            // when Border/Grid DPI layout-rounding or IEEE-754 subtraction produces
            // finalSize.Height slightly below N * LineHeight (e.g. 51.99999999999999 < 52).
            base.ArrangeOverride(new Size(finalSize.Width, double.PositiveInfinity));
            return finalSize;
        }
    }

    private static Control? BuildTableControl(EpubContentBlock block, EpubReaderViewModel vm, int chapterBlockIndex)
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
                var cellHighlights = CollectTextHighlights(cellText, vm, chapterBlockIndex);
                var tb = BuildSingleSelectableText(
                    cell.Inlines,
                    vm,
                    cellFontSize,
                    baseWeight,
                    new Thickness(0),
                    align,
                    double.NaN,
                    highlights: cellHighlights,
                    target: new TableCellTextBlock());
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
                    cellTbs[r, c].Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    if (cellTbs[r, c].DesiredSize.Width > maxW)
                        maxW = cellTbs[r, c].DesiredSize.Width;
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
        string fullText = (prefix ?? "") + EpubReaderViewModel.ExtractPlainText(block);
        return CollectTextHighlights(fullText, vm, chapterBlockIndex);
    }

    private static List<(int Start, int End, IBrush Brush)> CollectTextHighlights(
        string fullText,
        EpubReaderViewModel vm,
        int chapterBlockIndex)
    {
        var list = new List<(int Start, int End, IBrush Brush)>();
        if (string.IsNullOrEmpty(fullText)) return list;

        if (vm.ShowHighlights)
        {
            foreach (var h in vm.Highlights)
            {
                if (h.ChapterIndex != vm.CurrentChapterIndex)
                    continue;
                if (!Color.TryParse(h.ColorHex, out var col))
                    continue;

                var brush = new SolidColorBrush(Color.FromArgb(110, col.R, col.G, col.B));
                bool matched = false;

                if (chapterBlockIndex >= 0 && h.BlockIndex == chapterBlockIndex &&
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
                    (h.BlockIndex == chapterBlockIndex || h.BlockIndex < 0))
                {
                    int idx = fullText.IndexOf(h.SelectedText, StringComparison.Ordinal);
                    if (idx >= 0)
                        list.Add((idx, idx + h.SelectedText.Length, brush));
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(vm.SearchQuery))
        {
            var cmp = vm.SearchCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            int pos = 0;
            while ((pos = fullText.IndexOf(vm.SearchQuery, pos, cmp)) >= 0)
            {
                list.Add((pos, pos + vm.SearchQuery.Length, SearchMatchBrush));
                pos += Math.Max(1, vm.SearchQuery.Length);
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
        var tb = target ?? new SelectableTextBlock();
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
        if (span.Code) run.FontFamily = new FontFamily("Cascadia Code, Consolas, Courier New, monospace");
        if (background is not null) run.Background = background;
        return run;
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

        if (end.X < ReadingHost.Bounds.Width * 0.35)
            _vm.PrevStep();
        else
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

        if (_vm.IsFootnotePopupOpen && props.IsLeftButtonPressed)
        {
            if (e.Source is Visual v && (ReferenceEquals(v, FootnotePopup) || v.FindAncestorOfType<Border>()?.Name == "FootnotePopup" || IsVisualInside(v, FootnotePopup)))
                return;
            // Allow clicking a link (which re-opens the popup for the new note)
            if (e.Source is Visual lv && (lv is JustifiedParagraphControl || lv.FindAncestorOfType<JustifiedParagraphControl>() is not null))
                return;
            _vm.CloseFootnotePopup();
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
            catch { }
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
        const double margin = 12;
        double rootW = RootGrid.Bounds.Width > 0 ? RootGrid.Bounds.Width : 900;
        double rootH = RootGrid.Bounds.Height > 0 ? RootGrid.Bounds.Height : 650;
        double panelW = OptionsPanel.Bounds.Width > 0 ? OptionsPanel.Bounds.Width : 520;
        double maxH = Math.Max(260, rootH - 64);
        OptionsPanel.MaxHeight = maxH;
        double panelH = OptionsPanel.Bounds.Height > 0 ? Math.Min(OptionsPanel.Bounds.Height, maxH) : Math.Min(640, maxH);

        if (!_optionsPositioned)
        {
            _optionsTransform.X = Math.Max(margin, rootW - panelW - 14);
            _optionsTransform.Y = 50;
            _optionsPositioned = true;
        }

        _optionsTransform.X = Math.Clamp(_optionsTransform.X, margin, Math.Max(margin, rootW - panelW - margin));
        _optionsTransform.Y = Math.Clamp(_optionsTransform.Y, margin, Math.Max(margin, rootH - panelH - margin));
    }

    private void OptionsHeader_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.Source is Control c && c.FindAncestorOfType<Button>() is not null) return;
        _isDraggingOptions = true;
        _optionsPositioned = true;
        _optionsDragStartPointer = e.GetPosition(RootGrid);
        _optionsDragStartOffset = new Point(_optionsTransform.X, _optionsTransform.Y);
        e.Pointer.Capture(sender as IInputElement);
        e.Handled = true;
    }

    private void OptionsHeader_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDraggingOptions) return;
        var pos = e.GetPosition(RootGrid);
        double rootW = RootGrid.Bounds.Width > 0 ? RootGrid.Bounds.Width : 900;
        double rootH = RootGrid.Bounds.Height > 0 ? RootGrid.Bounds.Height : 650;
        double panelW = OptionsPanel.Bounds.Width > 0 ? OptionsPanel.Bounds.Width : 520;
        double panelH = OptionsPanel.Bounds.Height > 0 ? OptionsPanel.Bounds.Height : 500;
        const double margin = 12;

        _optionsTransform.X = Math.Clamp(_optionsDragStartOffset.X + (pos.X - _optionsDragStartPointer.X), margin, Math.Max(margin, rootW - panelW - margin));
        _optionsTransform.Y = Math.Clamp(_optionsDragStartOffset.Y + (pos.Y - _optionsDragStartPointer.Y), margin, Math.Max(margin, rootH - panelH - margin));
    }

    private void OptionsHeader_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDraggingOptions) return;
        _isDraggingOptions = false;
        e.Pointer.Capture(null);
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
                _vm.FindPrev();
            else
                _vm.FindNext();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (TranslationPanel.IsVisible)
            {
                _translationVm?.Cancel();
                TranslationPanel.IsVisible = false;
            }
            else
            {
                _vm.CloseSearch();
            }
            e.Handled = true;
        }
    }

    private void HighlightColor_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || _pendingSelection is not { } sel) return;
        string hex = (sender as Button)?.Tag as string ?? "#FFE066";
        _vm.AddHighlight(sel.ChapterBlockIndex, sel.StartChar, sel.EndChar, hex, sel.SelectedText);
        ReadingHost.Focus();
        SelectionToolbar.IsVisible = false;
        _pendingSelection = null;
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
        SelectionToolbar.IsVisible = false;
        NoteModalOverlay.IsVisible = true;
        Dispatcher.UIThread.Post(() => NoteInputBox.Focus(), DispatcherPriority.Input);
    }

    private async void SelectionCopy_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            await TryCopySelectedTextAsync();
        }
        catch (Exception ex)
        {
            _vm?.Log?.Warn("EPUB", $"Error copiando selección: {ex.Message}");
        }
        RestoreSelectionFocusOrReadingHost();
        SelectionToolbar.IsVisible = false;
        _pendingSelection = null;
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
            _vm.AddHighlight(sel.ChapterBlockIndex, sel.StartChar, sel.EndChar, "#FFE066", sel.SelectedText, note);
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
                startChar = jpc.SelectionStart;
                return visibleBlockIndex >= 0;
            }
            if (ctrl is SelectableTextBlock stb && !string.IsNullOrEmpty(stb.SelectedText) && stb.Tag is int chIdx2)
            {
                visibleBlockIndex = FindVisibleIndexByChapterBlock(chIdx2);
                startChar = Math.Min(stb.SelectionStart, stb.SelectionEnd);
                return visibleBlockIndex >= 0;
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
    {
        if (!e.GetCurrentPoint(RootGrid).Properties.IsLeftButtonPressed) return;
        _isDraggingTts = true;
        _ttsDragStartPointer = e.GetPosition(RootGrid);
        _ttsDragStartOffset = new Point(_ttsPlayerTransform.X, _ttsPlayerTransform.Y);
        e.Pointer.Capture(sender as IInputElement);
        e.Handled = true;
    }

    private void TtsHeader_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDraggingTts) return;
        var pos = e.GetPosition(RootGrid);
        var dx = pos.X - _ttsDragStartPointer.X;
        var dy = pos.Y - _ttsDragStartPointer.Y;
        SetClampedTtsPosition(_ttsDragStartOffset.X + dx, _ttsDragStartOffset.Y + dy);
    }

    private void TtsHeader_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDraggingTts) return;
        _isDraggingTts = false;
        e.Pointer.Capture(null);
    }

    private void ClampTtsPlayerPosition() => SetClampedTtsPosition(_ttsPlayerTransform.X, _ttsPlayerTransform.Y);

    private void SetClampedTtsPosition(double x, double y)
    {
        const double margin = 12;
        double rootW = RootGrid.Bounds.Width > 0 ? RootGrid.Bounds.Width : 900;
        double rootH = RootGrid.Bounds.Height > 0 ? RootGrid.Bounds.Height : 600;
        double panelW = TtsPlayerPanel.Bounds.Width > 0 ? TtsPlayerPanel.Bounds.Width : 210;
        double panelH = TtsPlayerPanel.Bounds.Height > 0 ? TtsPlayerPanel.Bounds.Height : 72;

        _ttsPlayerTransform.X = Math.Clamp(x, margin, Math.Max(margin, rootW - panelW - margin));
        _ttsPlayerTransform.Y = Math.Clamp(y, margin, Math.Max(margin, rootH - panelH - margin));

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

        double targetX = Math.Clamp(_ttsPlayerTransform.X, margin, Math.Max(margin, rootW - cfgW - margin));
        double belowY = _ttsPlayerTransform.Y + playerH + gap;
        double targetY;

        if (belowY + cfgH + margin <= rootH)
        {
            targetY = belowY;
        }
        else
        {
            double aboveY = _ttsPlayerTransform.Y - cfgH - gap;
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
    {
        if (!e.GetCurrentPoint(RootGrid).Properties.IsLeftButtonPressed) return;
        _isDraggingDictionary = true;
        _dictionaryPositioned = true;
        _dictionaryDragStartPointer = e.GetPosition(RootGrid);
        _dictionaryDragStartOffset = new Point(_dictionaryTransform.X, _dictionaryTransform.Y);
        e.Pointer.Capture(sender as IInputElement);
        e.Handled = true;
    }

    private void DictionaryHeader_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDraggingDictionary) return;
        var pos = e.GetPosition(RootGrid);
        var dx = pos.X - _dictionaryDragStartPointer.X;
        var dy = pos.Y - _dictionaryDragStartPointer.Y;
        SetClampedDictionaryPosition(_dictionaryDragStartOffset.X + dx, _dictionaryDragStartOffset.Y + dy);
    }

    private void DictionaryHeader_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDraggingDictionary) return;
        _isDraggingDictionary = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void PositionOrClampDictionaryPanel()
    {
        if (!_dictionaryPositioned)
        {
            double rootW = RootGrid.Bounds.Width > 0 ? RootGrid.Bounds.Width : 900;
            double panelW = DictionaryPanel.Bounds.Width > 0 ? DictionaryPanel.Bounds.Width : 450;
            SetClampedDictionaryPosition(rootW - panelW - 16, 54);
            _dictionaryPositioned = true;
            return;
        }
        SetClampedDictionaryPosition(_dictionaryTransform.X, _dictionaryTransform.Y);
    }

    private void SetClampedDictionaryPosition(double x, double y)
    {
        const double margin = 12;
        double rootW = RootGrid.Bounds.Width > 0 ? RootGrid.Bounds.Width : 900;
        double rootH = RootGrid.Bounds.Height > 0 ? RootGrid.Bounds.Height : 600;
        double panelW = DictionaryPanel.Bounds.Width > 0 ? DictionaryPanel.Bounds.Width : 450;
        double panelH = DictionaryPanel.Bounds.Height > 0 ? DictionaryPanel.Bounds.Height : 220;

        _dictionaryTransform.X = Math.Clamp(x, margin, Math.Max(margin, rootW - panelW - margin));
        _dictionaryTransform.Y = Math.Clamp(y, margin, Math.Max(margin, rootH - panelH - margin));
    }

    private void DictionaryQuery_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _vm?.SearchDictionaryCommand.Execute(null);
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
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.Source is Control c && c.FindAncestorOfType<Button>() is not null) return;
        _isDraggingTranslation = true;
        _translationPositioned = true;
        _translationDragStartPointer = e.GetPosition(RootGrid);
        _translationDragStartOffset = new Point(_translationTransform.X, _translationTransform.Y);
        e.Pointer.Capture(sender as IInputElement);
        e.Handled = true;
    }

    private void TranslationHeader_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDraggingTranslation) return;
        var pos = e.GetPosition(RootGrid);
        var dx = pos.X - _translationDragStartPointer.X;
        var dy = pos.Y - _translationDragStartPointer.Y;
        SetClampedTranslationPosition(_translationDragStartOffset.X + dx, _translationDragStartOffset.Y + dy);
    }

    private void TranslationHeader_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDraggingTranslation) return;
        _isDraggingTranslation = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void TranslationResize_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (sender is not Control handle) return;
        _isResizingTranslation = true;
        _translationPositioned = true;
        _translationResizeDir = handle.Tag?.ToString() ?? "SE";
        _translationResizeStartPointer = e.GetPosition(RootGrid);
        double curW = double.IsNaN(TranslationPanel.Width) ? TranslationPanel.Bounds.Width : TranslationPanel.Width;
        double curH = double.IsNaN(TranslationPanel.Height) ? TranslationPanel.Bounds.Height : TranslationPanel.Height;
        _translationResizeStartSize = new Size(curW, curH);
        e.Pointer.Capture(handle);
        e.Handled = true;
    }

    private void TranslationResize_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isResizingTranslation) return;
        const double margin = 12;
        var pos = e.GetPosition(RootGrid);
        double dx = pos.X - _translationResizeStartPointer.X;
        double dy = pos.Y - _translationResizeStartPointer.Y;

        double rootW = RootGrid.Bounds.Width > 0 ? RootGrid.Bounds.Width : 900;
        double rootH = RootGrid.Bounds.Height > 0 ? RootGrid.Bounds.Height : 600;
        double maxW = Math.Max(TranslationPanel.MinWidth, rootW - _translationTransform.X - margin);
        double maxH = Math.Max(TranslationPanel.MinHeight, rootH - _translationTransform.Y - margin);

        if (_translationResizeDir.Contains('E', StringComparison.Ordinal))
            TranslationPanel.Width = Math.Clamp(_translationResizeStartSize.Width + dx, TranslationPanel.MinWidth, maxW);

        if (_translationResizeDir.Contains('S', StringComparison.Ordinal))
            TranslationPanel.Height = Math.Clamp(_translationResizeStartSize.Height + dy, TranslationPanel.MinHeight, maxH);
    }

    private void TranslationResize_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isResizingTranslation) return;
        _isResizingTranslation = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void PositionOrClampTranslationPanel()
    {
        const double margin = 12;
        double rootW = RootGrid.Bounds.Width > 0 ? RootGrid.Bounds.Width : 900;
        double rootH = RootGrid.Bounds.Height > 0 ? RootGrid.Bounds.Height : 600;

        if (TranslationPanel.Width > rootW - margin * 2)
            TranslationPanel.Width = Math.Max(TranslationPanel.MinWidth, rootW - margin * 2);
        if (TranslationPanel.Height > rootH - margin * 2)
            TranslationPanel.Height = Math.Max(TranslationPanel.MinHeight, rootH - margin * 2);

        if (!_translationPositioned)
        {
            double panelW = TranslationPanel.Bounds.Width > 0 ? TranslationPanel.Bounds.Width : TranslationPanel.Width;
            double panelH = TranslationPanel.Bounds.Height > 0 ? TranslationPanel.Bounds.Height : TranslationPanel.Height;
            SetClampedTranslationPosition((rootW - panelW) / 2.0, Math.Max(54, (rootH - panelH) / 2.0));
            _translationPositioned = true;
            return;
        }

        SetClampedTranslationPosition(_translationTransform.X, _translationTransform.Y);
    }

    private void SetClampedTranslationPosition(double x, double y)
    {
        const double margin = 12;
        double rootW = RootGrid.Bounds.Width > 0 ? RootGrid.Bounds.Width : 900;
        double rootH = RootGrid.Bounds.Height > 0 ? RootGrid.Bounds.Height : 600;
        double panelW = TranslationPanel.Bounds.Width > 0 ? TranslationPanel.Bounds.Width : TranslationPanel.Width;
        double panelH = TranslationPanel.Bounds.Height > 0 ? TranslationPanel.Bounds.Height : TranslationPanel.Height;

        _translationTransform.X = Math.Clamp(x, margin, Math.Max(margin, rootW - panelW - margin));
        _translationTransform.Y = Math.Clamp(y, margin, Math.Max(margin, rootH - panelH - margin));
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
