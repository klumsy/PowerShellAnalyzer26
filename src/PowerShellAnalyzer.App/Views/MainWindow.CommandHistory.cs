using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private CommandHistoryWindow? _commandHistoryWindow;

    private async void OnCommandHistoryClick(object? sender, RoutedEventArgs e) => await ShowCommandHistoryAsync();

    private async Task ShowCommandHistoryAsync()
    {
        if (!IsVisible || DataContext is not MainWindowViewModel { SelectedRunspace: { IsRetired: false } runspace } model)
            return;
        if (_commandHistoryWindow is { } existing)
        {
            existing.Activate();
            return;
        }

        var origin = FocusManager?.GetFocusedElement();
        var draftRevision = runspace.CommandTextRevision;
        var debugContext = runspace.DebuggerCommandContextVersion;
        var frame = runspace.SelectedCallStackFrame;
        var stop = runspace.CurrentDebuggerStop;
        RunspaceWorkspace.DismissCommandEntryAssist();
        var picker = new CommandHistoryPickerViewModel(runspace.Name, runspace.CaptureCommandHistory());
        var window = new CommandHistoryWindow { DataContext = picker };
        _commandHistoryWindow = window;
        var selected = await window.ShowDialog<CommandHistoryEntry?>(this);
        if (!ReferenceEquals(_commandHistoryWindow, window)) return;
        _commandHistoryWindow = null;
        if (!IsOwnerCurrent()) return;

        var recalled = false;
        if (selected is not null)
        {
            recalled = draftRevision == runspace.CommandTextRevision && debugContext == runspace.DebuggerCommandContextVersion &&
                ReferenceEquals(stop, runspace.CurrentDebuggerStop) && ReferenceEquals(frame, runspace.SelectedCallStackFrame) &&
                runspace.TryRecallCommand(selected);
            if (!recalled) model.StatusText = "The command, history, or debugger context changed. Open Command History again.";
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (_commandHistoryWindow is not null || !IsOwnerCurrent()) return;
            if (recalled)
                RunspaceWorkspace.FocusRecalledCommand();
            else if (origin is not Control { IsEffectivelyVisible: true } control || GetTopLevel(control) != this || !control.Focus())
                RunspaceWorkspace.FocusCommandEntry();
        }, DispatcherPriority.Loaded);

        bool IsOwnerCurrent() => IsVisible && ReferenceEquals(DataContext, model) &&
            ReferenceEquals(model.SelectedRunspace, runspace) && !runspace.IsRetired;
    }

    private void CloseCommandHistory()
    {
        var window = _commandHistoryWindow;
        _commandHistoryWindow = null;
        window?.Close();
    }
}
