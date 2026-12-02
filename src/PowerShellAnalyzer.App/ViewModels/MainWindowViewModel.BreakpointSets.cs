using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal BreakpointSetExportTarget[] CaptureBreakpointSetTargets(RunspaceTabViewModel runspace,
        IEnumerable<BreakpointViewModel> rows)
    {
        _openBreakpointSlots.TryGetValue(runspace.WorkspaceSlot, out var saved);
        return rows.Select(row =>
        {
            var point = row.NativeDefinition;
            var tracked = runspace.SourceBreakpointAnchors.GetValueOrDefault(point.Id);
            var text = tracked?.Document is { IsDirty: false } document && tracked.Anchor.Line == point.Line &&
                PathsEqual(document.SourcePath, point.Path) ? document.Text : null;
            var old = saved?.GetValueOrDefault(point.Id)?.Definition;
            var hash = old?.Line == point.Line && PathsEqual(old.SourcePath, point.Path) ? old.Anchor?.SourceHash : null;
            return new BreakpointSetExportTarget(point, text, tracked?.Anchor.Line == point.Line ? hash : null,
                tracked?.Anchor is { IsExactStatement: true } anchor && anchor.Column == point.Column);
        }).ToArray();
    }

    internal void PublishImportedBreakpointSet(RunspaceTabViewModel runspace, IReadOnlyList<ImportedBreakpoint> entries)
    {
        if (_isDisposing || runspace.IsRetired || !Runspaces.Contains(runspace)) return;
        if (!_openBreakpointSlots.TryGetValue(runspace.WorkspaceSlot, out var saved))
            _openBreakpointSlots[runspace.WorkspaceSlot] = saved = [];

        foreach (var entry in entries)
        {
            if (entry is not { Point: { Kind: BreakpointKind.Line, Path: var path, Line: var line } point, SavedText: { } text } ||
                SourceBreakpointAnchor.Create(text, line, point.Column) is not { } tracked ||
                WorkspaceBreakpointAnchor.Capture(text, line) is not { } anchor)
                continue;
            var doc = FindDocumentForPath(path) ?? new DocumentTabViewModel(Path.GetFileName(path), text, path);
            if (doc.Text != text) tracked.Apply(text, doc.Text, SourceTextEdit.Between(text, doc.Text));
            // Import is not a private debugger source approval, even for matching saved text.
            runspace.SourceBreakpointAnchors[point.Id] = new(doc, tracked);
            saved[point.Id] = new(new(runspace.WorkspaceSlot, point.Kind, path, line, point.Column, false,
                Condition: point.Condition, Tracepoint: point.Tracepoint, Anchor: anchor, HitFilter: point.HitFilter), null);
        }
        RefreshBreakpointDisplay(runspace);
        QueueBreakpointWorkspaceWrite();
        runspace.StatusText = $"Imported {entries.Count} disabled breakpoints. Review rules before enabling.";
    }
}
