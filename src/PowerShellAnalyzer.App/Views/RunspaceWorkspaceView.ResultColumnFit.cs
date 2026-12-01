using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Media;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private const double MaximumCapturedResultWidth = 480;
    private long _capturedColumnFitRequest;

    private async Task FitGroupedColumnsAsync(RunspaceTabViewModel owner, CancellationTokenSource history,
        HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> source, GroupedColumnFitTarget[] targets)
    {
        var grid = ResultsTreeGrid;
        var top = TopLevel.GetTopLevel(grid);
        var request = ++_capturedColumnFitRequest;
        var context = _resultHeaderFocusRequest;
        if (targets.Length == 0 || !IsCurrent())
        {
            return;
        }

        var direction = grid.FlowDirection;
        var fontSize = grid.FontSize;
        var face = new Typeface(grid.FontFamily, grid.FontStyle, grid.FontWeight, grid.FontStretch);
        var headerFace = new Typeface(grid.FontFamily, grid.FontStyle, FontWeight.SemiBold, grid.FontStretch);
        var culture = CultureInfo.CurrentCulture;
        var widths = targets.Select(target => Math.Min(MaximumCapturedResultWidth, Math.Max(
            RunspaceTabViewModel.MinimumResultColumnWidth(false, target.Index),
            Measure(FirstDisplayLine(ResultTableColumn.Label(target.Key)), headerFace) + 32))).ToArray();
        var remaining = widths.Count(width => width < MaximumCapturedResultWidth);
        var cache = new Dictionary<string, double>(StringComparer.Ordinal);
        var measuredCells = 0;
        foreach (var (node, depth) in Visit(source.Items, 0))
        {
            if (remaining == 0)
            {
                break;
            }

            for (var i = 0; i < targets.Length; i++)
            {
                var target = targets[i];
                if (widths[i] >= MaximumCapturedResultWidth || node.Row is null && target.Index != 0)
                {
                    continue;
                }

                var reserve = target.Index == 0 ? 30 + depth * 20 : 10;
                if (node.Row is null && node.GroupItemCount is { } groupCount)
                {
                    reserve += 12 + groupCount.ToString(culture).Length * 7;
                }
                var text = FirstDisplayLine(node.Row is { } leaf ? leaf[target.Key] : node.GroupKey);
                if (!cache.TryGetValue(text, out var measured))
                {
                    measured = Measure(text, face);
                    if (cache.Count < 512)
                    {
                        cache.Add(text, measured);
                    }
                }
                widths[i] = Math.Max(widths[i], measured + reserve);
                if (widths[i] >= MaximumCapturedResultWidth)
                {
                    remaining--;
                }
                if (++measuredCells % 32 == 0)
                {
                    // Wide captures still yield by cells, not by rows.
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    if (!IsCurrent())
                    {
                        return;
                    }
                }
            }
        }

        if (IsCurrent())
        {
            source.Columns.SetColumnWidths(targets.Select((target, i) =>
                (target.Index, new GridLength(Math.Min(MaximumCapturedResultWidth, Math.Ceiling(widths[i]))))).ToArray());
        }

        bool IsCurrent() => request == _capturedColumnFitRequest && context == _resultHeaderFocusRequest && !owner.IsBusy &&
            IsCurrentResultActionGrid(grid, owner) && ReferenceEquals(owner.ResultHistory, history) && !history.IsCancellationRequested &&
            top is not null && ReferenceEquals(TopLevel.GetTopLevel(grid), top) && ReferenceEquals(grid.Source, source) &&
            targets.All(target => target.IsCurrent(source.Columns));

        double Measure(string text, Typeface typeface) => text.Length == 0 ? 0 :
            new FormattedText(text, culture, direction, typeface, fontSize, Brushes.Black).Width;

        static string FirstDisplayLine(string text)
        {
            var prefix = text.AsSpan(0, Math.Min(text.Length, 1024));
            var end = prefix.IndexOfAny('\r', '\n');
            return text[..(end < 0 ? prefix.Length : end)];
        }

        static IEnumerable<(ResultTreeNodeViewModel Node, int Depth)> Visit(IEnumerable<ResultTreeNodeViewModel> nodes, int depth)
        {
            // Use projection models, not realized grid rows. Folded children stay folded.
            foreach (var node in nodes)
            {
                yield return (node, depth);
                if (node.Row is null)
                {
                    foreach (var item in Visit(node.Children, depth + 1))
                    {
                        yield return item;
                    }
                }
            }
        }
    }

    private sealed record GroupedColumnFitTarget(int Index, IColumn Column, string Key, GridLength Width)
    {
        public bool IsCurrent(IColumns columns) => Index < columns.Count && ReferenceEquals(columns[Index], Column) && Column.Width == Width;
    }
}
