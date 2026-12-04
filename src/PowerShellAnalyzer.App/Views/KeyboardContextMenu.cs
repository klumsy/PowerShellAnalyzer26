using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace PowerShellAnalyzer.App.Views;

internal static class KeyboardContextMenu
{
    internal static void Attach(Control surface, Func<Control, Action?> capture)
    {
        (Key Key, Control Origin, Action Open)? pending = null;
        surface.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key is not (Key.F10 or Key.Apps)) return;
            pending = null;
            if (e is not ({ Key: Key.F10, KeyModifiers: KeyModifiers.Shift } or
                           { Key: Key.Apps, KeyModifiers: KeyModifiers.None }) ||
                !surface.IsKeyboardFocusWithin || e.Source is not Control origin || capture(origin) is not { } open)
                return;

            pending = (e.Key, origin, open);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        surface.AddHandler(InputElement.LostFocusEvent, (_, _) => pending = null, RoutingStrategies.Bubble);
        surface.DetachedFromVisualTree += (_, _) => pending = null;
        surface.AddHandler(InputElement.KeyUpEvent, (_, e) =>
        {
            if (pending is not { } gesture || gesture.Key != e.Key) return;
            pending = null;
            // The popup must not receive the opening key's release. Shift can already be up.
            e.Handled = true;
            if (surface.IsEffectivelyVisible && surface.IsKeyboardFocusWithin && ReferenceEquals(e.Source, gesture.Origin))
                gesture.Open();
        }, RoutingStrategies.Tunnel);
    }
}
