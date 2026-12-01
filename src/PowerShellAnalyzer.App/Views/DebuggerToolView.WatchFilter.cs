using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerToolView
{
    internal bool TryFocusWatchFilter() =>
        DebuggerWatchSection.IsKeyboardFocusWithin && OpenWatchFilter();

    private void OnWatchFilterClick(object? sender, RoutedEventArgs e)
    {
        if (_watchRunspace is { IsWatchFilterOpen: true, IsDebuggerWatchExpanded: true } runspace)
        {
            runspace.IsWatchFilterOpen = false;
            WatchFilterButton.Focus(NavigationMethod.Tab);
        }
        else
        {
            OpenWatchFilter();
        }
    }

    private bool OpenWatchFilter()
    {
        if (_watchRunspace is not { } runspace || !IsEffectivelyVisible ||
            !ReferenceEquals(runspace, _owner?.SelectedRunspace))
        {
            return false;
        }

        runspace.IsDebuggerWatchExpanded = true;
        runspace.IsWatchFilterOpen = true;
        WatchFilterInput.Focus(NavigationMethod.Tab);
        WatchFilterInput.SelectAll();
        return true;
    }

    private void OnWatchFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || _watchRunspace is not { } runspace ||
            !ReferenceEquals(runspace, _owner?.SelectedRunspace))
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (WatchFilterInput.Text is { Length: > 0 })
            {
                WatchFilterInput.Clear();
            }
            else
            {
                runspace.IsWatchFilterOpen = false;
                WatchFilterButton.Focus(NavigationMethod.Tab);
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Down && WatchList.IsEffectivelyVisible &&
            ReferenceEquals(WatchList.ItemsSource, runspace.VisibleWatchEntries) &&
            (runspace.SelectedVisibleWatchEntry ?? runspace.VisibleWatchEntries.FirstOrDefault()) is { } entry)
        {
            runspace.SelectedWatchEntry = entry;
            WatchList.ScrollIntoView(entry, column: null);
            WatchList.Focus(NavigationMethod.Tab);
            e.Handled = true;
        }
    }
}
