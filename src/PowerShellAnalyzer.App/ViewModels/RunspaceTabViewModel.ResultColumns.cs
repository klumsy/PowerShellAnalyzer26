using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private const int MaxRememberedResultColumnWidths = 128;
    private const int MaxHiddenResultColumns = 128;
    private const int MaxRememberedResultColumnOrder = 128;
    private readonly Dictionary<string, GridLength> _groupedResultColumnWidths = new(StringComparer.Ordinal);
    private readonly HashSet<string> _hiddenGroupedResultColumns = new(StringComparer.Ordinal);
    private readonly List<string> _groupedResultColumnOrder = [];

    internal string[] GetDisplayedGroupedResultColumns()
    {
        var ordered = GetOrderedGroupedResultColumns();
        var displayed = ordered.Where(column => !_hiddenGroupedResultColumns.Contains(column)).ToArray();
        // A different output schema can contain only names hidden in a prior result.
        return displayed.Length == 0 && ordered.Length > 0 ? [ordered[0]] : displayed;
    }

    internal bool HasGroupedResultColumnOrder => _groupedResultColumnOrder.Count > 0;

    internal ResultsLayout CaptureResultsLayout()
    {
        var ordered = GetOrderedGroupedResultColumns();
        var displayed = GetDisplayedGroupedResultColumns().ToHashSet(StringComparer.Ordinal);
        var live = ((IColumns?)GroupedResultsTreeSource?.Columns)?.Where(column => column.Tag is string)
            .ToDictionary(column => (string)column.Tag!, column => column.Width, StringComparer.Ordinal);
        return new(ordered.Select(name =>
        {
            var width = live is not null && live.TryGetValue(name, out var current) ? current :
                _groupedResultColumnWidths.GetValueOrDefault(name);
            return new ResultsLayoutColumn(name, displayed.Contains(name),
                width.IsAbsolute && double.IsFinite(width.Value) && width.Value > 0 ? Math.Min(width.Value, ResultsLayout.WidthLimit) : null);
        }).ToArray(), ActiveResultGroupKeys.ToArray(), ActiveResultSort.ToArray()) { GroupOrder = EffectiveGroupOrder(ordered) };
    }

    internal void ApplyResultsLayoutColumns(IReadOnlyList<ResultsLayoutColumn> columns)
    {
        var byName = columns.ToDictionary(column => column.Key, StringComparer.Ordinal);
        _groupedResultColumnOrder.RemoveAll(byName.ContainsKey);
        _groupedResultColumnOrder.InsertRange(0, columns.Select(column => column.Key));
        if (_groupedResultColumnOrder.Count > MaxRememberedResultColumnOrder)
            _groupedResultColumnOrder.RemoveRange(MaxRememberedResultColumnOrder,
                _groupedResultColumnOrder.Count - MaxRememberedResultColumnOrder);
        ApplyGroupedResultColumnVisibility(columns.Where(column => column.Shown)
            .Select(column => column.Key).ToHashSet(StringComparer.Ordinal));

        foreach (var column in columns)
        {
            if (column.Width is { } width) _groupedResultColumnWidths[column.Key] = new GridLength(width);
            else _groupedResultColumnWidths.Remove(column.Key);
        }
        while (_groupedResultColumnWidths.Count > MaxRememberedResultColumnWidths)
            _groupedResultColumnWidths.Remove(_groupedResultColumnWidths.Keys.First(key => !byName.ContainsKey(key)));

        // The next rebuild remembers widths from this source before restoring them on the replacement.
        if (GroupedResultsTreeSource is not { Columns: { } live }) return;
        for (var index = 0; index < live.Count; index++)
        {
            if (live[index].Tag is string key && byName.TryGetValue(key, out var column))
                live.SetColumnWidth(index, column.Width is { } width ? new GridLength(width) : DefaultResultColumnWidth(false, index));
        }
    }

    private string[] GetOrderedGroupedResultColumns()
    {
        if (!HasGroupedResultColumnOrder)
        {
            return VisibleResultColumns.ToArray();
        }

        var current = VisibleResultColumns.ToHashSet(StringComparer.Ordinal);
        return [.. _groupedResultColumnOrder.Where(current.Remove), .. VisibleResultColumns.Where(current.Contains)];
    }

    internal bool CanMoveGroupedResultColumn(string column, string anchor, bool after)
    {
        var displayed = GetDisplayedGroupedResultColumns();
        var from = Array.IndexOf(displayed, column);
        var target = Array.IndexOf(displayed, anchor);
        if (from < 0 || target < 0 || from == target)
        {
            return false;
        }

        var destination = target + (after ? 1 : 0);
        return from != destination - (from < destination ? 1 : 0);
    }

    internal bool MoveGroupedResultColumn(string column, string anchor, bool after)
    {
        if (!CanMoveGroupedResultColumn(column, anchor, after))
        {
            return false;
        }

        // Keep hidden and temporarily absent columns in the same authored order across projections.
        var known = _groupedResultColumnOrder.ToHashSet(StringComparer.Ordinal);
        _groupedResultColumnOrder.AddRange(VisibleResultColumns.Where(known.Add));
        _groupedResultColumnOrder.Remove(column);
        _groupedResultColumnOrder.Insert(_groupedResultColumnOrder.IndexOf(anchor) + (after ? 1 : 0), column);
        var visible = VisibleResultColumns.ToHashSet(StringComparer.Ordinal);
        while (_groupedResultColumnOrder.Count > MaxRememberedResultColumnOrder &&
            _groupedResultColumnOrder.FindIndex(name => !visible.Contains(name)) is >= 0 and var old)
        {
            _groupedResultColumnOrder.RemoveAt(old);
        }
        return true;
    }

    internal bool ResetGroupedResultColumnOrder()
    {
        if (!HasGroupedResultColumnOrder)
        {
            return false;
        }
        _groupedResultColumnOrder.Clear();
        return true;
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

    internal bool ApplyGroupedResultColumnVisibility(IReadOnlySet<string> shown)
    {
        var current = VisibleResultColumns.ToHashSet(StringComparer.Ordinal);
        if (shown.Count == 0 || !shown.IsSubsetOf(current) || shown.SetEquals(GetDisplayedGroupedResultColumns()))
        {
            return false;
        }

        // Update this schema only. Preferences for columns absent from this capture survive.
        _hiddenGroupedResultColumns.RemoveWhere(current.Contains);
        var hiddenHere = current.Count - shown.Count;
        while (_hiddenGroupedResultColumns.Count > 0 &&
            _hiddenGroupedResultColumns.Count + hiddenHere > MaxHiddenResultColumns)
        {
            _hiddenGroupedResultColumns.Remove(_hiddenGroupedResultColumns.First());
        }
        _hiddenGroupedResultColumns.UnionWith(VisibleResultColumns.Where(column => !shown.Contains(column)));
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
            if (column.Tag is not string name)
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
            if (columns[index].Tag is string name && _groupedResultColumnWidths.TryGetValue(name, out var width))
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
