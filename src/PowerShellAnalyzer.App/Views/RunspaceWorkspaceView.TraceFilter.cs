using Avalonia.Input;
using Avalonia.Interactivity;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private void OnClearTraceFilterClick(object? sender, RoutedEventArgs e) => ClearTraceFilter();

    private void ClearTraceFilter()
    {
        TraceFilterInput.Focus(NavigationMethod.Tab);
        TraceFilterInput.Clear();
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
        if (TraceFilterInput.IsKeyboardFocusWithin && e.KeyModifiers == KeyModifiers.None)
        {
            if (e.Key == Key.Escape && !string.IsNullOrEmpty(TraceFilterInput.Text))
            {
                ClearTraceFilter();
                e.Handled = true;
            }
            else if (e.Key == Key.Down)
            {
                e.Handled = TraceResults.FocusVisibleTraceHit();
            }
        }
    }
}
