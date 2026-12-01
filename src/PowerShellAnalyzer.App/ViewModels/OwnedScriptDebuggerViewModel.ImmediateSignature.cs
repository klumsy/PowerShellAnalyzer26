using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class OwnedScriptDebuggerViewModel
{
    private CancellationTokenSource? _immediateSignature;

    internal ImmediateSignatureScope? CaptureImmediateSignatureScope() =>
        CanResume && PendingHostPrompt is null && IsImmediatePaneOpen && GetWatchContext() is { } current
            ? new(current.Invocation, current.Frame, current.Revision) : null;

    internal bool OwnsImmediateSignatureScope(ImmediateSignatureScope scope) =>
        IsImmediatePaneOpen && PendingHostPrompt is null && !_restartPending && !_actionPending && !_watchBusy &&
        _immediateCompletion is null && _immediateEvaluation is null && GetWatchContext() is { } current &&
        ReferenceEquals(scope.Invocation, current.Invocation) && ReferenceEquals(scope.Frame, current.Frame) &&
        scope.FrameRevision == current.Revision;

    internal async Task<CommandSignatureHelp?> QueryImmediateSignatureAsync(ImmediateSignatureScope scope, string draft, int caret,
        CancellationToken cancellationToken)
    {
        if (!CanResume || !OwnsImmediateSignatureScope(scope) || draft != ImmediateDraft ||
            string.IsNullOrWhiteSpace(draft) || (uint)caret > (uint)draft.Length)
        {
            return null;
        }

        var revision = _immediateDraftRevision;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token, cancellationToken);
        _immediateSignature = request;
        Publish();
        try
        {
            var help = await scope.Invocation.GetConsoleSignatureAsync(scope.Frame.StopId, scope.Frame.Index, draft, caret, request.Token);
            return !request.IsCancellationRequested && revision == _immediateDraftRevision && OwnsImmediateSignatureScope(scope)
                ? help : null;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            _immediateSignature = null;
            if (!_closing)
            {
                Publish();
            }
        }
    }

    internal sealed record ImmediateSignatureScope(IOwnedScriptDebugInvocation Invocation, Frame Frame, long FrameRevision);
}
