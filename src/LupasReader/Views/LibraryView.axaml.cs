using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LupasReader.ViewModels;

namespace LupasReader.Views;

public partial class LibraryView : UserControl
{
    public LibraryView()
    {
        InitializeComponent();
        AddHandler(PointerWheelChangedEvent, OnLibraryPointerWheelChanged, RoutingStrategies.Tunnel);
    }

    private void OnLibraryPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        if (DataContext is not MainWindowViewModel vm || vm.Library.IsEmpty) return;
        if (Math.Abs(e.Delta.Y) < double.Epsilon) return;

        vm.Library.StepCardScale(e.Delta.Y > 0 ? 1 : -1);
        e.Handled = true;
    }

    private void Card_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Border { DataContext: LibraryCardViewModel card } &&
            e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            card.OpenCommand.Execute(null);
        }
    }

    private void MetadataBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            vm.Library.CloseMetadataCommand.Execute(null);
    }
}
