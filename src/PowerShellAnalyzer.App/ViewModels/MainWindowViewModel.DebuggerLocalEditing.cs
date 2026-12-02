using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal DebuggerLocalEditContext? CaptureDebuggerLocalEdit(bool collection)
    {
        if (SelectedRunspace is not
            {
                CurrentDebuggerStop: { IsAttachedRunspace: false } stop,
                SelectedCallStackFrame: { Index: 0 } frame,
                SelectedDebuggerLocal: { } local
            } runspace || !(collection ? local.CanEditCollection : local.CanSetValue)) return null;

        var context = new DebuggerLocalEditContext(runspace, stop, frame, local);
        return IsDebuggerLocalEditCurrent(context) ? context : null;
    }

    internal bool IsDebuggerLocalEditCurrent(DebuggerLocalEditContext context) =>
        OwnsDebuggerLocalEditStop(context) &&
        ReferenceEquals(SelectedRunspace, context.Runspace) &&
        ReferenceEquals(context.Runspace.SelectedCallStackFrame, context.Frame) &&
        ReferenceEquals(context.Runspace.SelectedDebuggerLocal, context.Local) &&
        context.Runspace.DebuggerLocalRows.Contains(context.Local);

    internal Task<string?> SetDebuggerLocalValueAsync(DebuggerLocalEditContext context, string text, CancellationToken token) =>
        ApplyLocalEditAsync(context, () => context.Runspace.Session.SetDebuggerLocalValueAsync(context.Stop,
            context.Frame.Index, context.Local.VariableInfo, text, token));

    internal Task<string?> ApplyDebuggerLocalCollectionAsync(DebuggerLocalEditContext context,
        InspectorCollectionEditDraft draft, InspectorCollectionEditSubmission submission, CancellationToken token)
        => ApplyLocalEditAsync(context, () => context.Runspace.Session.ApplyDebuggerLocalCollectionAsync(draft, submission, token));

    private async Task<string?> ApplyLocalEditAsync(DebuggerLocalEditContext context, Func<Task<DebuggerLocalEditResult>> apply)
    {
        if (!IsDebuggerLocalEditCurrent(context)) return "The paused value is no longer selected.";

        var result = await apply();
        if (result is { WasApplied: true, RefreshedStop: { } refreshed } && OwnsDebuggerLocalEditStop(context))
        {
            context.IsPublishing = true;
            try { RefreshDebuggerScopes(context.Runspace, refreshed); }
            finally { context.IsPublishing = false; }
        }
        return result.Error;
    }

    private bool OwnsDebuggerLocalEditStop(DebuggerLocalEditContext context) =>
        !_isDisposing && context.Runspace is { IsRetired: false, IsDebuggerStopped: true, IsWatchResumePending: false } &&
        ReferenceEquals(context.Runspace.CurrentDebuggerStop, context.Stop) &&
        context.Runspace.CallStackFrames.Contains(context.Frame) &&
        context.Frame.FrameInfo.Locals.Any(variable => ReferenceEquals(variable, context.Local.VariableInfo));

    internal sealed record DebuggerLocalEditContext(RunspaceTabViewModel Runspace, DebugStopInfo Stop,
        DebuggerCallStackFrameViewModel Frame, DebuggerVariableViewModel Local)
    {
        internal bool IsPublishing { get; set; }
    }
}
