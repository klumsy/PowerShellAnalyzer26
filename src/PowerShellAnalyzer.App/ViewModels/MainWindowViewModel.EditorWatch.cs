using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal sealed record EditorWatchTarget(DocumentTabViewModel Document, RunspaceTabViewModel Runspace,
        DebuggerCallStackFrameViewModel Frame, WatchContext Context, string Expression, DebugDataTip? Tip)
    {
        internal long TextRevision { get; } = Document.TextRevision;
        internal long SourcePathRevision { get; } = Document.SourcePathRevision;
    }

    private RunspaceTabViewModel? EditorWatchRunspace => !_isDisposing && SelectedRunspace is
        { IsDebuggerStopped: true, IsApplyingDebuggerStop: false, IsWatchResumePending: false, PendingDebuggerCommand: null,
          CurrentDebuggerStop: { StopId: > 0, IsAttachedRunspace: false }, SelectedCallStackFrame.IsHostInfrastructure: false } runspace
        ? runspace : null;

    internal EditorWatchTarget? CaptureEditorWatch(DocumentTabViewModel document, string? selection, int offset, bool atCaret)
    {
        if (!ReferenceEquals(SelectedDocument, document) || EditorWatchRunspace is not { SelectedCallStackFrame: { } frame } runspace)
        {
            return null;
        }

        var snapshot = GetDebuggerDataTips(document);
        var tip = snapshot?.FindAtOffset(offset) ?? (atCaret ? snapshot?.Tips.FirstOrDefault(tip => tip.EndOffset == offset) : null);
        var expression = selection?.Trim();
        if (string.IsNullOrEmpty(expression))
        {
            expression = tip?.Expression;
        }
        return expression is null ? null : new(document, runspace, frame, WatchContext.Capture(runspace), expression,
            string.Equals(expression, tip?.Expression, StringComparison.Ordinal) ? tip : null);
    }

    internal bool IsCurrentEditorWatch(EditorWatchTarget target) =>
        ReferenceEquals(SelectedDocument, target.Document) && ReferenceEquals(EditorWatchRunspace, target.Runspace) &&
        target.Document.TextRevision == target.TextRevision && target.Document.SourcePathRevision == target.SourcePathRevision &&
        ReferenceEquals(target.Runspace.SelectedCallStackFrame, target.Frame) && target.Context.IsCurrent(target.Runspace) &&
        (target.Tip is null || ReferenceEquals(GetDebuggerDataTips(target.Document)?.FindAtOffset(target.Tip.StartOffset), target.Tip));

    private static DebuggerWatchEntryViewModel? FindEditorWatchEntry(EditorWatchTarget target) =>
        target.Runspace.WatchEntries.FirstOrDefault(row => string.Equals(row.Expression, target.Expression, StringComparison.Ordinal));

    internal DebuggerWatchEntryViewModel? AddEditorWatch(EditorWatchTarget target)
    {
        if (!IsCurrentEditorWatch(target))
        {
            return null;
        }

        var runspace = target.Runspace;
        var entry = FindEditorWatchEntry(target);
        if (entry is null)
        {
            if (target.Tip is { } tip)
            {
                entry = CreateCapturedWatch(target.Runspace, target.Expression, tip.TypeName, tip.DisplayValue ?? $"<{tip.TypeName}>",
                    target.Context, recordValue: tip.DisplayValue is not null);
            }
            else
            {
                entry = new DebuggerWatchEntryViewModel(target.Expression);
                SetDeferredWatchValue(runspace, entry);
            }
            runspace.WatchEntries.Add(entry);
            SetWatchStatus(runspace, $"Added {entry.Expression} to Watch from the editor.");
        }
        else
        {
            SetWatchStatus(runspace, $"Already watching {entry.Expression}.");
        }

        if (runspace.EditingWatchEntry is null)
        {
            runspace.SelectedWatchEntry = entry;
        }
        return entry;
    }
}
