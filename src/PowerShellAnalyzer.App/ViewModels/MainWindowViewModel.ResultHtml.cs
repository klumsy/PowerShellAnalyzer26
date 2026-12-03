using Avalonia.Controls;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private bool _buildingResultsHtml;

    internal async Task PreviewResultsHtmlAsync(RunspaceTabViewModel runspace,
        HierarchicalTreeDataGridSource<ResultTreeNodeViewModel>? expected, ResultTreeNodeViewModel? group, Func<bool> ownerIsCurrent,
        IReadOnlyList<ResultTableRow>? selectedRows = null, CancellationToken selectionLifetime = default)
    {
        if (_buildingResultsHtml || selectionLifetime.IsCancellationRequested || !ownerIsCurrent() || !CanChartGroupedResults(runspace) ||
            runspace.GroupedResultsTreeSource is not { } source || expected is not null && !ReferenceEquals(source, expected)) return;

        var history = runspace.ResultHistory;
        var columns = runspace.GetDisplayedGroupedResultColumns();
        var count = selectedRows?.Count ?? runspace.VisibleResultRows.Count;
        IReadOnlyList<ResultTreeNodeViewModel> roots = selectedRows is null
            ? source.Items as IReadOnlyList<ResultTreeNodeViewModel> ?? source.Items.ToArray() : [];
        IReadOnlyList<ResultTreeNodeViewModel> trail = [];
        if (group is not null)
        {
            if (group.GroupPath is not { } path || FindTrail(path, roots) is not { } found || !ReferenceEquals(found[^1], group)) return;
            trail = found;
            roots = [group];
            count = group.GroupItemCount ?? 0;
        }
        var scope = selectedRows is not null ? $"Selected results in {runspace.Name}" : group is null
            ? $"Matching results in {runspace.Name}" : string.Join(" / ", trail.Select(ResultSummaryDraft.Caption));
        var parent = trail.Count > 1 ? string.Join(" / ", trail.Take(trail.Count - 1).Select(ResultSummaryDraft.Caption)) : null;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(history.Token, selectionLifetime);
        var token = lifetime.Token;
        _buildingResultsHtml = true;
        try
        {
            var report = await Task.Run(() => ResultsHtmlReport.Build(scope, count, columns, selectedRows is null
                ? ReadRows(roots, parent, token) : selectedRows.Select(row => (0, (string?)null, row)), token), token);
            if (report is null || token.IsCancellationRequested || !ownerIsCurrent() || !CanChartGroupedResults(runspace) ||
                !ReferenceEquals(runspace.GroupedResultsTreeSource, source) || !ReferenceEquals(runspace.ResultHistory, history) ||
                !columns.SequenceEqual(runspace.GetDisplayedGroupedResultColumns(), StringComparer.Ordinal)) return;

            runspace.ShowResultsHtml(report, report.Blocks.Select(ToHtmlBlockViewModel).ToArray());
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Html;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { _buildingResultsHtml = false; }
    }

    internal async Task SaveResultsHtmlAsync(RunspaceTabViewModel runspace, ResultsHtmlReport report, string path)
    {
        if (_isDisposing || !ReferenceEquals(SelectedRunspace, runspace) || !ReferenceEquals(runspace.ActiveResultsHtml, report)) return;
        var token = runspace.ResultHistory.Token;
        try
        {
            if (!Path.IsPathFullyQualified(path)) throw new IOException("Choose a local file name.");
            await Task.Run(() => SourcePublicationFiles.WriteNewAsync(path, report.Document, token), token);
            if (!_isDisposing && !runspace.IsRetired && !token.IsCancellationRequested)
                await ReportArtifactStatusAsync(runspace, $"Saved results report to {path}");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsWorkspaceFileError(error))
        {
            if (!_isDisposing && !runspace.IsRetired && !token.IsCancellationRequested)
                await ReportArtifactStatusAsync(runspace, $"Could not save the results report. Choose a new file name. {error.Message}");
        }
    }

    private static IEnumerable<(int SectionId, string? Section, ResultTableRow Row)> ReadRows(
        IReadOnlyList<ResultTreeNodeViewModel> roots, string? parent, CancellationToken token)
    {
        var nextId = 0;
        return Visit(roots, parent, nextId);

        IEnumerable<(int SectionId, string? Section, ResultTableRow Row)> Visit(
            IReadOnlyList<ResultTreeNodeViewModel> nodes, string? caption, int section)
        {
            foreach (var node in nodes)
            {
                token.ThrowIfCancellationRequested();
                if (node.Row is { } row) yield return (section, caption, row);
                else
                {
                    var label = ResultSummaryDraft.Caption(node);
                    var childCaption = caption is null ? label : $"{caption} / {label}";
                    foreach (var entry in Visit(node.Children, childCaption, ++nextId)) yield return entry;
                }
            }
        }
    }
}
