using Avalonia;
using Avalonia.Controls;

namespace LupasReader.Views;

public partial class TtsSettingsContent : UserControl
{
    public static readonly StyledProperty<bool> ShowPlaybackOptionsProperty =
        AvaloniaProperty.Register<TtsSettingsContent, bool>(nameof(ShowPlaybackOptions), defaultValue: true);

    public bool ShowPlaybackOptions
    {
        get => GetValue(ShowPlaybackOptionsProperty);
        set => SetValue(ShowPlaybackOptionsProperty, value);
    }

    public TtsSettingsContent()
    {
        InitializeComponent();
    }
}
