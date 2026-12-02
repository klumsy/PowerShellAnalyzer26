using Avalonia.Controls;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

public class GroupedResultLayoutBuilder
{
    internal virtual GroupedResultLayout Build(GroupedResultLayoutInput input, CancellationToken token)
    {
        var matching = input.Filter?.Match(input.Table, token) ?? input.Table.Rows;
        var rows = ResultTableSorting.Sort(ObserveCancellation(matching), input.Sort).ToArray();
        token.ThrowIfCancellationRequested();
        var outputPaths = new Dictionary<int, IndexPath>(rows.Length);
        var groupPaths = new Dictionary<ResultGroupPath, GroupedResultLocation>();
        var nodes = BuildLevel(rows, depth: 0, parent: null, parentIndex: default);
        var groups = nodes.Select(node => node.Group).OfType<ResultGroupViewModel>().ToArray();
        return new(rows, nodes, groups, outputPaths, groupPaths);

        ResultTreeNodeViewModel[] BuildLevel(IEnumerable<ResultTableRow> branch, int depth, ResultGroupPath? parent, IndexPath parentIndex)
        {
            token.ThrowIfCancellationRequested();
            if (depth == input.GroupColumns.Count)
            {
                return ObserveCancellation(branch).Select((row, index) =>
                {
                    outputPaths.Add(row.OutputIndex, parentIndex.Append(index));
                    var label = row[input.FirstColumn];
                    return new ResultTreeNodeViewModel(string.IsNullOrWhiteSpace(label) ? row.Source?.GetType().Name ?? "<result>" : label, row);
                }).ToArray();
            }

            var column = input.GroupColumns[depth];
            var buckets = ObserveCancellation(branch).GroupBy(row => row.GetGroupingKey(column))
                .Select(group => (Rows: group, First: group.MinBy(row => row.OutputIndex)!))
                .Select(bucket => (bucket.Rows, bucket.First, Caption: GroupCaption(bucket.Rows.Key, bucket.First[column])))
                .ToArray();
            var repeatedCaptions = buckets.GroupBy(bucket => bucket.Caption, StringComparer.Ordinal)
                .Where(captions => captions.Count() > 1).Select(captions => captions.Key).ToHashSet(StringComparer.Ordinal);
            var usedCaptions = buckets.Select(bucket => bucket.Caption).ToHashSet(StringComparer.Ordinal);
            var presentFirst = buckets.OrderBy(bucket => bucket.Rows.Key.Kind switch
            {
                ResultGroupingKind.Blank => 1,
                ResultGroupingKind.Deferred => 2,
                ResultGroupingKind.ReadError => 3,
                _ => 0
            });
            var sortKey = input.Sort.FirstOrDefault(key => key.Column == column);
            var ordered = column == input.Sort.FirstOrDefault().Column ? presentFirst :
                sortKey.Column is not null ? presentFirst.ThenBy(bucket => bucket.Rows.First(), ResultTableSorting.ByColumn(sortKey)) :
                    presentFirst.ThenBy(bucket => bucket.Caption, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(bucket => bucket.Caption, StringComparer.Ordinal).ThenBy(bucket => bucket.Rows.Key.Kind);
            return ordered.Select((bucket, index) =>
            {
                token.ThrowIfCancellationRequested();
                var group = bucket.Rows;
                var path = new ResultGroupPath(parent, column, group.Key);
                var currentIndex = parentIndex.Append(index);
                var name = bucket.Caption;
                if (repeatedCaptions.Contains(name))
                {
                    var qualifier = column == ResultTableColumn.OutputClassKey
                        ? bucket.First.OutputClass?.FullName ?? group.Key.KindLabel : group.Key.KindLabel;
                    var qualified = $"{name} ({qualifier})";
                    name = qualified;
                    for (var ordinal = 2; !usedCaptions.Add(name); ordinal++) name = $"{qualified} #{ordinal}";
                }
                var resultGroup = new ResultGroupViewModel(name, group.Count());
                var label = $"{name} ({resultGroup.ItemCountLabel})";
                var node = new ResultTreeNodeViewModel($"{ResultTableColumn.Label(column)} : {label}", groupKey: name,
                    children: BuildLevel(group, depth + 1, path, currentIndex), displayLabel: label)
                {
                    GroupPath = path,
                    Group = resultGroup
                };
                groupPaths.Add(path, new(node, currentIndex));
                return node;
            }).ToArray();
        }

        IEnumerable<ResultTableRow> ObserveCancellation(IEnumerable<ResultTableRow> source)
        {
            foreach (var row in source)
            {
                token.ThrowIfCancellationRequested();
                yield return row;
            }
        }
    }

    private static string GroupCaption(ResultGroupingKey key, string display) => key.Kind switch
    {
        ResultGroupingKind.Blank => "(blank)",
        ResultGroupingKind.Deferred => "(deferred)",
        ResultGroupingKind.ReadError => "(read failed)",
        _ when display is "(blank)" or "(deferred)" or "(read failed)" => $"\"{display}\"",
        _ => display
    };
}

internal sealed record GroupedResultLayoutInput(ResultTableProjection Table, IReadOnlyList<ResultSortCriterion> Sort,
    IReadOnlyList<string> GroupColumns, GroupedResultFilter? Filter, string FirstColumn);

internal sealed record GroupedResultLayout(ResultTableRow[] Rows, ResultTreeNodeViewModel[] Nodes, ResultGroupViewModel[] Groups,
    IReadOnlyDictionary<int, IndexPath> OutputPaths, IReadOnlyDictionary<ResultGroupPath, GroupedResultLocation> GroupPaths);

internal sealed record GroupedResultLocation(ResultTreeNodeViewModel Node, IndexPath Index);
