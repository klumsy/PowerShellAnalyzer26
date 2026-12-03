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
            if (stop is null || !ReferenceEquals(stop, GetPausedSignatureStop(runspace))) return Task.FromResult<CommandSignatureHelp?>(null);
            return runspace.SelectedCallStackFrame is { Index: > 0, FrameInfo: { } caller }
                ? runspace.Session.GetPausedCallerSignatureHelpAsync(stop, caller, text, caret, openingOnly: false, cancellationToken)
                : runspace.Session.GetPausedCommandSignatureHelpAsync(stop, text, caret, cancellationToken);
        }

        return runspace.IsBusy || stop is not null
            ? Task.FromResult<CommandSignatureHelp?>(null)
            : runspace.Session.GetCommandSignatureHelpAsync(text, caret, cancellationToken);
    }

    internal static DebugStopInfo? GetPausedSignatureStop(RunspaceTabViewModel runspace) => runspace is
    {
        IsDebuggerStopped: true, IsWatchResumePending: false, IsApplyingDebuggerStop: false,
        CurrentDebuggerStop: { IsAttachedRunspace: false, ActiveFrameIndex: 0 } stop,
        SelectedCallStackFrame: { FrameInfo: { HasVerifiedLocalScope: true, IsHostInfrastructure: false } frame }
    } && (frame.Index == 0 || !stop.WasOwnedScriptBreakpoint) ? stop : null;
}
