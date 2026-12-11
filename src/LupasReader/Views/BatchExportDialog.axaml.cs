using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using LupasReader.ViewModels;

namespace LupasReader.Views;

public partial class BatchExportDialog : UserControl
{
    public BatchExportDialog()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private static void OnDragOver(object? sender, DragEventArgs e)
    {
#pragma warning disable CS0618
        if (e.Data.Contains(DataFormats.Files))
            e.DragEffects = DragDropEffects.Copy;
        else
            e.DragEffects = DragDropEffects.None;
#pragma warning restore CS0618
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        if (DataContext is not BatchExportViewModel vm) return;
#pragma warning disable CS0618
        var items = e.Data.GetFiles();
#pragma warning restore CS0618
        if (items is null) return;

        var paths = new List<string>();
        foreach (var item in items)
        {
            var local = item.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(local))
                paths.Add(local);
        }
        if (paths.Count > 0)
            vm.ProcessDroppedPaths(paths);
    }

    private void EffectsBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is BatchExportViewModel vm)
            vm.IsEffectsOpen = false;
    }

    private void ExportOptsBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is BatchExportViewModel vm)
            vm.IsExportOptionsOpen = false;
    }
}
