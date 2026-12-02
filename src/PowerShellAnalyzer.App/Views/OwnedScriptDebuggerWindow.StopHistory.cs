using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class OwnedScriptDebuggerWindow
{
    private DebuggerStopHistoryWindow? _stopHistoryWindow;

    internal MainWindow? SourceWorkbench { get; init; }

    private async void OnOwnedStopHistoryClick(object? sender, RoutedEventArgs e) => await ShowOwnedStopHistoryAsync();

    private async void OnOwnedBreakpointHitsClick(object? sender, RoutedEventArgs e) => await ShowOwnedStopHistoryAsync(showActiveBreakpointHits: true);

    private async Task ShowOwnedStopHistoryAsync(bool showActiveBreakpointHits = false)
    {
        if (_stopHistoryWindow is not null || !IsVisible || _debuggerOwner is not { CanBrowseStopHistory: true } debugger)
        {
            return;
        }
        long? stopId = showActiveBreakpointHits && debugger.HasActiveBreakpointHits ? debugger.StopId : null;
        if (showActiveBreakpointHits && stopId is null) return;

        var workbench = SourceWorkbench;
        var owner = workbench?.DataContext as MainWindowViewModel;
        // The child owns an immutable display snapshot, never a debugger invocation or evaluation context.
        var dialog = new DebuggerStopHistoryWindow
        {
            DataContext = new DebuggerStopHistoryViewModel(debugger.CaptureStopHistory(), "PRIVATE DEBUGGER / CAPTURES", stopId,
                owner?.CreateStopHistoryNavigator(() => IsVisible && ReferenceEquals(_debuggerOwner, debugger) &&
                    ReferenceEquals(workbench?.DataContext, owner) && ReferenceEquals(owner.OwnedScriptDebugger, debugger) &&
                    debugger.CanBrowseStopHistory))
        };
        _stopHistoryWindow = dialog;
        try
        {
            var activate = IsActive && dialog.ShowActivated;
            var closed = dialog.ShowDialog<WorkspaceSymbolNavigation?>(this);
            if (activate && dialog.IsVisible && !dialog.IsActive)
            {
                dialog.Activate();
            }
            if (await closed is { } target && owner is not null)
                workbench?.FocusStopHistorySource(owner, target);
        }
        finally
        {
            _stopHistoryWindow = null;
        }
    }
}
