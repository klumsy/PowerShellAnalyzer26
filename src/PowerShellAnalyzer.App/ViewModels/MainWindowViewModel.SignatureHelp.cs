using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private RunspaceTabViewModel? _commandSignatureCompletionOwner;

    internal void BeginCommandSignatureHelp(RunspaceTabViewModel runspace)
    {
        _commandSignatureCompletionOwner = runspace;
        InvalidateCommandSuggestions(runspace);
    }

    internal void EndCommandSignatureHelp(RunspaceTabViewModel runspace)
    {
        if (ReferenceEquals(_commandSignatureCompletionOwner, runspace))
        {
            _commandSignatureCompletionOwner = null;
        }
    }

    internal Task<CommandSignatureHelp?> GetSignatureHelpAsync(
        RunspaceTabViewModel runspace, string text, int caret, DebugStopInfo? stop, CancellationToken cancellationToken)
    {
        if (_isDisposing || !ReferenceEquals(SelectedRunspace, runspace) || string.IsNullOrWhiteSpace(text))
        {
            return Task.FromResult<CommandSignatureHelp?>(null);
        }

        if (runspace.IsDebuggerStopped)
        {
            return stop is not null && ReferenceEquals(stop, GetPausedSignatureStop(runspace))
                ? runspace.Session.GetPausedCommandSignatureHelpAsync(stop, text, caret, cancellationToken)
                : Task.FromResult<CommandSignatureHelp?>(null);
        }

        return runspace.IsBusy || stop is not null
            ? Task.FromResult<CommandSignatureHelp?>(null)
            : runspace.Session.GetCommandSignatureHelpAsync(text, caret, cancellationToken);
    }

    internal static DebugStopInfo? GetPausedSignatureStop(RunspaceTabViewModel runspace) => runspace is
    {
        IsDebuggerStopped: true, IsWatchResumePending: false, IsApplyingDebuggerStop: false,
        CurrentDebuggerStop: { IsAttachedRunspace: false, ActiveFrameIndex: 0 } stop,
        SelectedCallStackFrame: { Index: 0, FrameInfo.HasVerifiedLocalScope: true }
    } ? stop : null;
}
