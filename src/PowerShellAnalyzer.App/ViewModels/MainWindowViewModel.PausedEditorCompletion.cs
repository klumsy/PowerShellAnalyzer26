using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal PausedEditorCompletionContext? CapturePausedEditorCompletion(DocumentTabViewModel document, string editorText)
    {
        if (!ReferenceEquals(SelectedDocument, document) || document.SourcePath is not { } path ||
            SelectedRunspace is not
            {
                IsDebuggerStopped: true, IsApplyingDebuggerStop: false, IsWatchResumePending: false,
                PendingDebuggerCommand: null, CurrentDebuggerStop:
                { StopId: > 0, ActiveFrameIndex: 0, IsAttachedRunspace: false, WasOwnedScriptBreakpoint: false } stop,
                SelectedCallStackFrame: { FrameInfo:
                    { HasVerifiedLocalScope: true, IsHostInfrastructure: false, DataTips: { } source } } frame
            } runspace ||
            (frame.Index == 0 && !PathsEqual(path, stop.ScriptPath)) || !PathsEqual(path, frame.FrameInfo.ScriptPath) ||
            !string.Equals(document.Text, editorText, StringComparison.Ordinal))
        {
            return null;
        }

        // Member completion can call configured completers; command names and parameters use loaded metadata.
        runspace.InvalidateDebuggerCommandContext();
        var context = new PausedEditorCompletionContext(runspace, stop, frame, source, document, editorText,
            document.TextRevision, document.SourcePathRevision,
            runspace.DebuggerCommandContextVersion);
        return IsPausedEditorCompletionCurrent(context) ? context : null;
    }

    internal bool IsPausedEditorCompletionCurrent(PausedEditorCompletionContext context) =>
        !_isDisposing && ReferenceEquals(SelectedRunspace, context.Runspace) &&
        ReferenceEquals(SelectedDocument, context.Document) &&
        context.Runspace is { IsDebuggerStopped: true, IsApplyingDebuggerStop: false, IsWatchResumePending: false,
            PendingDebuggerCommand: null } &&
        ReferenceEquals(context.Runspace.CurrentDebuggerStop, context.Stop) &&
        ReferenceEquals(context.Runspace.SelectedCallStackFrame, context.Frame) &&
        ReferenceEquals(context.Frame.FrameInfo.DataTips, context.Source) &&
        context.Runspace.DebuggerCommandContextVersion == context.DebuggerContextVersion &&
        context.Document.TextRevision == context.TextRevision &&
        context.Document.SourcePathRevision == context.SourcePathRevision;

    internal Task<IReadOnlyList<CompletionItem>> GetPausedEditorCompletionsAsync(PausedEditorCompletionContext context,
        int caretOffset, CancellationToken cancellationToken) => IsPausedEditorCompletionCurrent(context)
            ? context.Frame.Index > 0
                ? context.Runspace.Session.CompletePausedCallerAsync(context.Stop, context.Frame.FrameInfo, context.EditorText,
                    caretOffset, context.Document.SourcePath, cancellationToken)
                : context.Runspace.Session.CompletePausedEditorAsync(
                context.Stop, context.Stop.ScriptPath, context.EditorText, caretOffset, cancellationToken)
            : Task.FromResult<IReadOnlyList<CompletionItem>>([]);

    internal sealed record PausedEditorCompletionContext(RunspaceTabViewModel Runspace, DebugStopInfo Stop,
        DebuggerCallStackFrameViewModel Frame, DebugDataTipSnapshot Source, DocumentTabViewModel Document, string EditorText,
        long TextRevision, long SourcePathRevision, long DebuggerContextVersion);
}
