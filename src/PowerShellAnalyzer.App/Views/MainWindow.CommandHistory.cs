using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private CommandHistoryWindow? _commandHistoryWindow;
    private HistoryScriptBuilderWindow? _historyScriptBuilder;
    private CommandHistorySettingsWindow? _commandHistorySettings;

    private async void OnCommandHistoryClick(object? sender, RoutedEventArgs e) => await ShowCommandHistoryAsync();

    private void OnQuickCommandHistoryClick(object? sender, RoutedEventArgs e)
    {
        if (IsVisible && _commandHistoryWindow is null && _commandHistorySettings is null &&
            _historyScriptBuilder is null && _commandBuilderWindow is null)
            RunspaceWorkspace.OpenQuickCommandHistory();
    }

    private async void OnCommandHistorySettingsClick(object? sender, RoutedEventArgs e)
    {
        if (!IsVisible || _commandHistorySettings is not null || _commandHistoryWindow is not null || _historyScriptBuilder is not null ||
            _commandBuilderWindow is not null ||
            DataContext is not MainWindowViewModel { CanManageSavedCommandHistory: true } owner) return;
        RunspaceWorkspace.DismissCommandEntryAssist();
        var dialog = new CommandHistorySettingsWindow(owner.SavedHistory);
        _commandHistorySettings = dialog;
        try
        {
            if (await dialog.ShowDialog<CommandHistorySettingsWindow.Settings?>(this) is { } settings &&
                IsVisible && ReferenceEquals(DataContext, owner))
                await owner.UpdateSavedHistorySettingsAsync(settings.Enabled, settings.Clear);
        }
        finally { if (ReferenceEquals(_commandHistorySettings, dialog)) _commandHistorySettings = null; }
    }

    private async void OnHistoryScriptBuilderClick(object? sender, RoutedEventArgs e)
    {
        if (!IsVisible || DataContext is not MainWindowViewModel { SelectedRunspace: { IsRetired: false } runspace } owner ||
            _commandHistoryWindow is not null || _historyScriptBuilder is not null || _commandBuilderWindow is not null || _commandHistorySettings is not null)
            return;

        var origin = FocusManager?.GetFocusedElement();
        RunspaceWorkspace.DismissCommandEntryAssist();
        var window = new HistoryScriptBuilderWindow { DataContext = new HistoryScriptBuilderViewModel(runspace) };
        _historyScriptBuilder = window;
        var text = await window.ShowDialog<string?>(this);
        if (!ReferenceEquals(_historyScriptBuilder, window))
            return;

        _historyScriptBuilder = null;
        if (!IsOwnerCurrent())
            return;
        var draft = text is not null ? owner.CreateUntitledDraft(runspace, text) : null;
        Dispatcher.UIThread.Post(() =>
        {
            if (_historyScriptBuilder is not null || _commandHistoryWindow is not null || !IsOwnerCurrent())
                return;
            if (draft is not null && ReferenceEquals(owner.SelectedDocument, draft))
                DocumentArea.FocusActiveEditor();
            else if (draft is null && (origin is not Control { IsEffectivelyVisible: true } control || GetTopLevel(control) != this || !control.Focus()))
                RunspaceWorkspace.FocusCommandEntry();
        }, DispatcherPriority.Loaded);

        bool IsOwnerCurrent() => IsVisible && ReferenceEquals(DataContext, owner) &&
            ReferenceEquals(owner.SelectedRunspace, runspace) && !runspace.IsRetired;
    }

    private async Task ShowCommandHistoryAsync()
    {
        if (!IsVisible || _historyScriptBuilder is not null || _commandBuilderWindow is not null || _commandHistorySettings is not null ||
            DataContext is not MainWindowViewModel { SelectedRunspace: { IsRetired: false } runspace } model)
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
        var picker = new CommandHistoryPickerViewModel(runspace.Name, runspace.CaptureCommandHistory(), model.SavedHistory.Commands);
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
                (selected.Saved is { } saved ? model.TryRecallSavedCommand(runspace, saved) : runspace.TryRecallCommand(selected));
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
        var builder = _historyScriptBuilder;
        _historyScriptBuilder = null;
        builder?.Close();
        var settings = _commandHistorySettings;
        _commandHistorySettings = null;
        settings?.Close();
    }
}
