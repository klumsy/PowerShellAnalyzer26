using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed record WatchCompletionScope(Func<bool> IsCurrent,
    Func<string, int, CancellationToken, Task<IReadOnlyList<CompletionItem>>> CompleteAsync);

public sealed partial class MainWindowViewModel
{
    internal WatchCompletionScope? CaptureWatchCompletion(QuickWatchViewModel? quickWatch = null)
    {
        if (SelectedRunspace is not { CurrentDebuggerStop: { IsAttachedRunspace: false } stop } runspace) return null;
        var context = quickWatch?.Context ?? WatchContext.Capture(runspace);
        var edit = runspace.EditingWatchEntry;
        var frame = context.FrameIndex;
        return IsCurrent() && stop.CallStack.ElementAtOrDefault(frame) is { HasVerifiedLocalScope: true, IsHostInfrastructure: false }
            ? new(IsCurrent, (draft, caret, token) => runspace.Session.CompletePausedWatchAsync(stop, frame, draft, caret, token)) : null;

        bool IsCurrent() => !_isDisposing && ReferenceEquals(SelectedRunspace, runspace) &&
            ReferenceEquals(stop, runspace.CurrentDebuggerStop) && context.IsCurrent(runspace) && runspace.IsDebuggerStopped &&
            !runspace.IsPausedWatchActive && runspace.PendingDebuggerCommand is null &&
            (quickWatch is null ? ReferenceEquals(edit, runspace.EditingWatchEntry) : ReferenceEquals(quickWatch, QuickWatch));
    }
}

public sealed partial class OwnedScriptDebuggerViewModel
{
    internal WatchCompletionScope? CaptureWatchCompletion()
    {
        if (!IsWatchPaneOpen || !CanResume || GetWatchContext() is not { } context) return null;
        var edit = _editingWatch;
        return new(() => IsWatchPaneOpen && CanResume && GetWatchContext() == context && ReferenceEquals(edit, _editingWatch),
            (draft, caret, token) => context.Invocation.CompleteWatchAsync(context.Frame.StopId, context.Frame.Index, draft, caret, token));
    }
}
