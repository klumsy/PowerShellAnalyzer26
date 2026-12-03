using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const int RelocatedSourceReadLimit = 500_000;

    private ExplorerBreakpointPlan[] BeginExplorerRelocation(ExplorerRelocation relocation)
    {
        var plans = CaptureExplorerBreakpoints(relocation);
        _activeExplorerRelocation = relocation;
        foreach (var plan in plans.Where(plan => plan.Targets.Length > 0))
        {
            plan.Runspace.IsUpdatingReloadedBreakpoints = true;
        }
        return plans;
    }

    private void EndExplorerRelocation(ExplorerBreakpointPlan[] plans)
    {
        foreach (var plan in plans.Where(plan => plan.Targets.Length > 0))
        {
            plan.Runspace.IsUpdatingReloadedBreakpoints = false;
        }
        _activeExplorerRelocation = null;
    }

    private ExplorerBreakpointPlan[] CaptureExplorerBreakpoints(ExplorerRelocation relocation) =>
        Runspaces.Select(runspace =>
        {
            var points = runspace.Session.GetBreakpointSnapshot().Where(point =>
                !string.IsNullOrEmpty(point.Path) && relocation.Contains(point.Path)).ToArray();
            return new ExplorerBreakpointPlan(runspace, runspace.Session.CaptureBreakpointEditContext(expectedStopId: null),
                points.Where(point => point.IsWorkspaceOwned && !point.HasCustomAction).Select(point =>
                {
                    var anchor = runspace.SourceBreakpointAnchors.GetValueOrDefault(point.Id);
                    var matchesLogicalPath = anchor is null || PathsEqual(anchor.Document.SourcePath, point.Path);
                    return new ExplorerBreakpointTarget(point, relocation.Map(point.Path), anchor, anchor?.Document.LastSavedText,
                        matchesLogicalPath);
                }).ToArray(), points.Count(point => !point.IsWorkspaceOwned || point.HasCustomAction));
        }).Where(plan => plan.Targets.Length != 0 || plan.ConsoleCount != 0).ToArray();

    private async Task<ExplorerRelocationSummary> CompleteExplorerRelocationAsync(ExplorerRelocation relocation, ExplorerBreakpointPlan[] plans)
    {
        var text = new Dictionary<string, string?>(ExplorerPathComparer);
        var moved = 0;
        var unbound = 0;
        var left = 0;
        var console = plans.Sum(plan => plan.ConsoleCount);

        foreach (var plan in plans)
        {
            if (_isDisposing || !Runspaces.Contains(plan.Runspace))
            {
                continue;
            }
            var targets = new List<WorkspaceBreakpointRelocation>();
            foreach (var target in plan.Targets)
            {
                if (target.MatchesLogicalPath)
                {
                    var suppress = target.Native.Kind == BreakpointKind.Line && !await MatchesSavedSourceAsync(target);
                    targets.Add(new(target.Native.Id, target.Native.Path, target.Path, suppress));
                }
            }

            if (targets.Count > 0 && plan.Context is { } context)
            {
                try
                {
                    await plan.Runspace.Session.TryRelocateWorkspaceBreakpointsAsync(targets, context);
                }
                catch (Exception error) when (error is InvalidOperationException or ArgumentException or NotSupportedException)
                {
                    plan.Runspace.BreakpointWorkspaceStatusText = $"Could not move some breakpoint bindings: {error.Message}";
                }
            }

            if (_isDisposing || !Runspaces.Contains(plan.Runspace))
            {
                continue;
            }
            var native = plan.Runspace.Session.GetBreakpointSnapshot().ToDictionary(point => point.Id);
            var submitted = targets.ToDictionary(target => target.Id);
            foreach (var target in plan.Targets)
            {
                if (!submitted.TryGetValue(target.Native.Id, out var request) ||
                    !native.TryGetValue(target.Native.Id, out var actual) || !PathsEqual(actual.Path, target.Path))
                {
                    left++;
                    if (target.MatchesLogicalPath && target.Tracked is { } old && PathsEqual(old.Document.SourcePath, target.Native.Path))
                    {
                        // Do not advertise a move that the native debugger rejected.
                        old.Document = new DocumentTabViewModel(Path.GetFileName(target.Native.Path), old.Document.Text, target.Native.Path);
                    }
                    continue;
                }

                moved++;
                if (actual.IsBindingSuppressed && (request.SuppressBinding || target.Tracked is null || target.Tracked.Anchor.Line is null))
                {
                    unbound++;
                }
                if (target.Tracked is { } tracked)
                {
                    if (request.SuppressBinding)
                    {
                        tracked.Anchor = SourceBreakpointAnchor.UnboundAfterReload();
                    }
                    if (!Documents.Contains(tracked.Document))
                    {
                        tracked.Document.SourcePath = target.Path;
                        tracked.Document.Title = Path.GetFileName(target.Path);
                    }
                }

                if (_openBreakpointSlots.GetValueOrDefault(plan.Runspace.WorkspaceSlot) is { } slot &&
                    slot.TryGetValue(actual.Id, out var draft))
                {
                    slot[actual.Id] = RemapDraft(draft, target.Path);
                }
            }
        }

        // Move buffers only after their saved breakpoint baselines have been retargeted.
        foreach (var document in Documents.ToArray())
        {
            if (document.SourcePath is { } path && relocation.Contains(path))
            {
                document.SourcePath = relocation.Map(path);
                document.Title = Path.GetFileName(document.SourcePath);
            }
        }
        foreach (var plan in plans.Where(plan => Runspaces.Contains(plan.Runspace)))
        {
            RefreshBreakpointDisplay(plan.Runspace);
        }
        var remappedUnopened = RemapUnopenedBreakpointSlots(relocation);
        if (moved != 0 || remappedUnopened)
        {
            QueueBreakpointWorkspaceWrite();
        }

        return new(moved, unbound, left, console);

        async Task<bool> MatchesSavedSourceAsync(ExplorerBreakpointTarget target)
        {
            if (target.SavedSource is not { Length: <= RelocatedSourceReadLimit } saved)
            {
                return false;
            }
            if (!text.TryGetValue(target.Path, out var actual))
            {
                try
                {
                    actual = await _workspaceFileService.ReadTextWithinLimitAsync(target.Path, RelocatedSourceReadLimit);
                }
                catch (Exception error) when (IsWorkspaceFileError(error))
                {
                    actual = null;
                }
                text[target.Path] = actual;
            }
            return string.Equals(saved, actual, StringComparison.Ordinal);
        }
    }

    private readonly record struct ExplorerRelocationSummary(int Moved, int Unbound, int Left, int Console)
    {
        public static ExplorerRelocationSummary operator +(ExplorerRelocationSummary first, ExplorerRelocationSummary second) =>
            new(first.Moved + second.Moved, first.Unbound + second.Unbound, first.Left + second.Left, first.Console + second.Console);

        internal string Message =>
            (Moved == 0 ? "" : $" Moved {Moved} workspace breakpoint{(Moved == 1 ? "" : "s")}.") +
            (Unbound == 0 ? "" : $" {Unbound} {(Unbound == 1 ? "needs" : "need")} source rebind.") +
            (Left == 0 ? "" : $" {Left} workspace breakpoint{(Left == 1 ? "" : "s")} could not move.") +
            (Console == 0 ? "" : " Console-authored breakpoints stay at their original paths.");
    }

    private bool RemapUnopenedBreakpointSlots(ExplorerRelocation relocation)
    {
        var changed = false;
        foreach (var (name, slot) in _unopenedBreakpointSlots.ToArray())
        {
            if (!slot.Any(point => point.SourcePath is { } path && relocation.Contains(path)))
            {
                continue;
            }
            _unopenedBreakpointSlots[name] = slot.Select(point => point.SourcePath is { } path && relocation.Contains(path)
                ? RemapSavedDefinition(point, relocation.Map(path)) : point).ToArray();
            changed = true;
        }
        return changed;
    }

    private static BreakpointWorkspaceDraft RemapDraft(BreakpointWorkspaceDraft draft, string path) =>
        draft with { Definition = RemapSavedDefinition(draft.Definition, path), Witness = null };

    private static SavedWorkspaceBreakpoint RemapSavedDefinition(SavedWorkspaceBreakpoint definition, string path) =>
        definition with
        {
            SourcePath = path,
            Anchor = definition.Anchor is { } anchor ? anchor with { VerifiedForPrivateLaunch = false } : null
        };

    private sealed record ExplorerBreakpointPlan(RunspaceTabViewModel Runspace, BreakpointEditContext? Context,
        ExplorerBreakpointTarget[] Targets, int ConsoleCount);

    private sealed record ExplorerBreakpointTarget(BreakpointInfo Native, string Path, TrackedSourceBreakpoint? Tracked,
        string? SavedSource, bool MatchesLogicalPath);
}
