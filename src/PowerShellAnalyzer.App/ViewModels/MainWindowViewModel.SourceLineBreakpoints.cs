using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal sealed record SourceLineBreakpointTarget(RunspaceTabViewModel Runspace, DocumentTabViewModel Document,
        int Line, long TextRevision, long PathRevision, BreakpointEditContext Context,
        StatementBreakpointPosition? Statement = null);

    internal SourceLineBreakpointTarget? CaptureSourceLineBreakpointTarget(DocumentTabViewModel document, int line)
    {
        if (line <= 0 || !ReferenceEquals(document, SelectedDocument) || !CanToggleLineBreakpoint() ||
            SelectedRunspace is not { } runspace || CaptureBreakpointEditContext(runspace) is not { } context) return null;
        // Reserve an untitled buffer's virtual path before capturing its revision, without writing a file.
        _ = GetExecutableSourcePath(document);
        return new(runspace, document, line, document.TextRevision, document.SourcePathRevision, context);
    }

    internal async Task<SourceLineBreakpointTarget?> ResolveSourceStatementBreakpointTargetAsync(SourceLineBreakpointTarget target, int offset)
    {
        if (!IsCurrentSourceLineBreakpointTarget(target)) return null;
        var position = await target.Runspace.Session.ResolveStatementBreakpointAsync(target.Document.Text, target.Line, offset);
        return position is not null && IsCurrentSourceLineBreakpointTarget(target) ? target with { Statement = position } : null;
    }

    internal IReadOnlyList<BreakpointViewModel> GetSourceLineBreakpoints(RunspaceTabViewModel runspace, DocumentTabViewModel document, int line) =>
        runspace.Breakpoints.Where(row => row.CanNavigate && row.Line == line && IsBreakpointForDocument(document, row.Path)).ToArray();

    internal bool IsCurrentSourceLineBreakpointTarget(SourceLineBreakpointTarget target) =>
        CanToggleLineBreakpoint() && ReferenceEquals(SelectedRunspace, target.Runspace) &&
        ReferenceEquals(SelectedDocument, target.Document) && Documents.Contains(target.Document) &&
        target.TextRevision == target.Document.TextRevision && target.PathRevision == target.Document.SourcePathRevision;

    internal async Task<string?> AddSourceLineBreakpointAsync(SourceLineBreakpointTarget target, EditorLineBreakpointRule rule)
    {
        if (!IsCurrentSourceLineBreakpointTarget(target)) return BreakpointEditorContextChanged;
        var (runspace, document, line, revision, _, context, statement) = target;
        var text = document.Text;
        var column = statement?.Column ?? 0;
        if (SourceBreakpointAnchor.Create(text, line, column, statement?.MarkerLength ?? 0) is not { } anchor)
            return "Select a source line with content.";
        if (GetSourceLineBreakpoints(runspace, document, line).Any(row => row.Column == column &&
                row.IsTracepoint == (rule.Tracepoint is not null)))
            return "This location already has a rule of that kind. Use its source menu to edit it.";

        var stop = runspace.CurrentDebuggerStop;
        var matchesStop = stop is not null && IsBreakpointForDocument(document, stop.ScriptPath);
        var deferBinding = document.IsDirty && document.SourcePath is not null;
        if (stop is not null && (statement is not null || deferBinding || matchesStop && !stop.CallStack.Any(frame =>
            IsBreakpointForDocument(document, frame.ScriptPath) && frame.DataTips?.SourceText == text)))
            return "Finish debugging before setting a breakpoint in edited source.";

        var savedPath = !document.IsDirty && document.LastSavedText == text ? document.SourcePath : null;
        var sourcePath = matchesStop ? stop!.ScriptPath : GetExecutableSourcePath(document);
        var displaced = runspace.Session.GetBreakpointSnapshot().Where(point => point.Kind == BreakpointKind.Line &&
            point.Line == line && point.Column == column && PathsEqual(point.Path, sourcePath) &&
            runspace.SourceBreakpointAnchors.TryGetValue(point.Id, out var tracked) &&
            ReferenceEquals(tracked.Document, document) && tracked.Anchor.Line != line).ToArray();
        deferBinding |= displaced.Length > 0 && document.SourcePath is not null;
        try
        {
            var point = await runspace.Session.TryAddConfiguredLineBreakpointAsync(sourcePath, line, rule with { Column = column },
                context, deferBinding, displaced)
                .ConfigureAwait(false);
            if (point is null) return "The breakpoint or runspace changed. Reopen the source line menu.";
            await TrackNewEditorLineBreakpointAsync(runspace, document, savedPath, revision, text, line, anchor, point).ConfigureAwait(false);
            await PublishBreakpointChangeAsync(runspace, statement is not null
                ? $"Statement breakpoint set at {line}:{column} for the next editor debug launch."
                : rule.Tracepoint is not null ? $"Tracepoint set at line {line}." : $"Breakpoint set at line {line}.").ConfigureAwait(false);
            return null;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return exception.Message;
        }
    }

    internal async Task<string?> EditSourceLineBreakpointAsync(SourceLineBreakpointTarget target, BreakpointInfo expected,
        EditorLineBreakpointRule rule)
    {
        if (!SourceLineBreakpointStillMatches(target, expected)) return BreakpointEditorContextChanged;
        try
        {
            if (!await target.Runspace.Session.TryEditConfiguredLineBreakpointAsync(expected, rule, target.Context).ConfigureAwait(false))
                return BreakpointEditorContextChanged;
            await PublishBreakpointChangeAsync(target.Runspace, rule.Tracepoint is not null
                ? $"Tracepoint updated at line {target.Line}." : $"Breakpoint stop rules updated at line {target.Line}.").ConfigureAwait(false);
            return null;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return exception.Message;
        }
    }

    internal async Task<string?> ChangeSourceLineBreakpointAsync(SourceLineBreakpointTarget target, BreakpointInfo expected,
        BreakpointBatchChange change)
    {
        if (!SourceLineBreakpointStillMatches(target, expected)) return BreakpointEditorContextChanged;
        try
        {
            var result = await target.Runspace.Session.TryChangeBreakpointsAsync([expected], change, target.Context).ConfigureAwait(false);
            if (result is not { Changed: 1 }) return BreakpointEditorContextChanged;
            await PublishBreakpointChangeAsync(target.Runspace, $"{(expected.Tracepoint is null ? "Breakpoint" : "Tracepoint")} " +
                $"{(change == BreakpointBatchChange.Enable ? "enabled" : change == BreakpointBatchChange.Disable ? "disabled" : "removed")} at line {target.Line}.")
                .ConfigureAwait(false);
            return null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            return exception.Message;
        }
    }

    private bool SourceLineBreakpointStillMatches(SourceLineBreakpointTarget target, BreakpointInfo expected) =>
        IsCurrentSourceLineBreakpointTarget(target) && GetSourceLineBreakpoints(target.Runspace, target.Document, target.Line)
            .Any(row => row.NativeDefinition == (expected with { HitCount = row.NativeDefinition.HitCount }));

    private async Task TrackNewEditorLineBreakpointAsync(RunspaceTabViewModel runspace, DocumentTabViewModel document,
        string? savedPath, long sourceRevision, string text, int line, SourceBreakpointAnchor anchor, BreakpointInfo breakpoint) =>
        await _uiDispatcher.InvokeAsync(() =>
        {
            if (text != document.Text)
                anchor.Apply(text, document.Text, SourceTextEdit.Between(text, document.Text));
            var witness = savedPath is not null && document.TextRevision == sourceRevision && !document.IsDirty &&
                document.LastSavedText == text && PathsEqual(document.SourcePath, savedPath) &&
                PathsEqual(breakpoint.Path, savedPath) && breakpoint.Line == line &&
                breakpoint is { IsWorkspaceOwned: true, IsBindingSuppressed: false, Column: 0 }
                ? new SavedSourceBreakpointWitness(savedPath, SavedSourceBreakpointWitness.Hash(text), line) : null;
            runspace.SourceBreakpointAnchors[breakpoint.Id] = new(document, anchor, witness);
        });
}
