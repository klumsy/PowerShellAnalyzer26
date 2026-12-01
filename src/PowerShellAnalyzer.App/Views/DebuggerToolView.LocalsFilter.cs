using Avalonia.Controls;
using Avalonia.Input;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerToolView
{
    internal bool TryFocusDebuggerLocalFilter()
    {
        if (!DebuggerLocalsSection.IsKeyboardFocusWithin || GetLocalsFilterOwner() is not { } runspace)
        {
            return false;
        }

        runspace.IsDebuggerLocalsExpanded = true;
        if (!ReferenceEquals(GetLocalsFilterOwner(), runspace) || !DebuggerLocalFilterBox.Focus(NavigationMethod.Tab))
        {
            return false;
        }

        DebuggerLocalFilterBox.SelectAll();
        return true;
    }

    private RunspaceTabViewModel? GetLocalsFilterOwner() => IsEffectivelyVisible &&
        _owner?.SelectedRunspace is { IsDebuggerStopped: true, IsApplyingDebuggerStop: false, IsWatchResumePending: false,
            IsApplyingDebuggerLocalProjection: false, CurrentDebuggerStop: not null } runspace &&
        ReferenceEquals(DebuggerLocalsList.ItemsSource, runspace.DebuggerLocalRows)
            ? runspace : null;

    private void OnDebuggerLocalFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || !DebuggerLocalFilterBox.IsFocused ||
            GetLocalsFilterOwner() is not { } runspace)
        {
            return;
        }

        if (e.Key == Key.Escape && DebuggerLocalFilterBox.Text is { Length: > 0 })
        {
            DebuggerLocalFilterBox.Clear();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && DebuggerLocalsList.IsEffectivelyVisible &&
            (runspace.SelectedDebuggerLocal ?? DebuggerLocalsList.CollectionView?.OfType<DebuggerVariableViewModel>().FirstOrDefault())
                is { } local && runspace.DebuggerLocalRows.Contains(local))
        {
            var stop = runspace.CurrentDebuggerStop;
            var frame = runspace.SelectedCallStackFrame;
            if (!DebuggerLocalsList.Focus(NavigationMethod.Tab))
            {
                return;
            }

            if (ReferenceEquals(GetLocalsFilterOwner(), runspace) && ReferenceEquals(runspace.CurrentDebuggerStop, stop) &&
                ReferenceEquals(runspace.SelectedCallStackFrame, frame) && runspace.DebuggerLocalRows.Contains(local))
            {
                DebuggerLocalsList.SetCurrentValue(DataGrid.SelectedItemProperty, local);
                if (ReferenceEquals(DebuggerLocalsList.SelectedItem, local) && ReferenceEquals(runspace.SelectedDebuggerLocal, local))
                {
                    DebuggerLocalsList.ScrollIntoView(local, column: null);
                }
            }
            e.Handled = true;
        }
    }
}
