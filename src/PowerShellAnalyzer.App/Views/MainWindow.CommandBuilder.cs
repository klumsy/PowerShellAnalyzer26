using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private CommandBuilderWindow? _commandBuilderWindow;

    private static bool CanBuildCommand(RunspaceTabViewModel? runspace) => runspace is
    {
        IsRetired: false, IsBusy: false, IsDebuggerStopped: false, IsStartingProfile: false,
        CurrentDebuggerStop: null, PendingHostPrompt: null
    };

    private async void OnCommandBuilderClick(object? sender, RoutedEventArgs e)
    {
        if (!IsVisible || _commandHistoryWindow is not null || _historyScriptBuilder is not null || _commandHistorySettings is not null ||
            _commandBuilderWindow is not null || DataContext is not MainWindowViewModel { SelectedRunspace: { } runspace } owner ||
            !CanBuildCommand(runspace))
            return;

        var origin = FocusManager?.GetFocusedElement();
        var execution = runspace.LatestExecutionRequestId;
        var revision = runspace.CommandTextRevision;
        var debugContext = runspace.DebuggerCommandContextVersion;
        var canLoad = runspace.CommandText.Length == 0;
        RunspaceWorkspace.DismissCommandEntryAssist();
        var window = new CommandBuilderWindow
        {
            DataContext = new CommandBuilderViewModel(runspace.Name),
            CanReplaceCommand = canLoad,
            IsContextCurrent = IsContextCurrent,
            ReadSignature = (name, token) => runspace.Session.GetCommandSignatureHelpAsync(name + " ", name.Length + 1, token)
        };
        _commandBuilderWindow = window;
        var result = await window.ShowDialog<CommandBuilderResult?>(this);
        if (!ReferenceEquals(_commandBuilderWindow, window)) return;
        _commandBuilderWindow = null;
        if (!IsOwnerCurrent()) return;

        DocumentTabViewModel? document = null;
        var loaded = false;
        if (result is not null)
        {
            if (!IsContextCurrent())
                owner.StatusText = "The command context changed. Open Build Command again.";
            else if (result.OpenScript)
                document = owner.CreateUntitledDraft(runspace, result.Text + Environment.NewLine);
            else if (canLoad && runspace.CommandText.Length == 0)
            {
                runspace.CommandText = result.Text;
                runspace.CommandCaretIndex = result.Text.Length;
                owner.StatusText = "Command draft loaded. Press Enter to run.";
                loaded = true;
            }
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (_commandBuilderWindow is not null || !IsOwnerCurrent()) return;
            if (document is not null && ReferenceEquals(owner.SelectedDocument, document))
                DocumentArea.FocusActiveEditor();
            else if (loaded)
                RunspaceWorkspace.FocusRecalledCommand();
            else if (document is null && (origin is not Control { IsEffectivelyVisible: true } control ||
                GetTopLevel(control) != this || !control.Focus()))
                RunspaceWorkspace.FocusCommandEntry();
        }, DispatcherPriority.Loaded);

        bool IsOwnerCurrent() => IsVisible && ReferenceEquals(DataContext, owner) &&
            ReferenceEquals(owner.SelectedRunspace, runspace) && !runspace.IsRetired;
        bool IsContextCurrent() => IsOwnerCurrent() && CanBuildCommand(runspace) &&
            runspace.LatestExecutionRequestId == execution && runspace.CommandTextRevision == revision &&
            runspace.DebuggerCommandContextVersion == debugContext;
    }

    private void CloseCommandBuilder()
    {
        var window = _commandBuilderWindow;
        _commandBuilderWindow = null;
        window?.Close();
    }
}
