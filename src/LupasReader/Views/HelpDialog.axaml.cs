using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace LupasReader.Views;

public partial class HelpDialog : UserControl
{
    public HelpDialog()
    {
        InitializeComponent();
    }

    private void WebsiteLink_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://reader.lupasfreeware.org/")
            {
                UseShellExecute = true
            });
        }
        catch { }
    }
}
