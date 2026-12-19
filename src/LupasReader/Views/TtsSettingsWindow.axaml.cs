using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace LupasReader.Views;

public partial class TtsSettingsWindow : Window
{
    public TtsSettingsWindow()
    {
        InitializeComponent();
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
