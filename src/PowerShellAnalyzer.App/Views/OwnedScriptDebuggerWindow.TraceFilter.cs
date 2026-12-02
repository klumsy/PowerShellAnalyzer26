using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class OwnedScriptDebuggerWindow
{
    private bool _bindingOwnedTraceHits;

    private void BindOwnedTraceHits()
    {
        // Rebinding may change DataGrid currency. Only a user selection may replace the captured target.
        _bindingOwnedTraceHits = true;
        try
        {
            var hits = _debuggerOwner?.VisibleTraceCaptures;
            if (!ReferenceEquals(OwnedDebugTraceHits.ItemsSource, hits))
            {
                OwnedDebugTraceHits.ItemsSource = hits;
            }

            var selected = _debuggerOwner?.SelectedTraceCapture;
            if (!ReferenceEquals(OwnedDebugTraceHits.SelectedItem, selected))
            {
                OwnedDebugTraceHits.SelectedItem = selected;
            }
        }
        finally
        {
            _bindingOwnedTraceHits = false;
        }
    }

    private void OnOwnedTraceSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_bindingOwnedTraceHits && _debuggerOwner is { IsTracePaneOpen: true } debugger &&
            ReferenceEquals(DataContext, debugger) && ReferenceEquals(OwnedDebugTraceHits.ItemsSource, debugger.VisibleTraceCaptures) &&
            OwnedDebugTraceHits.SelectedItem is TracepointHitViewModel capture)
        {
            debugger.SelectedTraceCapture = capture;
        }
    }

    private void OnOwnedTraceClearClick(object? sender, RoutedEventArgs e) => ClearOwnedTraceFilter();

    private void ClearOwnedTraceFilter()
    {
        OwnedDebugTraceFilter.Focus(NavigationMethod.Tab);
        OwnedDebugTraceFilter.Clear();
    }

    private void OnOwnedTraceKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || !OwnedDebugTraceFilterControls.IsEffectivelyVisible || _debuggerOwner is not { IsTracePaneOpen: true } debugger)
        {
            return;
        }

        if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta &&
            (OwnedDebugTraceFilterControls.IsKeyboardFocusWithin || OwnedDebugTraceToggle.IsFocused ||
             OwnedDebugTraceHits.IsKeyboardFocusWithin || OwnedDebugTraceValues.IsKeyboardFocusWithin))
        {
            e.Handled = OwnedDebugTraceFilter.Focus(NavigationMethod.Tab);
            if (e.Handled)
            {
                OwnedDebugTraceFilter.SelectAll();
            }
        }
        else if (OwnedDebugTraceFilter.IsKeyboardFocusWithin && e.KeyModifiers == KeyModifiers.None)
        {
            if (e.Key == Key.Escape && !string.IsNullOrEmpty(OwnedDebugTraceFilter.Text))
            {
                ClearOwnedTraceFilter();
                e.Handled = true;
            }
            else if (e.Key == Key.Down && debugger.VisibleTraceCaptures.FirstOrDefault() is { } first)
            {
                var selected = debugger.SelectedTraceCapture ?? first;
                e.Handled = OwnedDebugTraceHits.Focus(NavigationMethod.Tab);
                if (e.Handled)
                {
                    OwnedDebugTraceHits.SelectedItem = selected;
                    OwnedDebugTraceHits.ScrollIntoView(selected, column: null);
                }
            }
        }
    }
}
