using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class BreakpointsWindow
{
    private long _breakpointSelectionRevision;
    private bool _verifyingPrivateSource;
    private PrivateSourceTarget? _privateSourceTarget;

    private void ConfigurePrivateSourceVerification()
    {
        BreakpointGrid.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.Source, BreakpointGrid))
            {
                _breakpointSelectionRevision++;
            }
        };
        BreakpointGrid.AddHandler(KeyDownEvent, OnPrivateSourceMenuKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnPrivateSourceMenuKeyDown(object? sender, KeyEventArgs e)
    {
        if (BreakpointGrid.SelectedItems.Count == 1 && BreakpointMoreActions.IsEnabled && BreakpointGrid.IsKeyboardFocusWithin &&
            (e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift ||
             e.Key == Key.Apps && e.KeyModifiers == KeyModifiers.None))
        {
            e.Handled = true;
            BreakpointMoreActions.Flyout?.ShowAt(BreakpointMoreActions);
        }
    }

    private void OnBreakpointActionsOpening(object? sender, EventArgs e)
    {
        _privateSourceTarget = DataContext is MainWindowViewModel { SelectedRunspace: { } runspace } viewModel &&
            BreakpointGrid.SelectedItems.Count == 1 &&
            BreakpointGrid.SelectedItem is BreakpointViewModel { CanVerifyPrivateSource: true } row &&
            runspace.Breakpoints.Contains(row) && IsVisibleBreakpoint(row)
            ? new(viewModel, runspace, row, _breakpointSelectionRevision) : null;
        if (e is System.ComponentModel.CancelEventArgs cancel)
        {
            cancel.Cancel = _verifyingPrivateSource || _privateSourceTarget is null;
        }
    }

    private void OnBreakpointActionsClosed(object? sender, EventArgs e) => _privateSourceTarget = null;

    private async void OnVerifyPrivateSourceClick(object? sender, RoutedEventArgs e)
    {
        var target = _privateSourceTarget;
        if (_verifyingPrivateSource || BreakpointMoreActions.Flyout?.IsOpen != true || target is null || !IsCurrent(target))
        {
            return;
        }

        _verifyingPrivateSource = true;
        try
        {
            await target.Owner.VerifyPrivateBreakpointSourceAsync(target.Runspace, target.Row, () => IsCurrent(target));
        }
        finally
        {
            _verifyingPrivateSource = false;
        }
    }

    private bool IsCurrent(PrivateSourceTarget target) => IsVisible &&
        ReferenceEquals(DataContext, target.Owner) && ReferenceEquals(target.Owner.SelectedRunspace, target.Runspace) &&
        ReferenceEquals(BreakpointGrid.SelectedItem, target.Row) && target.Revision == _breakpointSelectionRevision &&
        IsVisibleBreakpoint(target.Row);

    private sealed record PrivateSourceTarget(MainWindowViewModel Owner, RunspaceTabViewModel Runspace,
        BreakpointViewModel Row, long Revision);
}
