using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal DebuggerLocalCollectionContext? CaptureDebuggerLocalCollection()
    {
        if (SelectedRunspace is not
            {
                CurrentDebuggerStop: { IsAttachedRunspace: false } stop,
                SelectedCallStackFrame: { Index: 0 } frame,
                SelectedDebuggerLocal: { CanEditCollection: true } local
            } runspace) return null;

        var context = new DebuggerLocalCollectionContext(runspace, stop, frame, local);
        return IsDebuggerLocalCollectionCurrent(context) ? context : null;
    }

    internal bool IsDebuggerLocalCollectionCurrent(DebuggerLocalCollectionContext context) =>
        OwnsDebuggerLocalCollectionStop(context) &&
        ReferenceEquals(SelectedRunspace, context.Runspace) &&
        ReferenceEquals(context.Runspace.SelectedCallStackFrame, context.Frame) &&
        ReferenceEquals(context.Runspace.SelectedDebuggerLocal, context.Local) &&
        context.Runspace.DebuggerLocalRows.Contains(context.Local);

    internal async Task<string?> ApplyDebuggerLocalCollectionAsync(DebuggerLocalCollectionContext context,
        InspectorCollectionEditDraft draft, InspectorCollectionEditSubmission submission, CancellationToken token)
    {
        if (!IsDebuggerLocalCollectionCurrent(context)) return "The paused value is no longer selected.";

        var result = await context.Runspace.Session.ApplyDebuggerLocalCollectionAsync(draft, submission, token);
        if (result is { WasApplied: true, RefreshedStop: { } refreshed } && OwnsDebuggerLocalCollectionStop(context))
        {
            context.IsPublishing = true;
            try { RefreshDebuggerScopes(context.Runspace, refreshed); }
            finally { context.IsPublishing = false; }
        }
        return result.Error;
    }

    private bool OwnsDebuggerLocalCollectionStop(DebuggerLocalCollectionContext context) =>
        !_isDisposing && context.Runspace is { IsRetired: false, IsDebuggerStopped: true, IsWatchResumePending: false } &&
        ReferenceEquals(context.Runspace.CurrentDebuggerStop, context.Stop) &&
        context.Runspace.CallStackFrames.Contains(context.Frame) &&
        context.Frame.FrameInfo.Locals.Any(variable => ReferenceEquals(variable, context.Local.VariableInfo));

    internal sealed record DebuggerLocalCollectionContext(RunspaceTabViewModel Runspace, DebugStopInfo Stop,
        DebuggerCallStackFrameViewModel Frame, DebuggerVariableViewModel Local)
    {
        internal bool IsPublishing { get; set; }
    }
}
