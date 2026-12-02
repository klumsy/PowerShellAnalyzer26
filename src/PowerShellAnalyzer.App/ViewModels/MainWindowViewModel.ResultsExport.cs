using CommunityToolkit.Mvvm.Input;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

internal interface IResultsExportInteraction
{
    Task<string?> PickResultsExportPathAsync(string suggestedName);
    Task<string?> PickResultsSnapshotSavePathAsync(string suggestedName);
    Task<string?> PickChartImageSavePathAsync(string suggestedName);
}

public sealed partial class MainWindowViewModel
{
    private IResultsExportInteraction? _resultsExportInteraction;

    internal IResultsExportInteraction? ResultsExportInteraction
    {
        get => _resultsExportInteraction;
        set
        {
            _resultsExportInteraction = value;
            ExportGroupedResultsCommand.NotifyCanExecuteChanged();
            SaveResultsSnapshotCommand.NotifyCanExecuteChanged();
            ExportChartImageCommand.NotifyCanExecuteChanged();
        }
    }

    public IAsyncRelayCommand ExportGroupedResultsCommand { get; }

    private bool CanExportGroupedResults() => !_isDisposing && ResultsExportInteraction is not null &&
        SelectedRunspace is { SelectedWorkspaceTab: RunspaceWorkspaceTab.ResultsExplorer, ShowGroupedResults: true,
            IsBusy: false, IsDebuggerStopped: false, IsGroupedResultsUpdating: false, VisibleResultRows.Count: > 0, GroupedResultsTreeSource: not null };

    private async Task ExportGroupedResultsAsync(CancellationToken cancellationToken)
    {
        if (!CanExportGroupedResults() || SelectedRunspace is not { GroupedResultsTreeSource: { } source } runspace ||
            ResultsExportInteraction is not { } interaction)
        {
            return;
        }

        var history = runspace.ResultHistory;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(history.Token, cancellationToken);
        try
        {
            var path = await interaction.PickResultsExportPathAsync($"results-{runspace.Name}-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
            if (path is null || request.IsCancellationRequested || !CanExportGroupedResults() ||
                !ReferenceEquals(interaction, ResultsExportInteraction) || !ReferenceEquals(SelectedRunspace, runspace) ||
                !ReferenceEquals(runspace.ResultHistory, history) || !ReferenceEquals(runspace.GroupedResultsTreeSource, source))
            {
                return;
            }
            if (!Path.IsPathFullyQualified(path))
            {
                throw new IOException("Choose a local file name.");
            }

            var columns = runspace.GetDisplayedGroupedResultColumns();
            var rows = new List<ResultTableRow>(runspace.VisibleResultRows.Count);
            CaptureRows(source.Items, rows);
            await _workspaceFileService.WriteNewResultsCsvAsync(path, columns, rows, request.Token);
            if (!_isDisposing && Runspaces.Contains(runspace))
            {
                await ReportArtifactStatusAsync(runspace, $"Exported {rows.Count:N0} results to {path}");
            }
        }
        catch (OperationCanceledException)
        {
            // Do not publish anything if the captured result history was retired before the write.
        }
        catch (Exception error) when (IsWorkspaceFileError(error))
        {
            if (!_isDisposing && Runspaces.Contains(runspace) && !request.IsCancellationRequested)
            {
                await ReportArtifactStatusAsync(runspace, $"Could not export results. Choose a new file name. {error.Message}");
            }
        }

        static void CaptureRows(IEnumerable<ResultTreeNodeViewModel> nodes, List<ResultTableRow> rows)
        {
            foreach (var node in nodes)
            {
                if (node.Row is { } row)
                {
                    rows.Add(row);
                }
                else
                {
                    CaptureRows(node.Children, rows);
                }
            }
        }
    }
}
