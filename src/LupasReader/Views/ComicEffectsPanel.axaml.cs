using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using LupasReader.ViewModels;

namespace LupasReader.Views;

public partial class ComicEffectsPanel : UserControl
{
    private ComicEffectsViewModel? _attachedVm;

    public ComicEffectsPanel()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += OnAttachedToVisualTree;
        DetachedFromVisualTree += OnDetachedFromVisualTree;
    }

    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        AttachVm(DataContext as ComicEffectsViewModel);
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        AttachVm(DataContext as ComicEffectsViewModel);
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        AttachVm(null);
    }

    private void AttachVm(ComicEffectsViewModel? vm)
    {
        if (ReferenceEquals(_attachedVm, vm)) return;
        if (_attachedVm is not null)
            _attachedVm.PropertyChanged -= OnVmPropertyChanged;
        _attachedVm = vm;
        if (_attachedVm is not null)
            _attachedVm.PropertyChanged += OnVmPropertyChanged;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ComicEffectsViewModel.IsSavePresetOpen) &&
            sender is ComicEffectsViewModel vm &&
            vm.IsSavePresetOpen)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(DataContext, vm) && vm.IsSavePresetOpen)
                {
                    PresetNameBox.Focus();
                    PresetNameBox.SelectAll();
                }
            }, DispatcherPriority.Input);
        }
    }

    private void PresetNameBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not ComicEffectsViewModel vm) return;
        if (e.Key is Key.Enter or Key.Return)
        {
            vm.ConfirmSavePresetCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.CancelSavePresetCommand.Execute(null);
            e.Handled = true;
        }
    }
}
