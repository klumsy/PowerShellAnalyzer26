using Avalonia.Controls;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal bool IsCurrentMarkedRunspace(RunspaceTabViewModel runspace) => !_isDisposing && !runspace.IsRetired &&
        ReferenceEquals(SelectedRunspace, runspace) && runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.ResultsExplorer &&
        !runspace.IsTraceResultsMode;

    internal bool TryChangeResultMark(RunspaceTabViewModel runspace, int index, bool marked)
    {
        if (!IsCurrentMarkedRunspace(runspace) || index < 0 || index >= runspace.ResultRows.Count)
            return false;
        if (!runspace.SetResultMarked(index, marked))
        {
            if (marked && !runspace.IsResultMarked(index))
                StatusText = $"Mark up to {RunspaceTabViewModel.MarkedResultLimit:N0} results. Remove a mark to collect another.";
            return false;
        }
        ApplyResultMark(runspace, index, marked);
        return true;
    }

    internal void ClearCurrentRunspaceResultMarks(RunspaceTabViewModel runspace)
    {
        if (!IsCurrentMarkedRunspace(runspace)) return;
        var indexes = runspace.MarkedResultIndexes.ToArray();
        runspace.ClearResultMarks();
        foreach (var index in indexes) ApplyResultMark(runspace, index, marked: false);
    }

    private void ApplyResultMark(RunspaceTabViewModel runspace, int index, bool marked)
    {
        if (index < runspace.HierarchicalResultRoots.Count)
            runspace.HierarchicalResultRoots[index].IsMarked = marked;
        if (runspace.GroupedResultsTreeSource is { } grouped && TryGetGroupedOutputPath(grouped, index, out IndexPath path) &&
            grouped.TryGetModelAt(path, out var node) && node?.Row?.OutputIndex == index)
            node.IsMarked = marked;
    }

    internal MarkedResultReview? CaptureMarkedResults(RunspaceTabViewModel runspace)
    {
        if (!IsCurrentMarkedRunspace(runspace) || !runspace.HasMarkedResults ||
            runspace.CachedResultProjection is not { } table)
            return null;
        var selected = new List<ResultTableRow>(runspace.MarkedResultCount);
        foreach (var index in runspace.MarkedResultIndexes)
        {
            if (index >= table.Rows.Count || index >= runspace.ResultRows.Count ||
                table.Rows[index] is not { } row || row.OutputIndex != index ||
                !ReferenceEquals(row.Source, runspace.ResultRows[index]))
                return null;
            selected.Add(row);
        }
        return new(runspace.ResultHistory, runspace.ResultMarkRevision, selected.ToArray(), runspace.GetDisplayedGroupedResultColumns());
    }

    internal bool IsCurrentMarkedResultReview(RunspaceTabViewModel runspace, MarkedResultReview review) =>
        IsCurrentMarkedRunspace(runspace) && !runspace.IsBusy && !runspace.IsDebuggerStopped &&
        ReferenceEquals(runspace.ResultHistory, review.History) && runspace.ResultMarkRevision == review.Revision;

    internal async Task<InspectorComparisonViewModel?> CompareMarkedResultPropertiesAsync(RunspaceTabViewModel runspace,
        MarkedResultReview review, string baselineLabel, string currentLabel, CancellationToken token)
    {
        if (review.Rows is not [var baseline, var current] || !IsCurrent()) return null;
        var pair = await runspace.Session.CompareStoredOutputsAsync(baselineLabel, baseline.Source, currentLabel, current.Source, token);
        return pair is not null && IsCurrent()
            ? new InspectorComparisonViewModel(pair.Baseline, pair.Current, pair.Rows, isMarkedResults: true)
            : null;

        bool IsCurrent() => !token.IsCancellationRequested && IsCurrentMarkedResultReview(runspace, review) &&
            runspace.CachedResultProjection is { } table && review.Rows.All(row => row.OutputIndex >= 0 &&
                row.OutputIndex < table.Rows.Count && row.OutputIndex < runspace.ResultRows.Count &&
                ReferenceEquals(row, table.Rows[row.OutputIndex]) && ReferenceEquals(row.Source, runspace.ResultRows[row.OutputIndex]));
    }

    internal async Task ExportMarkedResultCsvAsync(RunspaceTabViewModel runspace, MarkedResultReview review,
        CancellationToken cancellationToken)
    {
        if (!IsCurrentMarkedResultReview(runspace, review) || review.Columns.Length == 0 ||
            ResultsExportInteraction is not { } interaction) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(review.History.Token, cancellationToken);
        try
        {
            var path = await interaction.PickResultsExportPathAsync($"marked-results-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
            if (path is null || request.IsCancellationRequested || !ReferenceEquals(ResultsExportInteraction, interaction) ||
                !IsCurrentMarkedResultReview(runspace, review))
                return;
            if (!Path.IsPathFullyQualified(path)) throw new IOException("Choose a local file name.");
            await _workspaceFileService.WriteNewResultsCsvAsync(path, review.Columns, review.Rows, request.Token);
            await ReportArtifactStatusAsync(runspace, $"Exported {review.Rows.Length:N0} marked results to {path}");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (IsWorkspaceFileError(error))
        {
            if (!request.IsCancellationRequested)
                await ReportArtifactStatusAsync(runspace, $"Could not export marked results. {error.Message}");
        }
    }
}

internal sealed record MarkedResultReview(CancellationTokenSource History, long Revision, ResultTableRow[] Rows, string[] Columns);
