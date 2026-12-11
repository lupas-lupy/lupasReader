using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using LupasReader.ViewModels;

namespace LupasReader.Views;

public partial class ComicEffectsPanel : UserControl
{
    public ComicEffectsPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ComicEffectsViewModel vm)
            {
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(ComicEffectsViewModel.IsSavePresetOpen) && vm.IsSavePresetOpen)
                        Dispatcher.UIThread.Post(() => { PresetNameBox.Focus(); PresetNameBox.SelectAll(); }, DispatcherPriority.Input);
                };
            }
        };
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
