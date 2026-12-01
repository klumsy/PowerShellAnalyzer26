using Avalonia.Input;
using Avalonia.Interactivity;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private void OnClearTraceFilterClick(object? sender, RoutedEventArgs e)
    {
        TraceFilterInput.Clear();
        TraceFilterInput.Focus(NavigationMethod.Tab);
    }

    internal bool TryFocusTraceFilter()
    {
        if (!TraceFilterControls.IsEffectivelyVisible ||
            !(TraceFilterControls.IsKeyboardFocusWithin || TraceResults.IsKeyboardFocusWithin || TraceResultsToggle.IsFocused) ||
            !TraceFilterInput.Focus(NavigationMethod.Tab))
        {
            return false;
        }

        TraceFilterInput.SelectAll();
        return true;
    }

    private void OnTraceFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (TraceFilterInput.IsFocused && e.KeyModifiers == KeyModifiers.None)
        {
            if (e.Key == Key.Escape && !string.IsNullOrEmpty(TraceFilterInput.Text))
            {
                TraceFilterInput.Clear();
                e.Handled = true;
            }
            else if (e.Key == Key.Down)
            {
                e.Handled = TraceResults.FocusVisibleTraceHit();
            }
        }
    }
}
