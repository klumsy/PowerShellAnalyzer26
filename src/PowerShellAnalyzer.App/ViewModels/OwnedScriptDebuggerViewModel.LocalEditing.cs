using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class OwnedScriptDebuggerViewModel
{
    public bool CanEditLocal => CanResume && !IsWatchPaneOpen && _invocation is not null &&
        GetLocalCapture() is { Frame: { IsActive: true, Index: 0 }, Local.EditableValue: not null };
    public string EditLocalLabel => SelectedLocal?.EditableValue?.CanEditCollection == true ? "Edit collection items" : "Set local value";

    internal LocalEdit? CaptureLocalEdit() => CanEditLocal && GetLocalCapture() is { } capture &&
        _invocation is { } invocation && capture.Local.EditableValue is { } value ? new(invocation, capture, value) : null;

    internal LocalEdit? CaptureLocalMemberEdit(LocalCapture capture, DebugCapturedLocalMember member) =>
        CanResume && !IsWatchPaneOpen && _invocation is { } invocation && capture.Frame is { IsActive: true, Index: 0 } &&
        capture.IsSameCapture(GetLocalCapture()) && member.CanSetValue && capture.Local.CapturedVariable is { } local &&
        local.CapturedStructure?.ContainsMember(member) == true ? new(invocation, capture, local) : null;

    internal bool OwnsLocalEdit(LocalEdit edit) => ReferenceEquals(_invocation, edit.Invocation) &&
        !IsWatchPaneOpen && edit.Capture.IsSameCapture(GetLocalCapture());

    internal async Task<string?> ApplyLocalEditAsync(LocalEdit edit, string text, CancellationToken token)
    {
        if (!CanEditLocal || !OwnsLocalEdit(edit)) return "The paused local is no longer selected.";

        var result = await edit.Invocation.SetLocalValueAsync(edit.Capture.Frame.StopId, edit.Capture.Frame.Index,
            edit.Value, text, token);
        return PublishLocalEdit(edit, result);
    }

    internal async Task<string?> ApplyLocalCollectionAsync(LocalEdit edit, InspectorCollectionEditDraft draft,
        InspectorCollectionEditSubmission submission, CancellationToken token)
    {
        if (!CanEditLocal || !OwnsLocalEdit(edit)) return "The paused collection is no longer selected.";
        var result = await edit.Invocation.ApplyLocalCollectionAsync(draft, submission, token);
        return PublishLocalEdit(edit, result);
    }

    internal async Task<string?> ApplyLocalNoteAsync(LocalEdit edit, InspectorNestedNoteDraft draft, string text,
        CancellationToken token)
    {
        if (!CanResume || !OwnsLocalEdit(edit)) return "The paused property is no longer selected.";
        var result = await edit.Invocation.ApplyLocalNoteAsync(draft, text, token);
        return PublishLocalEdit(edit, result);
    }

    internal void ReportLocalEditUnavailable(LocalEdit edit, string message)
    {
        if (!OwnsLocalEdit(edit)) return;
        _notice = message;
        Publish();
    }

    private string? PublishLocalEdit(LocalEdit edit, DebuggerLocalEditResult result)
    {
        if (!result.WasApplied) return result.Error ?? "The local value could not be changed.";
        if (result.RefreshedStop is not { } stop || _closing || _phase != Phase.Paused || StopId != stop.StopId ||
            !ReferenceEquals(_invocation, edit.Invocation))
            return null;

        edit.IsPublishing = true;
        try
        {
            // Refresh the live preview without changing the recording, frame or source view.
            var selectedIndex = SelectedFrame?.Index;
            var selectedName = SelectedLocal?.Name;
            var source = SourceExcerpt;
            var refreshed = CaptureStop(stop);
            Frames = refreshed.Frames;
            _activeLocals = refreshed.Locals;
            var selection = Frames.FirstOrDefault(frame => frame.Index == selectedIndex) ?? ActiveFrame;
            var local = selection?.Locals.FirstOrDefault(row => row.Name == selectedName);
            DisplayFrame(selection, local);
            if (source?.IsFullSource == true) SourceExcerpt = source;
            RefreshWatchFrame();
            Publish();
        }
        finally
        {
            edit.IsPublishing = false;
        }
        return null;
    }

    internal sealed record LocalEdit(IOwnedScriptDebugInvocation Invocation, LocalCapture Capture, DebugVariableInfo Value)
    {
        public bool IsPublishing { get; set; }
    }
}
