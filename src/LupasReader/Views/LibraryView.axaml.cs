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
    private LibraryViewModel? _attachedLibraryVm;

    public LibraryView()
    {
        InitializeComponent();
        AddHandler(PointerWheelChangedEvent, OnLibraryPointerWheelChanged, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnLibraryMouseBackPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        DataContextChanged += (_, _) => AttachLibraryEvents();
    }

    private void OnLibraryMouseBackPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || !vm.Library.IsInsideCollection) return;
        if (e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.XButton1Pressed)
        {
            vm.Library.GoUp();
            e.Handled = true;
        }
    }

    private void AttachLibraryEvents()
    {
        if (_attachedLibraryVm is not null)
        {
            _attachedLibraryVm.PickCollectionCoverFileRequested -= OnPickCollectionCoverFileRequested;
            _attachedLibraryVm.PropertyChanged -= OnLibraryVmPropertyChanged;
            LibraryScroll.SizeChanged -= OnLibraryScrollSizeChanged;
            _attachedLibraryVm = null;
        }

        if (DataContext is MainWindowViewModel vm)
        {
            _attachedLibraryVm = vm.Library;
            _attachedLibraryVm.PickCollectionCoverFileRequested += OnPickCollectionCoverFileRequested;
            _attachedLibraryVm.PropertyChanged += OnLibraryVmPropertyChanged;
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
        // El zoom cambia el ancho de tarjeta: recalcular columnas y trocear filas.
        if (e.PropertyName == nameof(LibraryViewModel.CardWidth))
        {
            if (DataContext is MainWindowViewModel vm)
                vm.Library.ColumnsPerRow = EstimateColumnsPerRow();
            return;
        }
        if (e.PropertyName == nameof(LibraryViewModel.IsCollectionNameDialogOpen) && _attachedLibraryVm.IsCollectionNameDialogOpen)
        {
            Dispatcher.UIThread.Post(() =>
            {
                CollectionNameTextBox.Focus();
                CollectionNameTextBox.SelectAll();
            }, DispatcherPriority.Input);
        }
        else if (e.PropertyName == nameof(LibraryViewModel.IsTagsDialogOpen) && _attachedLibraryVm.IsTagsDialogOpen)
        {
            Dispatcher.UIThread.Post(() => NewTagTextBox.Focus(), DispatcherPriority.Input);
        }
    }

    private async void OnPickCollectionCoverFileRequested(long collectionId)
    {
        if (_attachedLibraryVm is null) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Images")
                {
                    Patterns = ["*.jpg", "*.jpeg", "*.png", "*.webp", "*.bmp", "*.gif"]
                }
            ]
        });

        var file = files.FirstOrDefault();
        if (file is null) return;
        string? localPath = file.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(localPath) || !File.Exists(localPath)) return;

        try
        {
            byte[] raw = await File.ReadAllBytesAsync(localPath);
            using var bmp = ComicSourceHelpers.DecodeBitmap(raw);
            if (bmp is null)
            {
                ReportCoverImportFailure(localPath, null);
                return;
            }
            var imgProc = new ImageProcessingService();
            byte[] jpeg = imgProc.CreateCoverJpeg(bmp, maxW: 540, maxH: 720, quality: 88);
            _attachedLibraryVm.SetCollectionCoverFromBytes(collectionId, jpeg);
        }
        catch (Exception ex)
        {
            ReportCoverImportFailure(localPath, ex);
        }
    }

    private void ReportCoverImportFailure(string path, Exception? ex)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        vm.Log.Warn("LibraryCover", $"No se pudo importar la portada desde '{path}'", ex);
        vm.ShowToast(vm.Loc["toast.coverSetFailed"]);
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
            bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            vm.Library.HandleItemClick(col, ctrl, shift);
            Focus();
            e.Handled = true;
        }
        else if (props.IsRightButtonPressed)
        {
            vm.Library.EnsureContextSelection(col);
            Focus();
        }
    }

    private void CollectionCard_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is Border { DataContext: LibraryCollectionCardViewModel col } && !IsClickInsideButton(e.Source))
        {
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
            bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            vm.Library.HandleItemClick(card, ctrl, shift);
            Focus();
            e.Handled = true;
        }
        else if (props.IsRightButtonPressed)
        {
            vm.Library.EnsureContextSelection(card);
            Focus();
        }
    }

    private void ItemCard_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Border { DataContext: LibraryCardViewModel card } && !IsClickInsideButton(e.Source))
        {
            card.OpenCommand.Execute(null);
            e.Handled = true;
        }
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
        var items = new List<object>();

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
        favItem.Click += (_, _) => lib.SetFavoritesForPaths(paths, !allFav);
        items.Add(favItem);

        var markReadItem = new MenuItem { Header = loc["library.markAsRead"] };
        markReadItem.Click += (_, _) => lib.SetReadingStateForPaths(paths, LibraryReadingState.Read);
        items.Add(markReadItem);

        var resetStateItem = new MenuItem { Header = loc["library.resetReadingState"] };
        resetStateItem.Click += (_, _) => lib.SetReadingStateForPaths(paths, LibraryReadingState.Unread);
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
                mi.Click += (_, _) => lib.MovePathsToCollection(paths, cid);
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
            removeFromColItem.Click += (_, _) => lib.MovePathsToCollection(paths, null);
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

        // Modales abiertos en Biblioteca
        if (lib.IsCollectionNameDialogOpen)
        {
            if (e.Key == Key.Escape) { lib.CancelCollectionName(); return true; }
            return false;
        }
        if (lib.IsDeleteCollectionDialogOpen)
        {
            if (e.Key == Key.Escape) { lib.CancelDeleteCollection(); return true; }
            if (e.Key is Key.Enter or Key.Return) { lib.ConfirmDeleteCollection(); return true; }
            return true;
        }
        if (lib.IsTagsDialogOpen)
        {
            if (e.Key == Key.Escape) { lib.CancelTags(); return true; }
            return false;
        }
        if (lib.IsCoverPickerOpen)
        {
            if (e.Key == Key.Escape) { lib.CancelCoverPicker(); return true; }
            return true;
        }
        if (lib.IsMetadataOpen)
        {
            if (e.Key == Key.Escape) { lib.CloseMetadataCommand.Execute(null); return true; }
            return false;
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
            _ = vm.OpenClipboardComicAsync();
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

        int cols = EstimateColumnsPerRow();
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

    private int EstimateColumnsPerRow()
    {
        if (DataContext is not MainWindowViewModel vm) return 1;
        double available = LibraryScroll.Viewport.Width - 56;
        double itemW = vm.Library.CardWidth + 18;
        if (available <= 0 || itemW <= 0) return 1;
        return Math.Max(1, (int)Math.Floor((available + 18) / itemW));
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

        int idx = vm.Library.DisplayItems.IndexOf(item);
        if (idx < 0) return;

        if (idx == 0)
        {
            LibraryScroll.Offset = new Vector(LibraryScroll.Offset.X, 0);
            return;
        }

        if (idx == vm.Library.DisplayItems.Count - 1)
        {
            double maxY = Math.Max(0, LibraryScroll.Extent.Height - LibraryScroll.Viewport.Height);
            LibraryScroll.Offset = new Vector(LibraryScroll.Offset.X, maxY);
            return;
        }

        // Geometría del grid: columnas estimadas + altura de fila aproximada.
        int cols = EstimateColumnsPerRow();
        int row = idx / Math.Max(1, cols);
        double cardH = vm.Library.CoverHeight + 92.0;
        double targetY = 22.0 + row * (cardH + 18.0);
        double maxOffset = Math.Max(0, LibraryScroll.Extent.Height - LibraryScroll.Viewport.Height);
        double centeredY = Math.Clamp(targetY - LibraryScroll.Viewport.Height * 0.25, 0, maxOffset);
        LibraryScroll.Offset = new Vector(LibraryScroll.Offset.X, centeredY);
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
