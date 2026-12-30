using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Sources;
using LupasReader.ViewModels;

namespace LupasReader.Views;

public partial class LibraryView : UserControl
{
    private const double DragStartThreshold = 7.0;
    private const double AutoScrollEdgePx = 44.0;
    private const double AutoScrollStepPx = 14.0;

    private LibraryViewModel? _attachedLibraryVm;
    private int _bringIntoViewSeq;

    // Estado de drag & drop interno
    private bool _isPointerTracking;
    private bool _isDragging;
    private Point _dragStartPoint;
    private Point _lastDragPoint;
    private ViewModelBase? _pressedItem;
    private bool _deferSingleSelectionOnRelease;
    private List<string> _dragFilePaths = [];
    private List<long> _dragCollectionIds = [];
    private List<LibraryCardViewModel> _draggedCards = [];
    private List<LibraryCollectionCardViewModel> _draggedCollections = [];
    private LibraryCollectionCardViewModel? _hoveredCollectionTarget;
    private Button? _hoveredBreadcrumbTarget;
    private long? _currentDropTargetId;
    private bool _hasValidDropTarget;
    private DispatcherTimer? _autoScrollTimer;
    private double _autoScrollDeltaY;
    private LibraryViewModel.LibraryDropValidator? _dropValidator; // UI-04

