using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private DocumentTabViewModel? _reloadingBreakpointDocument;

    private async Task<bool> ReloadSourceWithBreakpointsAsync(DocumentTabViewModel document, string path,
        string original, WorkspaceDocumentText disk, CancellationToken cancellationToken)
    {
        var diskText = disk.Text;
        if (ToggleBreakpointCommand.IsRunning)
        {
            StatusText = "Finish the current breakpoint change before reloading source.";
            return true;
        }

        var owners = Runspaces.Select(runspace => new ReloadBreakpointOwner(runspace,
                runspace.Session.GetBreakpointSnapshot().Where(point => point is
                    { Kind: BreakpointKind.Line, Column: 0, IsWorkspaceOwned: true, IsBindingSuppressed: false } &&
                    (PathsEqual(point.Path, path) || runspace.SourceBreakpointAnchors.TryGetValue(point.Id, out var tracked) &&
                        ReferenceEquals(tracked.Document, document)))
                    .Select(point => new LineBreakpointTarget(point.Id,
                        runspace.SourceBreakpointAnchors.TryGetValue(point.Id, out var tracked) ? tracked.Anchor.Line : point.Line)).ToArray()))
            .Where(owner => owner.Targets.Count > 0).ToArray();
        if (owners.Length == 0)
        {
            return false;
        }

        if (owners.Any(owner => owner.Runspace.IsBusy || owner.Runspace.IsUpdatingReloadedBreakpoints))
        {
            StatusText = "Finish the affected runspaces before reloading source breakpoints.";
            return true;
        }

        foreach (var owner in owners)
        {
            owner.Runspace.IsUpdatingReloadedBreakpoints = true;
        }

        try
        {
            var plans = await Task.Run(() =>
            {
                var previous = new WorkspaceBreakpointAnchor(original);
                var current = new WorkspaceBreakpointAnchor(diskText);
                return owners.Select(owner => owner with { Targets = ResolveReloadTargets(owner.Targets, previous, current) }).ToArray();
            }, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!CanDiscardSnapshot(document, original, path, "reload"))
            {
                return true;
            }

            // External text is not a sequence of editor undo operations. Install only
            // verified anchors, and keep unresolved definitions available for manual rebind.
            foreach (var owner in plans)
            {
                foreach (var target in owner.Targets)
                {
                    var anchor = target.Line is { } line ? SourceBreakpointAnchor.Create(diskText, line) : null;
                    owner.Runspace.SourceBreakpointAnchors[target.Id] = new(document,
                        anchor ?? SourceBreakpointAnchor.UnboundAfterReload());
                }
            }

            _reloadingBreakpointDocument = document;
            try
            {
                document.LoadPersistedText(diskText, path, disk.Encoding);
            }
            finally
            {
                _reloadingBreakpointDocument = null;
            }

            var bindingFailed = false;
            foreach (var owner in plans)
            {
                try
                {
                    await owner.Runspace.Session.UpdateWorkspaceLineBindingsAsync(path, owner.Targets);
                }
                catch (Exception error) when (error is InvalidOperationException or ArgumentException or NotSupportedException)
                {
                    bindingFailed = true;
                    owner.Runspace.BreakpointWorkspaceStatusText = $"Could not apply source breakpoint bindings: {error.Message}";
                }
                RefreshBreakpointDisplay(owner.Runspace);
            }

            var unbound = plans.Sum(owner => owner.Targets.Count(target => target.Line is null));
            StatusText = bindingFailed ? $"Reloaded {document.Title}, but not all breakpoint bindings could be updated."
                : unbound == 0 ? $"Reloaded {document.Title} and updated its source breakpoints."
                : $"Reloaded {document.Title}. {unbound} breakpoint{(unbound == 1 ? " needs" : "s need")} rebind.";
            if (SelectedRunspace is { } selected && owners.Any(owner => ReferenceEquals(owner.Runspace, selected)))
            {
                selected.StatusText = StatusText;
            }
            return true;
        }
        finally
        {
            foreach (var owner in owners)
            {
                owner.Runspace.IsUpdatingReloadedBreakpoints = false;
            }
        }
    }

    private static LineBreakpointTarget[] ResolveReloadTargets(IReadOnlyList<LineBreakpointTarget> targets,
        WorkspaceBreakpointAnchor previous, WorkspaceBreakpointAnchor current)
    {
        var resolved = targets.Select(target => (Original: target, Line:
            target.Line is { } oldLine && previous.Capture(oldLine) is { } anchor ? current.Resolve(oldLine, anchor) : null)).ToArray();
        // Multiple rules from one original line can move together. Do not merge separate source locations.
        var collisions = resolved.Where(target => target.Line is not null).GroupBy(target => target.Line)
            .Where(group => group.Select(target => target.Original.Line).Distinct().Skip(1).Any()).Select(group => group.Key).ToHashSet();
        return resolved.Select(target => target.Original with { Line = collisions.Contains(target.Line) ? null : target.Line }).ToArray();
    }

    internal async Task RebindSourceBreakpointAtCaretAsync(RunspaceTabViewModel runspace, BreakpointViewModel breakpoint)
    {
        if (!ReferenceEquals(SelectedRunspace, runspace) || !runspace.Breakpoints.Contains(breakpoint) || !breakpoint.CanRebindSource)
        {
            return;
        }

        async Task ReportAsync(string message) => await PublishBreakpointChangeAsync(runspace, message);

        if (runspace.IsBusy || runspace.IsDebuggerStopped || runspace.IsUpdatingReloadedBreakpoints ||
            _documentFileOperationInProgress || ToggleBreakpointCommand.IsRunning ||
            CaptureBreakpointEditContext(runspace) is not { } context)
        {
            await ReportAsync("Finish the current operation before rebinding a breakpoint.");
            return;
        }

        if (SelectedDocument is not { IsDirty: false, SourcePath: { } path } document || !PathsEqual(path, breakpoint.Path))
        {
            await ReportAsync("Open the breakpoint's saved script and place the caret on its new line.");
            return;
        }
        var (line, text, revision, caret) = (document.CaretLine, document.Text, document.TextRevision, document.CaretOffset);

        runspace.IsUpdatingReloadedBreakpoints = true;
        ToggleBreakpointCommand.NotifyCanExecuteChanged();
        try
        {
            var isExact = breakpoint.Column > 0;
            var position = isExact ? await runspace.Session.ResolveStatementBreakpointAsync(text, line, caret) : null;
            var column = position?.Column ?? 0;
            if (isExact && position is null ||
                SourceBreakpointAnchor.Create(text, line, column, position?.MarkerLength ?? 0) is not { } anchor ||
                runspace.Breakpoints.Any(row => row.Id != breakpoint.Id && row.Kind == BreakpointKind.Line &&
                    !row.IsUnbound && row.Line == line && row.Column == column && row.IsTracepoint == breakpoint.IsTracepoint &&
                    PathsEqual(row.Path, path)))
            {
                await ReportAsync(isExact ? "Choose an executable statement without another rule of this kind."
                    : "Choose a nonblank line without another rule of this kind.");
                return;
            }
            var diskText = await _workspaceFileService.ReadAllTextAsync(path);
            if (diskText != text || !IsOpenDocument(document) || document.IsDirty || document.Text != text ||
                !PathsEqual(document.SourcePath, path) || !Runspaces.Contains(runspace) ||
                !runspace.Breakpoints.Contains(breakpoint) || !breakpoint.CanRebindSource ||
                isExact && (!ReferenceEquals(SelectedDocument, document) || document.CaretOffset != caret))
            {
                await ReportAsync("Source changed. Revert to Saved or save the document before rebinding.");
                return;
            }

            if (!await runspace.Session.TryRebindWorkspaceLineBreakpointAsync(breakpoint.Id, path, line, context,
                    column: position?.Column))
            {
                await ReportAsync("The breakpoint or runspace changed during source verification. Try rebinding again while idle.");
                return;
            }
            var target = IsOpenDocument(document) && PathsEqual(document.SourcePath, path)
                ? document : new DocumentTabViewModel(System.IO.Path.GetFileName(path), text, path);
            if (target.Text != text)
            {
                anchor.Apply(text, target.Text, SourceTextEdit.Between(text, target.Text));
            }
            var witness = ReferenceEquals(target, document) && document.TextRevision == revision && !document.IsDirty &&
                document.LastSavedText == text && breakpoint.Column == 0
                ? new SavedSourceBreakpointWitness(path, SavedSourceBreakpointWitness.Hash(text), line) : null;
            runspace.SourceBreakpointAnchors[breakpoint.Id] = new(target, anchor, witness);
            await ReportAsync($"Rebound breakpoint to {System.IO.Path.GetFileName(path)}:{line}" +
                (column > 0 ? $":{column}." : "."));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            await ReportAsync($"Could not rebind breakpoint: {error.Message}");
        }
        finally
        {
            runspace.IsUpdatingReloadedBreakpoints = false;
            ToggleBreakpointCommand.NotifyCanExecuteChanged();
        }
    }

    private sealed record ReloadBreakpointOwner(RunspaceTabViewModel Runspace, IReadOnlyList<LineBreakpointTarget> Targets);
}
