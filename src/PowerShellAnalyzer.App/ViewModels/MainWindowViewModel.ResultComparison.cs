using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private bool IsCurrentResultRunspace(RunspaceTabViewModel runspace) => !_isDisposing && !runspace.IsRetired &&
        ReferenceEquals(SelectedRunspace, runspace) && runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.ResultsExplorer &&
        !runspace.IsTraceResultsMode;

    internal async Task<InspectorComparisonViewModel?> CompareResultPropertiesAsync(RunspaceTabViewModel runspace,
        CancellationTokenSource history, ResultTableRow baseline, string baselineLabel, ResultTableRow current,
        string currentLabel, CancellationToken token)
    {
        if (baseline.OutputIndex == current.OutputIndex || !IsCurrent()) return null;
        var pair = await runspace.Session.CompareStoredOutputsAsync(baselineLabel, baseline.Source, currentLabel, current.Source, token);
        return pair is not null && IsCurrent()
            ? new(pair.Baseline, pair.Current, pair.Rows, isResultComparison: true)
            : null;

        bool IsCurrent() => !token.IsCancellationRequested && !history.IsCancellationRequested &&
            IsCurrentResultRunspace(runspace) && !runspace.IsBusy && !runspace.IsDebuggerStopped &&
            ReferenceEquals(runspace.ResultHistory, history) && runspace.CachedResultProjection is { } table &&
            HasExactOutput(table.Rows, baseline) && HasExactOutput(table.Rows, current);

        bool HasExactOutput(IReadOnlyList<ResultTableRow> rows, ResultTableRow row) =>
            (uint)row.OutputIndex < (uint)rows.Count && row.OutputIndex < runspace.ResultRows.Count &&
            ReferenceEquals(row, rows[row.OutputIndex]) && ReferenceEquals(row.Source, runspace.ResultRows[row.OutputIndex]);
    }
}