    public LibraryView()
    {
        InitializeComponent();
        AddHandler(PointerWheelChangedEvent, OnLibraryPointerWheelChanged, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnLibraryMouseBackPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        PointerMoved += OnLibraryPointerMoved;
        PointerReleased += OnLibraryPointerReleased;
        PointerCaptureLost += OnLibraryPointerCaptureLost;
        AttachedToVisualTree += (_, _) =>
        {
            _isAttached = true;
            AttachLibraryEvents();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _isAttached = false;
            CancelDrag();
            DetachLibraryEvents();
        };
        DataContextChanged += (_, _) => AttachLibraryEvents();
    }

    private bool _isAttached;

    private void OnLibraryMouseBackPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || !vm.Library.IsInsideCollection) return;
        if (e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.XButton1Pressed)
        {
            vm.Library.GoUp();
            e.Handled = true;
        }
    }

    private void OnLibraryRefreshed() => CancelDrag();

    private void DetachLibraryEvents()
    {
        if (_attachedLibraryVm is not null)
        {
            _attachedLibraryVm.PickCollectionCoverFileRequested -= OnPickCollectionCoverFileRequested;
            _attachedLibraryVm.PropertyChanged -= OnLibraryVmPropertyChanged;
            _attachedLibraryVm.LibraryRefreshed -= OnLibraryRefreshed;
            LibraryScroll.SizeChanged -= OnLibraryScrollSizeChanged;
            _attachedLibraryVm = null;
        }
    }

    private void AttachLibraryEvents()
    {
        DetachLibraryEvents();
        if (!_isAttached) return;

        if (DataContext is MainWindowViewModel vm)
        {
            _attachedLibraryVm = vm.Library;
            _attachedLibraryVm.PickCollectionCoverFileRequested += OnPickCollectionCoverFileRequested;
            _attachedLibraryVm.PropertyChanged += OnLibraryVmPropertyChanged;
            _attachedLibraryVm.LibraryRefreshed += OnLibraryRefreshed;
            LibraryScroll.SizeChanged += OnLibraryScrollSizeChanged;
            vm.Library.ColumnsPerRow = EstimateColumnsPerRow();
        }
    }

    private void OnLibraryScrollSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            vm.Library.ColumnsPerRow = EstimateColumnsPerRow();
    }

    private void OnLibraryVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_attachedLibraryVm is null) return;
        if (e.PropertyName == nameof(LibraryViewModel.CurrentCollectionId))
        {
            LibraryScroll.Offset = new Vector(0, 0);
            return;
        }
        // El zoom cambia el ancho de tarjeta: recalcular columnas y trocear filas.
        if (e.PropertyName == nameof(LibraryViewModel.CardWidth))
        {
            if (DataContext is MainWindowViewModel vm)
                vm.Library.ColumnsPerRow = EstimateColumnsPerRow();
            return;
        }
        if (e.PropertyName == nameof(LibraryViewModel.IsCollectionNameDialogOpen))
        {
            if (_attachedLibraryVm.IsCollectionNameDialogOpen)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    CollectionNameTextBox.Focus();
                    CollectionNameTextBox.SelectAll();
                }, DispatcherPriority.Input);
            }
            else
            {
                Dispatcher.UIThread.Post(() => { if (IsEffectivelyVisible) Focus(); }, DispatcherPriority.Input);
            }
        }
        else if (e.PropertyName == nameof(LibraryViewModel.IsTagsDialogOpen))
        {
            if (_attachedLibraryVm.IsTagsDialogOpen)
                Dispatcher.UIThread.Post(() => NewTagTextBox.Focus(), DispatcherPriority.Input);
            else
                Dispatcher.UIThread.Post(() => { if (IsEffectivelyVisible) Focus(); }, DispatcherPriority.Input);
        }
        else if ((e.PropertyName == nameof(LibraryViewModel.IsDeleteCollectionDialogOpen) && !_attachedLibraryVm.IsDeleteCollectionDialogOpen) ||
                 (e.PropertyName == nameof(LibraryViewModel.IsDeleteWithItemsDialogOpen) && !_attachedLibraryVm.IsDeleteWithItemsDialogOpen) ||
                 (e.PropertyName == nameof(LibraryViewModel.IsDeleteWithItemsFinalDialogOpen) && !_attachedLibraryVm.IsDeleteWithItemsFinalDialogOpen) ||
                 (e.PropertyName == nameof(LibraryViewModel.IsCoverPickerOpen) && !_attachedLibraryVm.IsCoverPickerOpen) ||
                 (e.PropertyName == nameof(LibraryViewModel.IsMetadataOpen) && !_attachedLibraryVm.IsMetadataOpen))
        {
            Dispatcher.UIThread.Post(() => { if (IsEffectivelyVisible) Focus(); }, DispatcherPriority.Input);
        }
    }

    private async void OnPickCollectionCoverFileRequested(long collectionId)
    {
        var libVm = _attachedLibraryVm;
        var mainVm = DataContext as MainWindowViewModel;
        if (libVm is null) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;

        string reportedPath = "";
        try
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType(libVm.Loc["dialog.filterImages"])
                    {
                        Patterns = ["*.jpg", "*.jpeg", "*.png", "*.webp", "*.bmp", "*.gif"]
                    }
                ]
            });

            var file = files.FirstOrDefault();
            if (file is null) return;
            string? localPath = file.TryGetLocalPath();
            reportedPath = localPath ?? file.Name ?? "";
            if (string.IsNullOrWhiteSpace(localPath) || !File.Exists(localPath))
            {
                ReportCoverImportFailure(mainVm, reportedPath, null);
                return;
            }

            byte[]? jpeg = await Task.Run(() =>
            {
                // SEC-02: tope de tamaño de archivo antes de leerlo a RAM.
                var fileInfo = new FileInfo(localPath);
                if (fileInfo.Length == 0 || fileInfo.Length > ComicSourceHelpers.MaxCoverImportBytes)
                    throw new InvalidDataException($"Portada demasiado grande ({fileInfo.Length} bytes). Máximo permitido: {ComicSourceHelpers.MaxCoverImportBytes / (1024 * 1024)} MB.");

                byte[] raw = File.ReadAllBytes(localPath);
                using var bmp = ComicSourceHelpers.DecodeBitmap(raw);
                if (bmp is null) return null;
                var imgProc = new ImageProcessingService();
                return imgProc.CreateCoverJpeg(bmp, maxW: 540, maxH: 720, quality: 88);
            });

            if (jpeg is null || jpeg.Length == 0)
            {
                ReportCoverImportFailure(mainVm, localPath, null);
                return;
            }

            libVm.SetCollectionCoverFromBytes(collectionId, jpeg);
        }
        catch (Exception ex)
        {
            ReportCoverImportFailure(mainVm, reportedPath, ex);
        }
    }

    private void ReportCoverImportFailure(MainWindowViewModel? vm, string path, Exception? ex)
    {
        vm ??= DataContext as MainWindowViewModel;
        if (vm is null) return;
        vm.Log.Warn("LibraryCover", $"No se pudo importar la portada desde '{path}'", ex);
        vm.ShowToast(vm.Loc["toast.coverSetFailed"]);
    }

    /// <summary>
    /// Asigna como portada de la colección la imagen del portapapeles, convertida
    /// con el mismo pipeline que la importación desde archivo (JPEG 540×720,
    /// preservando la relación de aspecto). En caso de error se registra en el log
    /// y se muestra al usuario el motivo.
    /// </summary>
    private static async Task SetCoverFromClipboardAsync(MainWindowViewModel vm, long collectionId)
    {
        try
        {
            byte[]? png = vm.RequestClipboardImageAsync is null
                ? null
                : await vm.RequestClipboardImageAsync();
            if (png is not { Length: > 0 })
                throw new InvalidDataException(vm.Loc["clipboard.noImage"]);

            byte[]? jpeg = await Task.Run(() =>
            {
                using var bmp = ComicSourceHelpers.DecodeBitmap(png);
                if (bmp is null || bmp.Width <= 0 || bmp.Height <= 0) return null;
                var imgProc = new ImageProcessingService();
                return imgProc.CreateCoverJpeg(bmp, maxW: 540, maxH: 720, quality: 88);
            });

            if (jpeg is null || jpeg.Length == 0)
                throw new InvalidDataException(vm.Loc["clipboard.noImage"]);

            vm.Library.SetCollectionCoverFromBytes(collectionId, jpeg);
        }
        catch (Exception ex)
        {
            vm.Log.Warn("LibraryCover", "No se pudo establecer la portada desde la imagen del portapapeles", ex);
            vm.ShowAlert(vm.Loc.Translate("toast.coverSetClipboardFailed", ("reason", ex.Message)));
        }
    }

    private void OnLibraryPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        if (DataContext is not MainWindowViewModel vm || vm.Library.IsEmpty) return;
        if (Math.Abs(e.Delta.Y) < double.Epsilon) return;

        vm.Library.StepCardScale(e.Delta.Y > 0 ? 1 : -1);
        e.Handled = true;
    }

    private void FavoritesFilterBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            vm.Library.FavoritesOnly = !vm.Library.FavoritesOnly;
    }

    private void LibraryBackground_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (e.Source is Visual v && v.FindAncestorOfType<Border>() is { Classes: var cls } && cls.Contains("lib-card"))
            return;

        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            vm.Library.ClearSelection();
            Focus();
        }
    }

    private void CollectionCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is not Border { DataContext: LibraryCollectionCardViewModel col }) return;
        if (IsClickInsideButton(e.Source)) return;

        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsLeftButtonPressed)
        {
            HandleCardLeftPointerPressed(vm, col, col.IsSelected, e);
            Focus();
            e.Handled = true;
        }
        else if (props.IsRightButtonPressed)
        {
            if (_isDragging) CancelDrag();
            vm.Library.EnsureContextSelection(col);
            Focus();
        }
    }

    private void CollectionCard_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Border { DataContext: LibraryCollectionCardViewModel col } && !IsClickInsideButton(e.Source))
        {
            CancelDrag();
            vm.Library.EnterCollection(col.Id);
            e.Handled = true;
        }
    }

    private void ItemCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is not Border { DataContext: LibraryCardViewModel card }) return;
        if (IsClickInsideButton(e.Source)) return;

        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsLeftButtonPressed)
        {
            HandleCardLeftPointerPressed(vm, card, card.IsSelected, e);
            Focus();
            e.Handled = true;
        }
        else if (props.IsRightButtonPressed)
        {
            if (_isDragging) CancelDrag();
            vm.Library.EnsureContextSelection(card);
            Focus();
        }
    }

    private void ItemCard_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Border { DataContext: LibraryCardViewModel card } && !IsClickInsideButton(e.Source))
        {
            CancelDrag();
            card.OpenCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void HandleCardLeftPointerPressed(MainWindowViewModel vm, ViewModelBase item, bool wasSelected, PointerPressedEventArgs e)
    {
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (e.ClickCount >= 2)
        {
            _isPointerTracking = false;
            _pressedItem = null;
            _deferSingleSelectionOnRelease = false;
            return;
        }

        if (!ctrl && !shift && wasSelected && vm.Library.SelectedCount > 1)
        {
            _deferSingleSelectionOnRelease = true;
        }
        else
        {
            vm.Library.HandleItemClick(item, ctrl, shift);
            _deferSingleSelectionOnRelease = false;
        }

        bool isNowSelected = item switch
        {
            LibraryCardViewModel c => c.IsSelected,
            LibraryCollectionCardViewModel col => col.IsSelected,
            _ => false
        };

        if (isNowSelected)
        {
            _isPointerTracking = true;
            _pressedItem = item;
            _dragStartPoint = e.GetPosition(this);
            _lastDragPoint = _dragStartPoint;
        }
        else
        {
            _isPointerTracking = false;
            _pressedItem = null;
            _deferSingleSelectionOnRelease = false;
        }
    }

    private void OnLibraryPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isPointerTracking && !_isDragging) return;
        if (DataContext is not MainWindowViewModel vm)
        {
            CancelDrag(e.Pointer);
            return;
        }

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            CancelDrag(e.Pointer);
            return;
        }

        var pos = e.GetPosition(this);
        _lastDragPoint = pos;

        if (!_isDragging)
        {
            double dx = pos.X - _dragStartPoint.X;
            double dy = pos.Y - _dragStartPoint.Y;
            if (dx * dx + dy * dy < DragStartThreshold * DragStartThreshold) return;
            StartDrag(vm, e.Pointer, pos);
            if (!_isDragging) return;
        }

        UpdateDragGhostPosition(pos);
        UpdateAutoScroll(pos);
        UpdateDropTargetAt(vm, pos);
        e.Handled = true;
    }

    private void OnLibraryPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left) return;

        if (_isDragging)
        {
            bool hadValid = _hasValidDropTarget;
            long? targetId = _currentDropTargetId;
            var files = _dragFilePaths.ToList();
            var cols = _dragCollectionIds.ToList();
            CancelDrag(e.Pointer);
            if (hadValid && DataContext is MainWindowViewModel vm)
                vm.FireAndForget(vm.Library.MoveSelectionToCollectionAsync(files, cols, targetId), "MoveSelectionToCollection");
            e.Handled = true;
            return;
        }

        if (_isPointerTracking)
        {
            if (_deferSingleSelectionOnRelease && _pressedItem is not null && DataContext is MainWindowViewModel vm)
                vm.Library.HandleItemClick(_pressedItem, ctrl: false, shift: false);
            _isPointerTracking = false;
            _pressedItem = null;
            _deferSingleSelectionOnRelease = false;
        }
    }

    private void OnLibraryPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_isDragging || _isPointerTracking)
            CancelDrag();
    }

    private void StartDrag(MainWindowViewModel vm, IPointer pointer, Point pos)
    {
        var selectedFiles = vm.Library.GetSelectedFileCards();
        var selectedCols = vm.Library.GetSelectedCollections();
        if (selectedFiles.Count == 0 && selectedCols.Count == 0)
        {
            _isPointerTracking = false;
            _pressedItem = null;
            _deferSingleSelectionOnRelease = false;
            return;
        }

        _isDragging = true;
        _deferSingleSelectionOnRelease = false;
        _draggedCards = selectedFiles;
        _draggedCollections = selectedCols;
        _dragFilePaths = selectedFiles.Select(c => c.FilePath).ToList();
        _dragCollectionIds = selectedCols.Select(c => c.Id).ToList();
        _dropValidator = vm.Library.BeginDragValidation(_dragFilePaths, _dragCollectionIds); // UI-04

        foreach (var c in _draggedCards) c.IsDragging = true;
        foreach (var col in _draggedCollections) col.IsDragging = true;

        pointer.Capture(this);
        DragOverlayCanvas.IsVisible = true;
        UpdateDragGhostPosition(pos);
        UpdateDropTargetAt(vm, pos);
    }

    private void UpdateDragGhostPosition(Point pos)
    {
        double badgeW = DragGhostBadge.Bounds.Width > 0 ? DragGhostBadge.Bounds.Width : 180;
        double badgeH = DragGhostBadge.Bounds.Height > 0 ? DragGhostBadge.Bounds.Height : 34;
        double x = Math.Clamp(pos.X + 16, 4, Math.Max(4, Bounds.Width - badgeW - 4));
        double y = Math.Clamp(pos.Y + 14, 4, Math.Max(4, Bounds.Height - badgeH - 4));
        Canvas.SetLeft(DragGhostBadge, x);
        Canvas.SetTop(DragGhostBadge, y);
    }

    private void UpdateDropTargetAt(MainWindowViewModel vm, Point pos)
    {
        LibraryCollectionCardViewModel? candidateCol = null;
        Button? candidateBtn = null;
        long? candidateId = null;
        string? candidateName = null;
        bool hasCandidate = false;

        foreach (var visual in this.GetVisualsAt(pos))
        {
            if (visual is Border b && b.Classes.Contains("lib-card") && b.DataContext is LibraryCollectionCardViewModel colVm)
            {
                candidateCol = colVm;
                candidateId = colVm.Id;
                candidateName = colVm.Name;
                hasCandidate = true;
                break;
            }

            if (ReferenceEquals(visual, HomeDropButton) || visual.FindAncestorOfType<Button>() is { } ancHome && ReferenceEquals(ancHome, HomeDropButton))
            {
                candidateBtn = HomeDropButton;
                candidateId = null;
                candidateName = vm.Loc["library.rootPathLabel"];
                hasCandidate = true;
                break;
            }

            var btn = visual as Button ?? visual.FindAncestorOfType<Button>();
            if (btn is not null && btn.Classes.Contains("breadcrumb-drop-btn") && btn.DataContext is LibraryBreadcrumbItem crumb)
            {
                candidateBtn = btn;
                candidateId = crumb.CollectionId;
                candidateName = crumb.Label;
                hasCandidate = true;
                break;
            }
        }

        ClearHoveredDropTarget();

        int totalCount = _dragFilePaths.Count + _dragCollectionIds.Count;
        if (!hasCandidate)
        {
            _hasValidDropTarget = false;
            _currentDropTargetId = null;
            DragGhostIcon.Text = _dragCollectionIds.Count > 0 && _dragFilePaths.Count == 0 ? "📁" : "📚";
            DragGhostText.Text = totalCount == 1
                ? vm.Loc["library.dragMoveOne"]
                : vm.Loc.Translate("library.dragMoveMany", ("count", totalCount));
            DragGhostBadge.Opacity = 0.92;
            return;
        }

        // UI-04: validación precomputada por drag (O(1) por move); el fallback
        // conserva la ruta completa si el validador no existe.
        bool valid = _dropValidator is not null
            ? _dropValidator.IsValidTarget(candidateId)
            : vm.Library.CanDropSelectionOnCollection(_dragFilePaths, _dragCollectionIds, candidateId);
        _hasValidDropTarget = valid;
        _currentDropTargetId = valid ? candidateId : null;

        if (valid)
        {
            if (candidateCol is not null)
            {
                candidateCol.IsDropTarget = true;
                _hoveredCollectionTarget = candidateCol;
            }
            else if (candidateBtn is not null)
            {
                candidateBtn.Classes.Add("drop-target");
                _hoveredBreadcrumbTarget = candidateBtn;
            }

            DragGhostIcon.Text = "📁";
            DragGhostText.Text = totalCount == 1
                ? vm.Loc.Translate("library.dragMoveOneTo", ("target", candidateName ?? ""))
                : vm.Loc.Translate("library.dragMoveTo", ("count", totalCount), ("target", candidateName ?? ""));
            DragGhostBadge.Opacity = 1.0;
        }
        else
        {
            DragGhostIcon.Text = "⛔";
            DragGhostText.Text = vm.Loc["library.dragCannotDrop"];
            DragGhostBadge.Opacity = 0.85;
        }
    }

    private void ClearHoveredDropTarget()
    {
        if (_hoveredCollectionTarget is not null)
        {
            _hoveredCollectionTarget.IsDropTarget = false;
            _hoveredCollectionTarget = null;
        }
        if (_hoveredBreadcrumbTarget is not null)
        {
            _hoveredBreadcrumbTarget.Classes.Remove("drop-target");
            _hoveredBreadcrumbTarget = null;
        }
    }

    private void UpdateAutoScroll(Point posInView)
    {
        var topLeft = LibraryScroll.TranslatePoint(new Point(0, 0), this);
        if (!topLeft.HasValue || LibraryScroll.Bounds.Height <= 0)
        {
            StopAutoScroll();
            return;
        }

        double top = topLeft.Value.Y;
        double bottom = top + LibraryScroll.Bounds.Height;
        double delta = 0;

        if (posInView.Y >= top && posInView.Y < top + AutoScrollEdgePx)
            delta = -AutoScrollStepPx;
        else if (posInView.Y <= bottom && posInView.Y > bottom - AutoScrollEdgePx)
            delta = AutoScrollStepPx;

        _autoScrollDeltaY = delta;
        if (Math.Abs(delta) < double.Epsilon)
        {
            StopAutoScroll();
            return;
        }

        if (_autoScrollTimer is null)
        {
            _autoScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
            _autoScrollTimer.Tick += (_, _) =>
            {
                if (!_isDragging || Math.Abs(_autoScrollDeltaY) < double.Epsilon)
                {
                    StopAutoScroll();
                    return;
                }
                double maxY = Math.Max(0, LibraryScroll.Extent.Height - LibraryScroll.Viewport.Height);
                double nextY = Math.Clamp(LibraryScroll.Offset.Y + _autoScrollDeltaY, 0, maxY);
                if (Math.Abs(nextY - LibraryScroll.Offset.Y) > 0.1)
                {
                    LibraryScroll.Offset = new Vector(LibraryScroll.Offset.X, nextY);
                    if (DataContext is MainWindowViewModel vm)
                        UpdateDropTargetAt(vm, _lastDragPoint);
                }
            };
        }

        if (!_autoScrollTimer.IsEnabled)
            _autoScrollTimer.Start();
    }

    private void StopAutoScroll()
    {
        _autoScrollDeltaY = 0;
        if (_autoScrollTimer is { IsEnabled: true })
            _autoScrollTimer.Stop();
    }

    private void CancelDrag(IPointer? pointer = null)
    {
        StopAutoScroll();
        ClearHoveredDropTarget();

        foreach (var c in _draggedCards) c.IsDragging = false;
        foreach (var col in _draggedCollections) col.IsDragging = false;

        _draggedCards.Clear();
        _draggedCollections.Clear();
        _dragFilePaths.Clear();
        _dragCollectionIds.Clear();
        _dropValidator = null; // UI-04

        _isDragging = false;
        _isPointerTracking = false;
        _pressedItem = null;
        _deferSingleSelectionOnRelease = false;
        _hasValidDropTarget = false;
        _currentDropTargetId = null;
        DragOverlayCanvas.IsVisible = false;

        if (pointer is not null && ReferenceEquals(pointer.Captured, this))
            pointer.Capture(null);
    }

    private void CollectionCard_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is not Border { DataContext: LibraryCollectionCardViewModel col } border) return;

        vm.Library.EnsureContextSelection(col);
        if (!vm.Library.CanShowContextMenuForSelection())
        {
            e.Handled = true;
            return;
        }
        var menu = BuildCollectionContextMenu(vm, col);
        menu.Open(border);
        e.Handled = true;
    }

    private void ItemCard_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is not Border { DataContext: LibraryCardViewModel card } border) return;

        vm.Library.EnsureContextSelection(card);
        if (!vm.Library.CanShowContextMenuForSelection())
        {
            e.Handled = true;
            return;
        }
        var menu = BuildItemContextMenu(vm, card);
        menu.Open(border);
        e.Handled = true;
    }

    private static ContextMenu BuildCollectionContextMenu(MainWindowViewModel vm, LibraryCollectionCardViewModel col)
    {
        var loc = vm.Loc;
        var lib = vm.Library;
        var selected = lib.GetSelectedCollections();
        if (selected.Count == 0)
            selected = [col];

        var items = new List<object>();

        if (selected.Count > 1)
        {
            var ids = selected.Select(c => c.Id).ToList();

            var deleteManyItem = new MenuItem { Header = loc.Translate("library.deleteCollections", ("count", selected.Count)) };
            deleteManyItem.Click += (_, _) => lib.RequestDeleteCollections(ids);
            items.Add(deleteManyItem);

            var deleteManyWithItemsItem = new MenuItem { Header = loc.Translate("library.deleteCollectionsWithItems", ("count", selected.Count)) };
            deleteManyWithItemsItem.Click += (_, _) => lib.RequestDeleteCollectionsWithItems(ids);
            items.Add(deleteManyWithItemsItem);

            return new ContextMenu { ItemsSource = items };
        }

        col = selected[0];

        var openItem = new MenuItem { Header = loc["explorer.ctxOpen"] };
        openItem.Click += (_, _) => lib.EnterCollection(col.Id);
        items.Add(openItem);

        items.Add(new Separator());

        var renameItem = new MenuItem { Header = loc["library.renameCollection"] };
        renameItem.Click += (_, _) => lib.BeginRenameCollection(col.Id);
        items.Add(renameItem);

        var moveTargets = LibraryViewModel.BuildHierarchicalCollections(lib.Collections, excludeSubtreeOfId: col.Id);
        var otherTargets = moveTargets.Where(opt => opt.Collection.Id != col.ParentCollectionId).ToList();
        var moveSub = new List<object>();

        var newColItem = new MenuItem { Header = loc["library.newCollectionMenu"] };
        newColItem.Click += (_, _) => lib.BeginCreateCollectionForMovingCollection(col.Id);
        moveSub.Add(newColItem);

        if (col.ParentCollectionId.HasValue || otherTargets.Count > 0)
            moveSub.Add(new Separator());

        if (col.ParentCollectionId.HasValue)
        {
            var rootItem = new MenuItem { Header = $"⌂ {loc["library.moveToRoot"]}" };
            rootItem.Click += (_, _) => lib.MoveCollectionToParent(col.Id, null);
            moveSub.Add(rootItem);
            if (otherTargets.Count > 0)
                moveSub.Add(new Separator());
        }

        foreach (var opt in otherTargets)
        {
            long targetId = opt.Collection.Id;
            var mi = new MenuItem { Header = opt.DisplayLabel };
            mi.Click += (_, _) => lib.MoveCollectionToParent(col.Id, targetId);
            moveSub.Add(mi);
        }

        items.Add(new MenuItem
        {
            Header = loc["library.moveToCollection"],
            ItemsSource = moveSub
        });

        var coverFromFile = new MenuItem { Header = loc["library.collectionCoverFromFile"] };
        coverFromFile.Click += (_, _) => col.PickCoverFromFileCommand.Execute(null);
        items.Add(coverFromFile);

        if (col.ItemCount > 0)
        {
            var coverFromItem = new MenuItem { Header = loc["library.collectionCoverFromItem"] };
            coverFromItem.Click += (_, _) => lib.BeginPickCoverFromItem(col.Id);
            items.Add(coverFromItem);
        }

        var coverFromClipboard = new MenuItem
        {
            Header = loc["library.collectionCoverFromClipboard"],
            // Comprobación rápida y fiable en Windows; en otras plataformas se
            // optimista y el handler verificará la lectura real.
            IsEnabled = PlatformService.ClipboardHasImage()
        };
        coverFromClipboard.Click += (_, _) => vm.FireAndForget(SetCoverFromClipboardAsync(vm, col.Id), "SetCoverFromClipboard");
        items.Add(coverFromClipboard);

        if (col.HasCustomCover)
        {
            var resetCover = new MenuItem { Header = loc["library.collectionCoverAuto"] };
            resetCover.Click += (_, _) => lib.ResetCollectionCover(col.Id);
            items.Add(resetCover);
        }

        items.Add(new Separator());

        var deleteItem = new MenuItem { Header = loc["library.deleteCollection"] };
        deleteItem.Click += (_, _) => lib.RequestDeleteCollection(col.Id);
        items.Add(deleteItem);

        var deleteWithItemsItem = new MenuItem { Header = loc["library.deleteWithItems"] };
        deleteWithItemsItem.Click += (_, _) => lib.RequestDeleteCollectionWithItems(col.Id);
        items.Add(deleteWithItemsItem);

        return new ContextMenu { ItemsSource = items };
    }

    private static ContextMenu BuildItemContextMenu(MainWindowViewModel vm, LibraryCardViewModel clickedCard)
    {
        var loc = vm.Loc;
        var lib = vm.Library;
        var selected = lib.GetSelectedFileCards();
        if (selected.Count == 0)
            selected = [clickedCard];

        bool isMulti = selected.Count > 1;
        var paths = selected.Select(c => c.FilePath).ToList();
        var items = new List<object>();

        // 1. Abrir / Abrir seleccionados
        var openItem = new MenuItem
        {
            Header = isMulti ? $"{loc["library.openSelected"]} ({selected.Count})" : loc["explorer.ctxOpen"]
        };
        openItem.Click += (_, _) =>
        {
            foreach (var c in selected)
                c.OpenCommand.Execute(null);
        };
        items.Add(openItem);

        if (!isMulti && clickedCard.HasMetadata)
        {
            var metaItem = new MenuItem { Header = loc["comic.metadata"] };
            metaItem.Click += (_, _) => clickedCard.ShowMetadataCommand.Execute(null);
            items.Add(metaItem);
        }

        items.Add(new Separator());

        // 2. Favoritos y estado de lectura
        bool allFav = selected.All(c => c.IsFavorite);
        var favItem = new MenuItem
        {
            Header = allFav ? loc["library.favoriteRemove"] : loc["library.favoriteAdd"]
        };
        favItem.Click += (_, _) => vm.FireAndForget(lib.SetFavoritesForPathsAsync(paths, !allFav), "SetFavoritesForPaths"); // UI-01
        items.Add(favItem);

        var markReadItem = new MenuItem { Header = loc["library.markAsRead"] };
        markReadItem.Click += (_, _) => vm.FireAndForget(lib.SetReadingStateForPathsAsync(paths, LibraryReadingState.Read), "SetReadingStateRead"); // UI-01
        items.Add(markReadItem);

        var resetStateItem = new MenuItem { Header = loc["library.resetReadingState"] };
        resetStateItem.Click += (_, _) => vm.FireAndForget(lib.SetReadingStateForPathsAsync(paths, LibraryReadingState.Unread), "SetReadingStateUnread"); // UI-01
        items.Add(resetStateItem);

        items.Add(new Separator());

        // 3. Colecciones (Añadir / Mover a colección nueva o existente + Quitar de colección)
        bool anyInCollection = selected.Any(c => c.CollectionId.HasValue);
        var colSubItems = new List<object>();

        var newColItem = new MenuItem { Header = loc["library.newCollectionMenu"] };
        newColItem.Click += (_, _) => lib.BeginCreateCollectionForPaths(paths);
        colSubItems.Add(newColItem);

        if (lib.Collections.Count > 0)
        {
            colSubItems.Add(new Separator());
            foreach (var opt in LibraryViewModel.BuildHierarchicalCollections(lib.Collections))
            {
                long cid = opt.Collection.Id;
                var mi = new MenuItem { Header = opt.DisplayLabel };
                mi.Click += (_, _) => vm.FireAndForget(lib.MovePathsToCollectionAsync(paths, cid), "MovePathsToCollection"); // UI-01
                colSubItems.Add(mi);
            }
        }

        items.Add(new MenuItem
        {
            Header = anyInCollection ? loc["library.moveToCollection"] : loc["library.addToCollection"],
            ItemsSource = colSubItems
        });

        if (anyInCollection)
        {
            var removeFromColItem = new MenuItem { Header = loc["library.removeFromCollection"] };
            removeFromColItem.Click += (_, _) => vm.FireAndForget(lib.MovePathsToCollectionAsync(paths, null), "RemoveFromCollection"); // UI-01
            items.Add(removeFromColItem);
        }

        // 4. Etiquetas
        var tagsItem = new MenuItem { Header = loc["library.manageTags"] };
        tagsItem.Click += (_, _) => lib.BeginManageTags(paths);
        items.Add(tagsItem);

        items.Add(new Separator());

        // 5. Acciones de archivo / sistema
        if (!isMulti)
        {
            var openExpItem = new MenuItem { Header = loc["library.openInExplorer"] };
            openExpItem.Click += (_, _) => clickedCard.OpenInExplorerCommand.Execute(null);
            items.Add(openExpItem);

            var showFolderItem = new MenuItem { Header = loc["library.showInFolder"] };
            showFolderItem.Click += (_, _) => clickedCard.ShowInFolderCommand.Execute(null);
            items.Add(showFolderItem);
        }

        var copyPathItem = new MenuItem { Header = isMulti ? loc["library.copyPaths"] : loc["explorer.ctxCopyPath"] };
        copyPathItem.Click += (_, _) => lib.CopyPaths(paths);
        items.Add(copyPathItem);

        if (selected.Any(c => c.CanSendToBatchExport))
        {
            var batchItem = new MenuItem { Header = loc["explorer.ctxBatchExport"] };
            batchItem.Click += (_, _) => lib.SendPathsToBatchExport(paths);
            items.Add(batchItem);
        }

        items.Add(new Separator());

        var removeItem = new MenuItem { Header = loc["library.remove"] };
        removeItem.Click += (_, _) => lib.RemovePaths(paths);
        items.Add(removeItem);

        return new ContextMenu { ItemsSource = items };
    }

    public bool HandleLibraryKeyDown(KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return false;
        var lib = vm.Library;

        if (_isDragging)
        {
            if (e.Key == Key.Escape)
                CancelDrag();
            return true;
        }

        // Modales abiertos en Biblioteca
        if (lib.IsDeleteWithItemsFinalDialogOpen)
        {
            if (e.Key == Key.Escape) lib.CancelDeleteWithItemsFinal();
            e.Handled = true;
            return true;
        }
        if (lib.IsDeleteWithItemsDialogOpen)
        {
            if (e.Key == Key.Escape) lib.CancelDeleteWithItems();
            e.Handled = true;
            return true;
        }
        if (lib.IsCollectionNameDialogOpen)
        {
            if (e.Key == Key.Escape) { lib.CancelCollectionName(); e.Handled = true; return true; }
            return false;
        }
        if (lib.IsDeleteCollectionDialogOpen)
        {
            if (e.Key == Key.Escape) { lib.CancelDeleteCollection(); e.Handled = true; return true; }
            if (e.Key is Key.Enter or Key.Return) { lib.ConfirmDeleteCollection(); e.Handled = true; return true; }
            e.Handled = true;
            return true;
        }
        if (lib.IsTagsDialogOpen)
        {
            if (e.Key == Key.Escape) { lib.CancelTags(); e.Handled = true; return true; }
            return false;
        }
        if (lib.IsCoverPickerOpen)
        {
            if (e.Key == Key.Escape) { lib.CancelCoverPicker(); e.Handled = true; return true; }
            e.Handled = true;
            return true;
        }
        if (lib.IsMetadataOpen)
        {
            if (e.Key == Key.Escape) lib.CloseMetadataCommand.Execute(null);
            e.Handled = true;
            return true;
        }

        // No interceptar teclas de escritura si un TextBox tiene el foco
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (focused is TextBox)
            return false;

        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var sc = vm.Shortcuts;

        if (sc.Matches(ShortcutAction.SelectAll, e))
        {
            lib.SelectAll();
            return true;
        }

        // Ctrl+V / Shift+Insert: abrir la imagen del portapapeles como cómic efímero
        if (sc.Matches(ShortcutAction.PasteClipboard, e))
        {
            // UI-05: Task observada (los errores se loguean con contexto); la
            // guarda del VM descarta pulsaciones duplicadas.
            vm.FireAndForget(vm.OpenClipboardComicAsync(), "OpenClipboardComic");
            return true;
        }

        if (sc.Matches(ShortcutAction.ExplorerUp, e) && lib.IsInsideCollection)
        {
            lib.GoUp();
            return true;
        }

        if (e.Key is Key.Enter or Key.Return)
        {
            if (lib.HasSelection)
            {
                lib.OpenSelectedItems();
                return true;
            }
            return false;
        }

        if (sc.Matches(ShortcutAction.ContextMenu, e))
        {
            if (!lib.CanShowContextMenuForSelection())
                return true;

            var primary = lib.GetPrimarySelectedItem();
            if (primary is not null)
            {
                var container = FindCardBorderForItem(primary);
                if (container is not null)
                {
                    if (primary is LibraryCollectionCardViewModel col)
                        BuildCollectionContextMenu(vm, col).Open(container);
                    else if (primary is LibraryCardViewModel card)
                        BuildItemContextMenu(vm, card).Open(container);
                    return true;
                }

                // Tarjeta no materializada (fuera de pantalla): acercarla y
                // abrir el menú anclado al viewport como fallback.
                BringItemIntoView(primary);
                if (primary is LibraryCollectionCardViewModel colOff)
                {
                    BuildCollectionContextMenu(vm, colOff).Open(LibraryScroll);
                    return true;
                }
                if (primary is LibraryCardViewModel cardOff)
                {
                    BuildItemContextMenu(vm, cardOff).Open(LibraryScroll);
                    return true;
                }
            }
            return false;
        }

        int cols = Math.Max(1, lib.ColumnsPerRow);
        int movedIndex = e.Key switch
        {
            Key.Right => lib.SelectByDelta(1, shift),
            Key.Left => lib.SelectByDelta(-1, shift),
            Key.Down => lib.SelectByDelta(cols, shift),
            Key.Up => lib.SelectByDelta(-cols, shift),
            Key.PageDown => lib.SelectByDelta(cols * 3, shift),
            Key.PageUp => lib.SelectByDelta(-cols * 3, shift),
            Key.Home => lib.SelectEdge(toEnd: false, shift),
            Key.End => lib.SelectEdge(toEnd: true, shift),
            _ => -2
        };

        if (movedIndex != -2)
        {
            if (movedIndex >= 0 && movedIndex < lib.DisplayItems.Count)
                BringItemIntoView(lib.DisplayItems[movedIndex]);
            return true;
        }

        return false;
    }

    internal static int ComputeColumnsPerRow(
        double viewportWidth,
        double horizontalMargin,
        double cardWidth,
        double cardSpacing)
    {
        double available = viewportWidth - horizontalMargin;
        double itemW = cardWidth + cardSpacing;
        if (available <= 0 || itemW <= 0) return 1;
        return Math.Max(1, (int)Math.Floor(available / itemW));
    }

    internal static double ComputeEstimatedRowHeight(
        double extentHeight,
        double verticalMargin,
        int rowCount,
        double realizedRowHeight,
        double fallbackRowHeight)
    {
        double contentHeight = extentHeight - verticalMargin;
        if (rowCount > 0 && contentHeight > 0)
            return contentHeight / rowCount;
        if (realizedRowHeight > 0)
            return realizedRowHeight;
        return Math.Max(1.0, fallbackRowHeight);
    }

    private double GetRealizedCardHorizontalSpacing()
    {
        foreach (var b in LibraryItemsControl.GetVisualDescendants().OfType<Border>())
        {
            if (b.Classes.Contains("lib-card"))
            {
                double spacing = b.Margin.Left + b.Margin.Right;
                if (spacing > 0)
                    return spacing;
            }
        }
        return 18.0;
    }

    private double GetRealizedRowHeight()
    {
        if (LibraryItemsControl.ItemsPanelRoot is { } panel)
        {
            foreach (var child in panel.Children)
            {
                if (child.Bounds.Height > 0)
                    return child.Bounds.Height;
            }
        }
        return 0;
    }

    private int EstimateColumnsPerRow()
    {
        if (DataContext is not MainWindowViewModel vm) return 1;
        double horizontalMargin = LibraryItemsControl.Margin.Left + LibraryItemsControl.Margin.Right;
        double cardSpacing = GetRealizedCardHorizontalSpacing();
        return ComputeColumnsPerRow(
            LibraryScroll.Viewport.Width,
            horizontalMargin,
            vm.Library.CardWidth,
            cardSpacing);
    }

    private Border? FindCardBorderForItem(ViewModelBase item)
    {
        // Con virtualización, la tarjeta solo tiene contenedor si está
        // materializada; se buscan contenedores realizados por DataContext.
        foreach (var b in LibraryItemsControl.GetVisualDescendants().OfType<Border>())
        {
            if (b.Classes.Contains("lib-card") && ReferenceEquals(b.DataContext, item))
                return b;
        }
        return null;
    }

    private void BringItemIntoView(ViewModelBase item)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        int seq = ++_bringIntoViewSeq;
        int idx = vm.Library.DisplayItems.IndexOf(item);
        if (idx < 0) return;

        if (idx == 0)
        {
            LibraryScroll.Offset = new Vector(LibraryScroll.Offset.X, 0);
            return;
        }

        if (FindCardBorderForItem(item) is { } realized)
        {
            realized.BringIntoView();
            return;
        }

        double maxOffset = Math.Max(0, LibraryScroll.Extent.Height - LibraryScroll.Viewport.Height);
        int cols = Math.Max(1, vm.Library.ColumnsPerRow);
        int row = idx / cols;
        int totalRows = vm.Library.DisplayRows.Count;

        if (idx == vm.Library.DisplayItems.Count - 1 || (totalRows > 0 && row >= totalRows - 1))
        {
            LibraryScroll.Offset = new Vector(LibraryScroll.Offset.X, maxOffset);
        }
        else
        {
            double topMargin = LibraryItemsControl.Margin.Top;
            double verticalMargin = topMargin + LibraryItemsControl.Margin.Bottom;
            double rowHeight = ComputeEstimatedRowHeight(
                LibraryScroll.Extent.Height,
                verticalMargin,
                totalRows,
                GetRealizedRowHeight(),
                vm.Library.CoverHeight);
            double targetY = topMargin + row * rowHeight;
            double centeredY = Math.Clamp(targetY - LibraryScroll.Viewport.Height * 0.25, 0, maxOffset);
            LibraryScroll.Offset = new Vector(LibraryScroll.Offset.X, centeredY);
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (seq != _bringIntoViewSeq) return;
            if (FindCardBorderForItem(item) is { } materialized)
                materialized.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private static bool IsClickInsideButton(object? source)
        => source is Visual v && (v is Button || v.FindAncestorOfType<Button>() is not null);

    private void CollectionNameTextBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (e.Key is Key.Enter or Key.Return)
        {
            vm.Library.ConfirmCollectionName();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.Library.CancelCollectionName();
            e.Handled = true;
        }
    }

    private void NewTagTextBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (e.Key is Key.Enter or Key.Return)
        {
            vm.Library.AddNewTagChoice();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.Library.CancelTags();
            e.Handled = true;
        }
    }

    private void MetadataBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            vm.Library.CloseMetadataCommand.Execute(null);
    }

    private void CollectionNameBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            vm.Library.CancelCollectionName();
    }

    private void DeleteCollectionBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            vm.Library.CancelDeleteCollection();
    }

    private void TagsBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            vm.Library.CancelTags();
    }

    private void CoverPickerBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            vm.Library.CancelCoverPicker();
    }
}
