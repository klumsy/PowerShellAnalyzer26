using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal ResultCollectionContext? CaptureResultCollection(RunspaceTabViewModel runspace, IndexPath rowPath,
        HierarchicalResultNodeViewModel node)
    {
        if (!ReferenceEquals(SelectedRunspace, runspace) || runspace.IsBusy || runspace.IsDebuggerStopped ||
            runspace.HierarchicalResultsTreeSource is not { } source ||
            rowPath.Count is < 2 or > ObjectInspectionService.DefaultCaptureDepth + 1 ||
            node is not { Shape: ResultHierarchyRowShape.Properties, RawValue: { } expected } ||
            (!node.IsCapturedSequenceNote && !node.IsCapturedDictionaryNote))
            return null;

        var route = new HierarchicalResultNodeViewModel[rowPath.Count];
        var path = CapturedPropertyPath.Root;
        for (var depth = 0; depth < route.Length; depth++)
        {
            var row = rowPath.Slice(0, depth + 1);
            if (!source.TryGetModelAt(row, out var segment) || segment is not
                { IsPlaceholder: false, IsContinuation: false, RawValue: not null }) return null;
            route[depth] = segment;
            if (depth == 0) continue;
            path = segment.Shape switch
            {
                ResultHierarchyRowShape.Properties => CapturedPropertyPath.Property(path, segment.Name),
                ResultHierarchyRowShape.Sequence => CapturedPropertyPath.Index(path, rowPath[depth]),
                ResultHierarchyRowShape.Dictionary when segment.IsStringDictionaryKey =>
                    CapturedPropertyPath.DictionaryKey(path, segment.Name, rowPath[depth]),
                _ => string.Empty
            };
            if (path.Length == 0) return null;
        }

        if (!ReferenceEquals(route[^1], node) || route[0].RawValue is not { } output || route[^2].RawValue is not { } container)
            return null;
        var context = new ResultCollectionContext(runspace, runspace.ResultHistory, source, rowPath, route, path, output, container, expected);
        return IsResultCollectionCurrent(context) ? context : null;
    }

    internal bool IsResultCollectionCurrent(ResultCollectionContext context) =>
        IsResultCollectionViewCurrent(context) &&
        !context.Runspace.IsBusy && !context.Runspace.IsDebuggerStopped && context.Runspace.CurrentDebuggerStop is null &&
        ReferenceEquals(context.Route[^1].RawValue, context.Expected);

    internal bool IsResultCollectionViewCurrent(ResultCollectionContext context)
    {
        var (runspace, history, source, rowPath, route, _, output, container, _) = context;
        if (_isDisposing || !ReferenceEquals(SelectedRunspace, runspace) || history.IsCancellationRequested ||
            !ReferenceEquals(runspace.ResultHistory, history) || !runspace.IsHierarchicalResultsMode ||
            runspace.SelectedWorkspaceTab != RunspaceWorkspaceTab.ResultsExplorer ||
            !ReferenceEquals(runspace.HierarchicalResultsTreeSource, source) ||
            (uint)rowPath[0] >= (uint)runspace.ResultRows.Count || !ReferenceEquals(runspace.ResultRows[rowPath[0]], output) ||
            !ReferenceEquals(route[^2].RawValue, container) || source.Rows.ModelIndexToRowIndex(rowPath) < 0)
            return false;

        for (var i = 0; i < route.Length; i++)
            if (!source.TryGetModelAt(rowPath.Slice(0, i + 1), out var current) || !ReferenceEquals(current, route[i]))
                return false;
        return true;
    }

    internal async Task<InspectorCollectionEditDraft?> OpenResultCollectionAsync(ResultCollectionContext context,
        CancellationToken token)
    {
        var session = context.Runspace.Session;
        var snapshot = await session.InspectObjectAsync(context.Output, previewOnly: false, debuggerStop: null,
            debuggerFrame: 0, token).ConfigureAwait(false);
        return snapshot is { IsPreview: false }
            ? await session.OpenResultCollectionEditAsync(context.Output, snapshot, context.Path, context.Container,
                context.Expected, token).ConfigureAwait(false) : null;
    }

    internal async Task<string?> ApplyResultCollectionAsync(ResultCollectionContext context, InspectorCollectionEditDraft draft,
        InspectorCollectionEditSubmission submission, CancellationToken token)
    {
        if (!IsResultCollectionCurrent(context)) return "The captured collection changed. Reopen Edit Collection Items.";
        var result = await SubmitCollectionEditAsync(context.Runspace, draft, submission, token).ConfigureAwait(false);
        if (result.Snapshot is null) return result.Error ?? "Could not apply the collection changes.";
        if (PrepareResultsCollectionUpdate(result) is { } edit)
        {
            await _uiDispatcher.InvokeAsync(() =>
            {
                var runspace = context.Runspace;
                RefreshResultsAfterCollectionEdit(runspace, context.History, edit);
                if (!IsResultCollectionViewCurrent(context) || runspace.SelectedInspectorTarget is not { } target) return;
                var row = context.Route[^1];
                if (!runspace.IsInspectorSelectionLocked && target.SourceKind == "Results hierarchy" &&
                    ReferenceEquals(runspace.SelectedHierarchicalResultNode, row) && ReferenceEquals(target.RawValue, context.Expected) &&
                    ReferenceEquals(row.RawValue, result.Replacement?.Value) && row.RawValue is { } replacement)
                {
                    EnsureInspectorTarget(runspace, replacement, "Results hierarchy", row.Name, select: true);
                }
                else if ((ReferenceEquals(target.RawValue, context.Output) || ReferenceEquals(target.RawValue, edit.Owner)) &&
                    ReferenceEquals(runspace.InspectedTarget, target))
                {
                    UpdateInspectorFromTarget(runspace, force: true);
                }
            });
        }
        return null;
    }

    internal sealed record ResultCollectionContext(RunspaceTabViewModel Runspace, CancellationTokenSource History,
        HierarchicalTreeDataGridSource<HierarchicalResultNodeViewModel> Source, IndexPath RowPath, HierarchicalResultNodeViewModel[] Route,
        string Path, object Output, object Container, object Expected);
}
