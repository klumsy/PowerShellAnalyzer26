using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class OwnedScriptDebuggerWindow
{
    private DebuggerStopHistoryWindow? _stopHistoryWindow;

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

        // The child owns an immutable display snapshot, never a debugger invocation or evaluation context.
        var dialog = new DebuggerStopHistoryWindow
        {
            DataContext = new DebuggerStopHistoryViewModel(debugger.CaptureStopHistory(), "PRIVATE DEBUGGER / CAPTURES", stopId)
        };
        _stopHistoryWindow = dialog;
        try
        {
            var activate = IsActive && dialog.ShowActivated;
            var closed = dialog.ShowDialog(this);
            if (activate && dialog.IsVisible && !dialog.IsActive)
            {
                dialog.Activate();
            }
            await closed;
        }
        finally
        {
            _stopHistoryWindow = null;
        }
    }
}
