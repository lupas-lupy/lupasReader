using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using LupasReader.Services;
using Xunit;

namespace LupasReader.Tests;

public sealed class HiddenFocusGuardTests
{
    [AvaloniaFact]
    public void HidingFloatingPanel_ClearsSliderFocusImmediatelyAndRestoresActiveView()
    {
        var activeView = new Border { Focusable = true, Width = 200, Height = 200 };
        var slider = new Slider { Minimum = 0, Maximum = 10, Value = 5, Focusable = true };
        var floatingPanel = new Panel { Children = { slider }, IsVisible = true };
        var root = new Grid { Children = { activeView, floatingPanel } };
        var window = new Window { Content = root, Width = 400, Height = 300 };

        HiddenControlFocusGuard.RegisterRestoreHandler(window, () => activeView.Focus());
        window.Show();
        Dispatcher.UIThread.RunJobs();

        slider.Focus();
        Dispatcher.UIThread.RunJobs();
        Assert.Same(slider, window.FocusManager?.GetFocusedElement());

        // Ocultar el panel flotante debe limpiar el foco del slider de forma síncrona.
        floatingPanel.IsVisible = false;
        Assert.NotSame(slider, window.FocusManager?.GetFocusedElement());

        // Al procesar el dispatcher, el foco vuelve a la vista activa.
        Dispatcher.UIThread.RunJobs();
        Assert.Same(activeView, window.FocusManager?.GetFocusedElement());

        // Enviar teclas izquierda/derecha/AvPág no debe modificar el slider oculto.
        foreach (var key in new[] { Key.Right, Key.Left, Key.PageDown, Key.PageUp })
        {
            var args = new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = key
            };
            (window.FocusManager?.GetFocusedElement() as InputElement)?.RaiseEvent(args);
        }

        Assert.Equal(5, slider.Value);
        window.Close();
    }

    [AvaloniaFact]
    public void SwitchingVisibilityBetweenViews_MovesFocusToNewVisibleView()
    {
        var textBoxA = new TextBox { Text = "hello", Focusable = true };
        var viewA = new Panel { Children = { textBoxA }, IsVisible = true };
        var viewB = new Border { Focusable = true, IsVisible = false };
        var root = new Grid { Children = { viewA, viewB } };
        var window = new Window { Content = root, Width = 400, Height = 300 };

        HiddenControlFocusGuard.RegisterRestoreHandler(window, () =>
        {
            if (viewB.IsEffectivelyVisible)
                viewB.Focus();
            else if (viewA.IsEffectivelyVisible)
                viewA.Focus();
        });

        window.Show();
        Dispatcher.UIThread.RunJobs();

        textBoxA.Focus();
        Dispatcher.UIThread.RunJobs();
        Assert.Same(textBoxA, window.FocusManager?.GetFocusedElement());

        viewA.IsVisible = false;
        viewB.IsVisible = true;
        Dispatcher.UIThread.RunJobs();

        Assert.NotSame(textBoxA, window.FocusManager?.GetFocusedElement());
        Assert.Same(viewB, window.FocusManager?.GetFocusedElement());
        window.Close();
    }

    [AvaloniaFact]
    public void HidingFloatingPanel_RespectsNewlyFocusedVisibleDialog()
    {
        var activeView = new Border { Focusable = true };
        var sliderA = new Slider { Minimum = 0, Maximum = 10, Value = 3, Focusable = true };
        var panelA = new Panel { Children = { sliderA }, IsVisible = true };
        var textBoxB = new TextBox { Text = "dialog", Focusable = true };
        var panelB = new Panel { Children = { textBoxB }, IsVisible = false };
        var root = new Grid { Children = { activeView, panelA, panelB } };
        var window = new Window { Content = root, Width = 400, Height = 300 };

        HiddenControlFocusGuard.RegisterRestoreHandler(window, () => activeView.Focus());
        window.Show();
        Dispatcher.UIThread.RunJobs();

        sliderA.Focus();
        Dispatcher.UIThread.RunJobs();
        Assert.Same(sliderA, window.FocusManager?.GetFocusedElement());

        panelA.IsVisible = false;
        panelB.IsVisible = true;
        textBoxB.Focus();
        Dispatcher.UIThread.RunJobs();

        Assert.Same(textBoxB, window.FocusManager?.GetFocusedElement());
        window.Close();
    }
}
