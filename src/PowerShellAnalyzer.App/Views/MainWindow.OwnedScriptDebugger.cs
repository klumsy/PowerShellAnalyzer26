using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private OwnedScriptDebuggerWindow? _ownedScriptDebuggerWindow;
    private Task _retiredOwnedDebuggerCleanup = Task.CompletedTask;

    private void RetireOwnedScriptDebugger(MainWindowViewModel? owner)
    {
        if (owner?.OwnedScriptDebugger is not null)
        {
            var retirement = owner.StopOwnedScriptDebuggerAsync();
            _retiredOwnedDebuggerCleanup = _retiredOwnedDebuggerCleanup.IsCompleted
                ? retirement
                : Task.WhenAll(_retiredOwnedDebuggerCleanup, retirement);
        }
    }

    private void OnStartOwnedScriptDebuggerClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel owner && owner.PrepareOwnedScriptDebugger() is { } debugger)
        {
            ShowOwnedScriptDebugger(debugger);
        }
    }

    private void OnShowOwnedScriptDebuggerClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { OwnedScriptDebugger: { } debugger })
        {
            ShowOwnedScriptDebugger(debugger);
        }
    }

    private void ShowOwnedScriptDebugger(OwnedScriptDebuggerViewModel debugger)
    {
        if (!IsVisible)
        {
            return;
        }
        if (_ownedScriptDebuggerWindow is not { } window || !ReferenceEquals(window.DataContext, debugger))
        {
            CloseOwnedScriptDebuggerWindow();
            window = new OwnedScriptDebuggerWindow
            {
                DataContext = debugger,
                SourceWorkbench = this,
                WatchSetPathPicker = _workspacePicker,
                PickLaunchDirectory = _workspacePicker.PickFolderAsync
            };
            _ownedScriptDebuggerWindow = window;
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_ownedScriptDebuggerWindow, window))
                {
                    _ownedScriptDebuggerWindow = null;
                }
            };
        }

        if (!window.IsVisible)
        {
            window.Show(this);
        }
        window.FocusPendingHostPromptOnShow();
        window.Activate();
    }

    private void CloseOwnedScriptDebuggerWindow()
    {
        var window = _ownedScriptDebuggerWindow;
        _ownedScriptDebuggerWindow = null;
        window?.ClosePermanently();
    }
}
