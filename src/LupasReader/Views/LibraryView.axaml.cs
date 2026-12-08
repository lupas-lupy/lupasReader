using Avalonia.Controls;
using Avalonia.Input;
using LupasReader.ViewModels;

namespace LupasReader.Views;

public partial class LibraryView : UserControl
{
    public LibraryView()
    {
        InitializeComponent();
    }

    private void Card_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Border { DataContext: LibraryCardViewModel card } &&
            e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            card.OpenCommand.Execute(null);
        }
    }
}
