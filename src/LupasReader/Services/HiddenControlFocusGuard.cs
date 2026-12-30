using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace LupasReader.Services;

/// <summary>
/// Evita que el foco del teclado quede atrapado en controles dentro de paneles flotantes,
/// diálogos o vistas que pasan a ser invisibles, devolviendo el foco a la vista activa.
/// </summary>
public static class HiddenControlFocusGuard
{
    private static int _registered;
    private static readonly ConditionalWeakTable<TopLevel, Action> CustomRestoreHandlers = new();

    public static void EnsureRegistered()
    {
        if (Interlocked.Exchange(ref _registered, 1) != 0)
            return;

        Visual.IsVisibleProperty.Changed.AddClassHandler<Visual>(OnVisualIsVisibleChanged);
    }

    public static void RegisterRestoreHandler(TopLevel topLevel, Action restoreFocus)
    {
        EnsureRegistered();
        CustomRestoreHandlers.AddOrUpdate(topLevel, restoreFocus);
    }

    public static bool IsFocusTrappedInHiddenControl(TopLevel? topLevel)
        => topLevel?.FocusManager?.GetFocusedElement() is Visual focused && !focused.IsEffectivelyVisible;

    public static void ClearIfHiddenAndRestore(TopLevel? topLevel)
    {
        if (topLevel?.FocusManager is not { } focusManager)
            return;

        if (focusManager.GetFocusedElement() is not Visual focused || focused.IsEffectivelyVisible)
            return;

        focusManager.ClearFocus();

        Dispatcher.UIThread.Post(() =>
        {
            if (!topLevel.IsEffectivelyVisible)
                return;

            if (focusManager.GetFocusedElement() is Visual cur && cur.IsEffectivelyVisible)
                return;

            if (CustomRestoreHandlers.TryGetValue(topLevel, out var restore))
                restore();
            else if (topLevel is Control c && c.Focusable && c.IsEffectivelyVisible)
                c.Focus();
        }, DispatcherPriority.Input);
    }

    private static void OnVisualIsVisibleChanged(Visual visual, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.NewValue is not false)
            return;

        ClearIfHiddenAndRestore(TopLevel.GetTopLevel(visual));
    }
}
