using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private const int MaxRememberedResultColumnWidths = 128;
    private const int MaxHiddenResultColumns = 128;
    private readonly Dictionary<string, GridLength> _groupedResultColumnWidths = new(StringComparer.Ordinal);
    private readonly HashSet<string> _hiddenGroupedResultColumns = new(StringComparer.Ordinal);

    internal string[] GetDisplayedGroupedResultColumns()
    {
        var displayed = VisibleResultColumns.Where(column => !_hiddenGroupedResultColumns.Contains(column)).ToArray();
        // A different output schema can contain only names hidden in a prior result.
        return displayed.Length == 0 && VisibleResultColumns.Count > 0 ? [VisibleResultColumns[0]] : displayed;
    }

    internal bool SetGroupedResultColumnVisible(string name, bool visible)
    {
        if (!VisibleResultColumns.Contains(name))
        {
            return false;
        }

        if (visible)
        {
            return _hiddenGroupedResultColumns.Remove(name);
        }

        if (_hiddenGroupedResultColumns.Contains(name) || GetDisplayedGroupedResultColumns().Length <= 1)
        {
            return false;
        }

        if (_hiddenGroupedResultColumns.Count == MaxHiddenResultColumns)
        {
            _hiddenGroupedResultColumns.Remove(_hiddenGroupedResultColumns.First());
        }
        return _hiddenGroupedResultColumns.Add(name);
    }

    internal bool ShowAllGroupedResultColumns()
    {
        if (_hiddenGroupedResultColumns.Count == 0)
        {
            return false;
        }
        _hiddenGroupedResultColumns.Clear();
        return true;
    }

    internal static GridLength DefaultResultColumnWidth(bool hierarchical, int index) =>
        new(hierarchical ? index switch { 0 => 1, 2 => 0.86, _ => 0.64 } : index == 0 ? 1.45 : 1, GridUnitType.Star);

    internal static double MinimumResultColumnWidth(bool hierarchical, int index) =>
        hierarchical ? index switch { 0 => 100, 2 => 86, _ => 64 } : index == 0 ? 156 : 96;

    internal void RememberGroupedResultColumnWidths()
    {
        if (GroupedResultsTreeSource is null || VisibleResultColumns.Count == 0)
        {
            return;
        }

        foreach (var column in GroupedResultsTreeSource.Columns)
        {
            if (column.Header is not string name)
            {
                continue;
            }
            if (column.Width.IsStar)
            {
                _groupedResultColumnWidths.Remove(name);
                continue;
            }
            if (_groupedResultColumnWidths.Count == MaxRememberedResultColumnWidths && !_groupedResultColumnWidths.ContainsKey(name))
            {
                _groupedResultColumnWidths.Remove(_groupedResultColumnWidths.Keys.First());
            }
            _groupedResultColumnWidths[name] = column.Width;
        }
    }

    internal void RestoreGroupedResultColumnWidths(IColumns columns)
    {
        for (var index = 0; index < columns.Count; index++)
        {
            if (columns[index].Header is string name && _groupedResultColumnWidths.TryGetValue(name, out var width))
            {
                columns.SetColumnWidth(index, width);
            }
        }
    }

    internal void ResetResultColumnSizing()
    {
        _groupedResultColumnWidths.Clear();
        Reset(GroupedResultsTreeSource?.Columns, hierarchical: false);
        Reset(HierarchicalResultsTreeSource?.Columns, hierarchical: true);

        static void Reset(IColumns? columns, bool hierarchical)
        {
            if (columns is null)
            {
                return;
            }
            for (var index = 0; index < columns.Count; index++)
            {
                columns.SetColumnWidth(index, DefaultResultColumnWidth(hierarchical, index));
            }
        }
    }
}
