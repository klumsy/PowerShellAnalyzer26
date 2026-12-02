using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class OwnedScriptDebuggerWindow
{
    private DebuggerStopHistoryWindow? _stopHistoryWindow;

    private async void OnOwnedStopHistoryClick(object? sender, RoutedEventArgs e)
    {
        if (_stopHistoryWindow is not null || !IsVisible || _debuggerOwner is not { CanBrowseStopHistory: true } debugger)
        {
            return;
        }

        // The child owns an immutable display snapshot, never a debugger invocation or evaluation context.
        var dialog = new DebuggerStopHistoryWindow
        {
            DataContext = new DebuggerStopHistoryViewModel(debugger.CaptureStopHistory(), "PRIVATE DEBUGGER / CAPTURES")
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
