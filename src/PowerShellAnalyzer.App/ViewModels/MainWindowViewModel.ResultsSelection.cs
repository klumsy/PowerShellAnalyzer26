using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private void ClearResultPresentation(RunspaceTabViewModel runspace)
    {
        _resultPresentationSync.Add(runspace);
        try
        {
            runspace.GroupedResultsTreeSource = null;
            runspace.HierarchicalResultRoots.Clear();
            runspace.RenderedResultGrouping = null;
            runspace.ResultRows.Clear();
            runspace.VisibleResultRows.Clear();
            runspace.VisibleResultColumns.Clear();
            runspace.ResultGroups.Clear();
            ReplaceCollection(runspace.ResultGroupingOptions,
                [RunspaceTabViewModel.NoResultGrouping, RunspaceTabViewModel.TypeResultGrouping]);
            ReplaceCollection(runspace.ResultSortColumns, ["Type"]);
            runspace.SelectedResultGrouping = RunspaceTabViewModel.TypeResultGrouping;
            runspace.SelectedResultSortColumn = "Type";
            runspace.IsResultSortDescending = false;
        }
        finally
        {
            _resultPresentationSync.Remove(runspace);
        }

        ApplyActiveResultSelection(runspace, inspect: false);
    }

    private void RefreshGroupedResultsTree(RunspaceTabViewModel runspace, IReadOnlyList<ResultTableRow> sortedRows)
    {
        var prior = runspace.GroupedResultsTreeSource;
        var priorSelection = prior?.RowSelection?.SelectedItem;
        var selectedRow = priorSelection?.Row;
        var sameGrouping = runspace.RenderedResultGrouping == runspace.SelectedResultGrouping;
        var expandedKeys = sameGrouping && prior is not null &&
            runspace.SelectedResultGrouping != RunspaceTabViewModel.NoResultGrouping
            ? prior.Rows.OfType<HierarchicalRow<ResultTreeNodeViewModel>>()
                .Where(row => row.Model.IsGroup && row.IsExpanded)
                .Select(row => row.Model.GroupKey).ToHashSet(StringComparer.Ordinal)
            : null;
        var nodes = BuildResultTreeNodes(runspace, sortedRows).ToArray();
        var source = CreateResultsTreeSource(runspace.VisibleResultColumns, nodes);
        var selectedPath = default(IndexPath);

        for (var i = 0; i < nodes.Length; i++)
        {
            var node = nodes[i];
            if (!node.IsGroup)
            {
                if (selectedRow is not null && node.Row?.OutputIndex == selectedRow.OutputIndex)
                {
                    selectedPath = new IndexPath(i);
                }
                continue;
            }

            if (expandedKeys?.Contains(node.GroupKey) == true)
            {
                source.Expand(i);
            }

            if (selectedRow is not null)
            {
                for (var j = 0; j < node.Children.Count; j++)
                {
                    if (node.Children[j].Row?.OutputIndex == selectedRow.OutputIndex)
                    {
                        source.Expand(i);
                        selectedPath = new IndexPath(i, j);
                        break;
                    }
                }
            }
            else if (sameGrouping && priorSelection?.GroupKey == node.GroupKey)
            {
                selectedPath = new IndexPath(i);
            }
        }

        if (selectedPath.Count > 0)
        {
            source.RowSelection!.SelectedIndex = selectedPath;
        }

        TrackResultSelection(runspace, source, ResultExplorerMode.Grouped);
        runspace.RenderedResultGrouping = runspace.SelectedResultGrouping;
        runspace.GroupedResultsTreeSource = source;
    }

    private void AppendHierarchicalResults(RunspaceTabViewModel runspace)
    {
        // Grouping and sorting don't affect the hierarchy. Keep its real rows and expansion while output streams in.
        var roots = runspace.HierarchicalResultRoots;
        for (var i = roots.Count; i < runspace.ResultRows.Count; i++)
        {
            roots.Add(BuildHierarchicalResultTreeNode(i.ToString(), runspace.ResultRows[i], depth: 0, maxDepth: 4,
                maxChildren: 24, new HashSet<object>(ReferenceEqualityComparer.Instance)));
        }
    }

    private void TrackResultSelection<T>(
        RunspaceTabViewModel runspace, HierarchicalTreeDataGridSource<T> source, ResultExplorerMode mode) where T : class
    {
        bool IsCurrent() => runspace.SelectedResultExplorerMode == mode &&
            !_resultPresentationSync.Contains(runspace) &&
            (mode == ResultExplorerMode.Grouped
                ? ReferenceEquals(source, runspace.GroupedResultsTreeSource)
                : ReferenceEquals(source, runspace.HierarchicalResultsTreeSource));

        var selection = source.RowSelection!;
        selection.SelectionChanged += (_, _) =>
        {
            if (IsCurrent())
            {
                ApplyActiveResultSelection(runspace, inspect: true);
            }
        };
        source.RowCollapsed += (_, args) =>
        {
            var path = args.Row.ModelIndexPath;
            if (IsCurrent() && path.IsAncestorOf(selection.SelectedIndex))
            {
                selection.SelectedIndex = path;
            }
        };
    }

    private void ApplyActiveResultSelection(RunspaceTabViewModel runspace, bool inspect)
    {
        if (runspace.IsHierarchicalResultsMode)
        {
            var node = runspace.HierarchicalResultsTreeSource?.RowSelection?.SelectedItem;
            runspace.SelectedResultGroup = null;
            runspace.SelectedResultRow = null;
            runspace.SelectedHierarchicalResultNode = node;
            if (inspect && !runspace.IsDebuggerStopped && node?.RawValue is { } value)
            {
                EnsureInspectorTarget(runspace, value, "Results hierarchy", node.Name, select: true);
            }
        }
        else
        {
            var source = runspace.GroupedResultsTreeSource;
            var selection = source?.RowSelection;
            var node = selection?.SelectedItem;
            var group = node is { IsGroup: true } ? node : null;
            if (selection?.SelectedIndex is { Count: > 1 } index &&
                source!.TryGetModelAt(new IndexPath(index[0]), out var parent))
            {
                group = parent;
            }

            runspace.SelectedHierarchicalResultNode = null;
            runspace.SelectedResultGroup = group is null ? null : runspace.ResultGroups.FirstOrDefault(
                item => string.Equals(item.Name, group.GroupKey, StringComparison.Ordinal));
            runspace.SelectedResultRow = node?.Row;
            if (inspect && !runspace.IsDebuggerStopped && node?.Row?.Source is { } value)
            {
                EnsureInspectorTarget(runspace, value, "Results grid", "Selected result row", select: true);
            }
        }

        UpdateResultPresentationSummary(runspace);
    }
}
