using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private long _inspectorCollectionPagingRevision;

    internal async Task<bool> LoadInspectorCollectionPageAsync(RunspaceTabViewModel runspace, PropertyNodeViewModel marker)
    {
        if (runspace.InspectorCollectionPageRequest is not null || marker.CollectionContinuation is not { } continuation ||
            runspace.CurrentInspectorSnapshot is not { } snapshot || runspace.InspectedTarget is not { } target ||
            runspace.FindInspectorPageParent(marker) is not { } branch)
        {
            return false;
        }

        var stop = runspace.CurrentDebuggerStop;
        var frame = runspace.SelectedCallStackFrame;
        var context = runspace.DebuggerCommandContextVersion;
        var revision = _inspectorCollectionPagingRevision;
        bool IsCurrent() => !_isDisposing && revision == _inspectorCollectionPagingRevision && ReferenceEquals(SelectedRunspace, runspace) &&
            ReferenceEquals(runspace.InspectedTarget, target) && ReferenceEquals(runspace.CurrentInspectorSnapshot, snapshot) &&
            ReferenceEquals(runspace.CurrentDebuggerStop, stop) && ReferenceEquals(runspace.SelectedCallStackFrame, frame) &&
            (stop is null || runspace.DebuggerCommandContextVersion == context) &&
            !runspace.IsWatchResumePending && runspace.InspectionRequest is null && !runspace.IsReadingInspectorProperty &&
            string.IsNullOrWhiteSpace(runspace.InspectorSearchText);
        if (!IsCurrent())
        {
            return false;
        }

        runspace.InspectorCollectionPageRequest = marker;
        marker.IsLoadingCollectionPage = true;
        try
        {
            ObjectInspectionCollectionPage page;
            try
            {
                page = await Task.Run(continuation.ReadNext).ConfigureAwait(false);
            }
            catch (Exception)
            {
                page = new([], null, "Could not read more items. Refresh Properties to try again.");
            }

            var applied = false;
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (IsCurrent() && runspace.AppendInspectorCollectionPage(snapshot, branch, marker, continuation, page))
                {
                    applied = true;
                    runspace.RefreshInlineInspectorSheet();
                    runspace.InspectorStatsText = $"{runspace.InspectorEntries.Count} summary entries \u2022 {CountPropertyNodes(runspace.PropertyTree)} tree nodes";
                }
            });
            return applied;
        }
        finally
        {
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (ReferenceEquals(runspace.InspectorCollectionPageRequest, marker))
                {
                    runspace.InspectorCollectionPageRequest = null;
                }
                marker.IsLoadingCollectionPage = false;
            });
        }
    }
}
