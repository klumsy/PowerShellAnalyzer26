using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class OwnedScriptDebuggerViewModel
{
    public bool CanSetLocalValue => CanResume && !IsWatchPaneOpen && _invocation is not null &&
        GetLocalCapture() is { Frame: { IsActive: true, Index: 0 }, Local.EditableValue: not null };

    internal LocalEdit? CaptureLocalEdit() => CanSetLocalValue && GetLocalCapture() is { } capture &&
        _invocation is { } invocation && capture.Local.EditableValue is { } value ? new(invocation, capture, value) : null;

    internal bool OwnsLocalEdit(LocalEdit edit) => ReferenceEquals(_invocation, edit.Invocation) &&
        !IsWatchPaneOpen && edit.Capture.IsSameCapture(GetLocalCapture());

    internal async Task<string?> ApplyLocalEditAsync(LocalEdit edit, string text, CancellationToken token)
    {
        if (!CanSetLocalValue || !OwnsLocalEdit(edit)) return "The paused local is no longer selected.";

        var result = await edit.Invocation.SetLocalValueAsync(edit.Capture.Frame.StopId, edit.Capture.Frame.Index,
            edit.Value, text, token);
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
