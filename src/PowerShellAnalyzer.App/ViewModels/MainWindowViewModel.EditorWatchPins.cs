using System.ComponentModel;
using System.Runtime.CompilerServices;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    // Neither a closed runspace nor a closed document is kept alive by its anchors.
    private readonly ConditionalWeakTable<RunspaceTabViewModel,
        ConditionalWeakTable<DocumentTabViewModel, List<EditorWatchPin>>> _editorWatchPins = new();

    internal bool IsEditorWatchPinned(EditorWatchTarget target) =>
        GetCurrentEditorWatchPinTip(target) is { } tip && FindEditorWatchPin(target, tip) is not null;

    internal bool CanPinEditorWatch(EditorWatchTarget target) =>
        GetCurrentEditorWatchPinTip(target) is { } tip &&
        (FindEditorWatchPin(target, tip) is not null || FindEditorWatchEntry(target) is not { IsEnabled: false });

    internal void ToggleEditorWatchPin(EditorWatchTarget target)
    {
        if (GetCurrentEditorWatchPinTip(target) is not { } tip)
        {
            return;
        }

        var runspace = target.Runspace;
        if (FindEditorWatchPin(target, tip) is { } existing)
        {
            _editorWatchPins.GetOrCreateValue(runspace).GetOrCreateValue(target.Document).Remove(existing);
            InvalidateDebuggerDataTips(runspace);
            return;
        }

        var entry = FindEditorWatchEntry(target);
        if (entry is { IsEnabled: false })
        {
            return;
        }

        if (entry is null)
        {
            entry = CreateCapturedWatch(target.Runspace, target.Expression, tip.TypeName, tip.DisplayValue ?? $"<{tip.TypeName}>",
                target.Context, recordValue: tip.DisplayValue is not null);
            runspace.WatchEntries.Add(entry);
        }
        if (!entry.IsPinned)
        {
            MarkWatchPinned(runspace, entry);
        }

        // Do not select the row, touch the draft, or evaluate it. Both occurrences of
        // a variable can share this row, but each has its own source anchor.
        var pins = _editorWatchPins.GetOrCreateValue(runspace).GetOrCreateValue(target.Document);
        pins.RemoveAll(pin => !pin.MatchesDocument(target.Document) || !pin.HasBackingWatch(runspace));
        pins.Add(new EditorWatchPin(target.TextRevision, target.SourcePathRevision, target.Frame.Index,
            target.Frame.FrameInfo.FunctionName, target.Frame.FrameInfo.ScriptPath, tip.StartOffset, tip.EndOffset,
            tip.Expression, new WeakReference<DebuggerWatchEntryViewModel>(entry)));
        SyncPinnedWatchEntries(runspace);
        InvalidateDebuggerDataTips(runspace);
    }

    internal IReadOnlyList<DebugDataTip> GetEditorWatchPins(DocumentTabViewModel document)
    {
        if (!ReferenceEquals(SelectedDocument, document) ||
            EditorWatchRunspace is not { SelectedCallStackFrame: { FrameInfo.HasVerifiedLocalScope: true } frame } runspace ||
            GetEditorWatchPinList(runspace, document) is not { Count: > 0 } pins)
        {
            return [];
        }

        DebugDataTipSnapshot? snapshot = null;
        List<DebugDataTip>? tips = null;
        foreach (var pin in pins)
        {
            if (!pin.MatchesDocument(document) || !pin.MatchesFrame(frame) || !pin.HasBackingWatch(runspace, requireEnabled: true))
            {
                continue;
            }

            // Comparing the whole buffer is only necessary when an anchor can be shown.
            var source = snapshot ??= GetDebuggerDataTips(document);
            if (source is null)
            {
                return [];
            }
            if (source.FindAtOffset(pin.StartOffset) is { } tip && pin.MatchesSpan(tip) && IsExactEditorWatchTip(document, tip))
            {
                (tips ??= []).Add(tip);
            }
        }
        tips?.Sort(static (left, right) => left.StartOffset.CompareTo(right.StartOffset));
        return tips ?? [];
    }

    private DebugDataTip? GetCurrentEditorWatchPinTip(EditorWatchTarget target) =>
        target.Tip is { } tip && target.Frame.FrameInfo.HasVerifiedLocalScope &&
        string.Equals(target.Expression, tip.Expression, StringComparison.Ordinal) &&
        IsCurrentEditorWatch(target) && IsExactEditorWatchTip(target.Document, tip) ? tip : null;

    private static bool IsExactEditorWatchTip(DocumentTabViewModel document, DebugDataTip tip) =>
        tip.StartOffset >= 0 && tip.EndOffset > tip.StartOffset && tip.EndOffset <= document.Text.Length &&
        document.Text.AsSpan(tip.StartOffset, tip.EndOffset - tip.StartOffset).SequenceEqual(tip.Expression.AsSpan());

    private List<EditorWatchPin>? GetEditorWatchPinList(RunspaceTabViewModel runspace, DocumentTabViewModel document) =>
        _editorWatchPins.TryGetValue(runspace, out var byDocument) && byDocument.TryGetValue(document, out var pins) ? pins : null;

    private void OnEditorWatchDocumentChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (ReferenceEquals(sender, SelectedDocument) && SelectedRunspace is { } runspace &&
            args.PropertyName is nameof(DocumentTabViewModel.Text) or nameof(DocumentTabViewModel.SourcePath) or nameof(DocumentTabViewModel.WorkingCopyPath))
        {
            InvalidateDebuggerDataTips(runspace);
        }
    }

    private EditorWatchPin? FindEditorWatchPin(EditorWatchTarget target, DebugDataTip tip) =>
        GetEditorWatchPinList(target.Runspace, target.Document)?.Find(pin => pin.MatchesDocument(target.Document) &&
            pin.MatchesSpan(tip) && pin.MatchesFrame(target.Frame) && pin.HasBackingWatch(target.Runspace));

    private void RemoveInvalidEditorWatchPins(RunspaceTabViewModel runspace)
    {
        if (_editorWatchPins.TryGetValue(runspace, out var byDocument))
        {
            var changed = false;
            foreach (var (document, pins) in byDocument)
            {
                changed |= pins.RemoveAll(pin => !pin.MatchesDocument(document) || !pin.HasBackingWatch(runspace)) > 0;
            }
            if (changed)
            {
                InvalidateDebuggerDataTips(runspace);
            }
        }
    }

    private sealed record EditorWatchPin(long TextRevision, long SourcePathRevision, int FrameIndex, string FunctionName,
        string ScriptPath, int StartOffset, int EndOffset, string Expression, WeakReference<DebuggerWatchEntryViewModel> Watch)
    {
        internal bool MatchesDocument(DocumentTabViewModel document) =>
            TextRevision == document.TextRevision && SourcePathRevision == document.SourcePathRevision;

        internal bool MatchesFrame(DebuggerCallStackFrameViewModel frame) =>
            FrameIndex == frame.Index && string.Equals(FunctionName, frame.FrameInfo.FunctionName, StringComparison.Ordinal) &&
            PathsEqual(ScriptPath, frame.FrameInfo.ScriptPath);

        internal bool MatchesSpan(DebugDataTip tip) => StartOffset == tip.StartOffset && EndOffset == tip.EndOffset &&
            string.Equals(Expression, tip.Expression, StringComparison.Ordinal);

        internal bool HasBackingWatch(RunspaceTabViewModel runspace, bool requireEnabled = false) =>
            Watch.TryGetTarget(out var entry) && entry.IsPinned && (!requireEnabled || entry.IsEnabled) &&
            string.Equals(Expression, entry.Expression, StringComparison.Ordinal) && runspace.WatchEntries.Contains(entry) &&
            runspace.PinnedWatchEntries.Contains(entry);
    }
}
