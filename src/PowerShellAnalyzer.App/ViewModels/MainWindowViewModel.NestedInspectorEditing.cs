using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal NestedInspectorEditContext? CaptureNestedInspectorEdit(object row)
    {
        var path = row switch
        {
            InspectorInlineRowViewModel { Node.CanEditNestedNote: true } inline => inline.Node.CapturedPath,
            PropertyNodeViewModel { TreeEditKind: InspectorTreeEditKind.Value } node => node.CapturedPath,
            _ => null
        };
        if (path is null ||
            SelectedRunspace is not { InspectedTarget: { } target,
                InspectorSessionSnapshot: { IsPreview: false } snapshot } runspace)
            return null;

        var context = new NestedInspectorEditContext(runspace, target, snapshot, row, path, runspace.CurrentDebuggerStop);
        return IsNestedInspectorEditCurrent(context) ? context : null;
    }

    internal bool IsNestedInspectorEditCurrent(NestedInspectorEditContext context)
    {
        var runspace = context.Runspace;
        return !_isDisposing && ReferenceEquals(SelectedRunspace, runspace) &&
            ReferenceEquals(runspace.SelectedInspectorTarget, context.Target) &&
            ReferenceEquals(runspace.InspectedTarget, context.Target) &&
            ReferenceEquals(runspace.InspectorSessionSnapshot, context.Snapshot) &&
            ReferenceEquals(runspace.CurrentDebuggerStop, context.Stop) &&
            runspace.InspectionRequest is null && !runspace.IsWatchResumePending && CanInspectTargetLive(runspace, context.Target) &&
            (context.Row switch
            {
                InspectorInlineRowViewModel inline => runspace.InlineSelectionPath == context.Path &&
                    ReferenceEquals(runspace.FindInlineSheetRow(context.Path), inline),
                PropertyNodeViewModel node => context.Target.DebuggerScope is null &&
                    runspace.InspectorSelectionSource == InspectorSelectionOrigin.Tree &&
                    ReferenceEquals(runspace.SelectedPropertyNode, node) &&
                    ReferenceEquals(runspace.FindInspectorTreeNode(context.Path), node),
                _ => false
            });
    }

    internal async Task<string?> ApplyNestedInspectorEditAsync(NestedInspectorEditContext context, InspectorNestedNoteDraft draft,
        string text, CancellationToken token)
    {
        if (!IsNestedInspectorEditCurrent(context)) return "The property is no longer selected.";
        var runspace = context.Runspace;
        var history = runspace.ResultHistory;
        var projection = runspace.CurrentInspectorSnapshot;
        var result = await runspace.Session.ApplyInspectorNestedNoteEditAsync(draft, text, token).ConfigureAwait(false);
        if (result.Snapshot is not { } updated) return result.Error ?? "Could not set the property.";
        if (ReferenceEquals(updated, context.Snapshot)) return null;

        await _uiDispatcher.InvokeAsync(() =>
        {
            var refreshScopes = !_isDisposing && runspace.IsDebuggerStopped && !runspace.IsRetired && !runspace.IsWatchResumePending &&
                context.Stop is not null && ReferenceEquals(runspace.CurrentDebuggerStop, context.Stop) && result.RefreshedStop is { };
            context.IsPublishing = true;
            try
            {
                ObjectInspectionSnapshot? updatedInspector = null;
                if (!token.IsCancellationRequested && IsNestedInspectorEditCurrent(context))
                {
                    runspace.InspectorEvaluatesDeferred = false;
                    runspace.InspectionStatus = updated.HasDeferredReads ? RunspaceTabViewModel.DeferredInspectionStatus : string.Empty;
                    var displayed = ReferenceEquals(projection, context.Snapshot) || projection is null ||
                        result is not { Owner: { } edited, Confirmed: { } member } ? null :
                        ObjectInspectionService.ReplaceCapturedNestedScalar(projection, edited, member, draft.Original);
                    ApplyInspectorSnapshot(runspace, updated, CaptureInspectorSelection(runspace), displaySnapshot: displayed);
                    updatedInspector = updated;
                }
                if (refreshScopes) RefreshDebuggerScopes(runspace, result.RefreshedStop!, updatedInspector);
            }
            finally { context.IsPublishing = false; }
            if (_isDisposing || history.IsCancellationRequested || !ReferenceEquals(runspace.ResultHistory, history) ||
                result is not { Owner: { } owner, Confirmed: { RawValue: { } value } confirmed })
                return;

            var target = runspace.FindInspectorTarget(owner);
            RefreshHierarchyAfterNoteEdit(runspace, history, owner, result.PreviousOwnerSnapshot, confirmed, result.OwnerCaption, target);
            RefreshCapturedResultTable(runspace, table =>
                ResultTableProjectionService.ReplaceCapturedScalar(table, owner, confirmed.Name, draft.Original, value));
        });
        return null;
    }

    internal sealed record NestedInspectorEditContext(RunspaceTabViewModel Runspace, InspectorTargetViewModel Target,
        ObjectInspectionSnapshot Snapshot, object Row, string Path, DebugStopInfo? Stop)
    {
        internal bool IsPublishing { get; set; }
    }
}
