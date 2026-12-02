using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private DebuggerSessionsWindow? _debuggerSessionsWindow;

    private void OnDebuggerSessionsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel owner || !IsVisible) return;
        if (_debuggerSessionsWindow is { } existing)
        {
            existing.Activate();
            return;
        }

        var model = new DebuggerSessionsViewModel(owner);
        var window = new DebuggerSessionsWindow(model, OpenSessionAsync);
        _debuggerSessionsWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_debuggerSessionsWindow, window)) _debuggerSessionsWindow = null;
        };
        window.Show(this);

        async Task OpenSessionAsync(DebuggerSessionRow row, bool showStatement)
        {
            if (!ReferenceEquals(DataContext, owner) || _debuggerSessionsWindow is not { } active ||
                !ReferenceEquals(active.DataContext, model) || !model.ContainsCurrent(row)) return;
            if (row.Runspace is { } runspace)
            {
                var stop = row.Stop;
                owner.SelectedRunspace = runspace;
                if (!ReferenceEquals(owner.SelectedRunspace, runspace)) return;
                active.Close();
                ShowDebuggerPane();
                Activate();
                if (showStatement && stop is not null && ReferenceEquals(runspace.CurrentDebuggerStop, stop) &&
                    owner.ShowNextStatementCommand.CanExecute(null))
                    await owner.ShowNextStatementCommand.ExecuteAsync(null);
            }
            else if (row.PrivateDebugger is { } debugger)
            {
                active.Close();
                ShowOwnedScriptDebugger(debugger);
            }
        }
    }
}
