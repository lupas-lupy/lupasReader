using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace LupasReader.Controls;

/// <summary>
/// Botón de ancho completo pintado con el color seleccionado que abre un selector ColorView al pulsarse.
/// </summary>
public sealed class ColorSwatchButton : UserControl
{
    public static readonly StyledProperty<Color> SelectedColorProperty =
        AvaloniaProperty.Register<ColorSwatchButton, Color>(
            nameof(SelectedColor),
            Colors.White,
            defaultBindingMode: BindingMode.TwoWay);

    public Color SelectedColor
    {
        get => GetValue(SelectedColorProperty);
        set => SetValue(SelectedColorProperty, value);
    }

    private readonly Border _swatchBorder;
    private readonly TextBlock _hexLabel;
    private readonly ColorView _colorView;
    private bool _syncing;

    public ColorSwatchButton()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        Height = 30;

        _hexLabel = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        _swatchBorder = new Border
        {
            CornerRadius = new CornerRadius(5),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Child = _hexLabel
        };

        _colorView = new ColorView
        {
            IsAlphaEnabled = false,
            IsHexInputVisible = true
        };
        _colorView.ColorChanged += (_, e) =>
        {
            if (_syncing) return;
            _syncing = true;
            SelectedColor = e.NewColor;
            UpdateVisual(e.NewColor);
            _syncing = false;
        };
        _syncing = true;
        _colorView.Color = SelectedColor;
        _syncing = false;

        var flyout = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            Content = _colorView
        };

        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = _swatchBorder,
            Flyout = flyout
        };

        Content = button;
        UpdateVisual(SelectedColor);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SelectedColorProperty && !_syncing)
        {
            _syncing = true;
            var col = change.GetNewValue<Color>();
            _colorView.Color = col;
            UpdateVisual(col);
            _syncing = false;
        }
    }

    private void UpdateVisual(Color col)
    {
        _swatchBorder.Background = new SolidColorBrush(col);
        _hexLabel.Text = $"#{col.R:X2}{col.G:X2}{col.B:X2}";
        double luminance = (0.299 * col.R + 0.587 * col.G + 0.114 * col.B) / 255.0;
        _hexLabel.Foreground = luminance > 0.55 ? Brushes.Black : Brushes.White;
    }
}
