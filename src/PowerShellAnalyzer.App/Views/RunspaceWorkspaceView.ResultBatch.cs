using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Selection;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private const int MaximumResultClipboardCharacters = 2_000_000;

    private sealed record GroupedResultBatch(HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> Source,
        ResultTreeNodeViewModel[] Outputs)
    {
        public bool IsOverLimit => Outputs.Length > MaximumStoredGroup;
    }

    private GroupedResultBatch? CaptureGroupedResultBatch(TreeDataGrid grid, IRow? menuRow = null)
    {
        if (!ReferenceEquals(grid, ResultsTreeGrid) ||
            grid.Source is not HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> { RowSelection: { Count: > 1 } selection } source ||
            menuRow is not null && (menuRow is not IModelIndexableRow indexed || !selection.IsSelected(indexed.ModelIndexPath)))
            return null;

        var outputs = new List<ResultTreeNodeViewModel>();
        foreach (var path in selection.SelectedIndexes.Order())
        {
            if (GroupedResultSelection.IsVisible(source, path) &&
                source.TryGetModelAt(path, out var item) && item is { Row: not null })
            {
                outputs.Add(item);
                if (outputs.Count > MaximumStoredGroup) break;
            }
        }
        return outputs.Count > 1 ? new(source, outputs.ToArray()) : null;
    }

    private bool IsCurrentGroupedResultBatch(TreeDataGrid grid, RunspaceTabViewModel runspace, GroupedResultBatch batch) =>
        IsCurrentResultActionGrid(grid, runspace) && ReferenceEquals(grid.Source, batch.Source) &&
        CaptureGroupedResultBatch(grid) is { } current &&
        batch.Outputs.SequenceEqual(current.Outputs, ReferenceEqualityComparer.Instance);

    private async Task CopyGroupedResultBatchAsync(GroupedResultBatch batch)
    {
        if (batch.IsOverLimit)
        {
            if (_viewModel is { } owner) owner.StatusText = $"Select up to {MaximumStoredGroup:N0} outputs to copy together.";
            return;
        }

        var text = new StringBuilder();
        for (var index = 0; index < batch.Outputs.Length; index++)
        {
            var line = CapturedRowClipboardText.Format(batch.Outputs[index], batch.Source);
            var separatorLength = index == 0 ? 0 : 1;
            if (line.Length > MaximumResultClipboardCharacters - text.Length - separatorLength)
            {
                if (_viewModel is { } owner) owner.StatusText = "The selection exceeds the clipboard size limit. Select fewer rows or use CSV export.";
                return;
            }
            if (index > 0) text.Append('\n');
            text.Append(line);
        }
        await CopyCapturedRowTextAsync(text.ToString());
    }

    private async Task StoreGroupedResultBatchAsync(TreeDataGrid grid, RunspaceTabViewModel runspace, GroupedResultBatch batch)
    {
        if (batch.IsOverLimit || !IsCurrentGroupedResultBatch(grid, runspace, batch) ||
            !CanStoreResultVariable(runspace, batch.Outputs[0]) ||
            this.FindAncestorOfType<MainWindow>() is not { DataContext: MainWindowViewModel owner } window)
            return;

        var selection = (ITreeDataGridRowSelectionModel)batch.Source.RowSelection!;
        var history = runspace.ResultHistory;
        var selected = batch.Outputs.Select(node => node.Row!.Source).ToArray();
        using var lifetime = new CancellationTokenSource();
        void SelectionChanged(object? sender, EventArgs args) => lifetime.Cancel();
        selection.SelectionChanged += SelectionChanged;
        try
        {
            await StoreCapturedResultsAsync(window, owner, runspace, history, selected,
                $"{selected.Length:N0} selected outputs in grid order", selected.Length,
                () => CanStoreResultVariable(runspace, batch.Outputs[0]) && IsCurrentGroupedResultBatch(grid, runspace, batch),
                fromMarks: false, title: "Store Selected Outputs in Variable", targetLifetime: lifetime.Token);
        }
        finally
        {
            selection.SelectionChanged -= SelectionChanged;
        }
    }

    private async Task VisualizeGroupedResultBatchAsync(MainWindow window, TreeDataGrid grid, RunspaceTabViewModel runspace,
        GroupedResultBatch batch, bool asChart)
    {
        if (!IsCurrentGroupedResultBatch(grid, runspace, batch)) return;

        var selection = (ITreeDataGridRowSelectionModel)batch.Source.RowSelection!;
        var rows = batch.Outputs.Select(node => node.Row!).ToArray();
        using var lifetime = new CancellationTokenSource();
        selection.SelectionChanged += SelectionChanged;
        try
        {
            if (asChart)
                await window.ShowResultChartAsync(runspace, batch.Source, selectedRows: rows, selectionLifetime: lifetime.Token);
            else
                await window.ShowResultsHtmlAsync(runspace, batch.Source, selectedRows: rows, selectionLifetime: lifetime.Token);
        }
        finally
        {
            selection.SelectionChanged -= SelectionChanged;
        }

        void SelectionChanged(object? sender, EventArgs args) => lifetime.Cancel();
    }
}
