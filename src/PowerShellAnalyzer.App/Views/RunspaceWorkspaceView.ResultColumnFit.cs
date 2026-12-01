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

    private async Task FitGroupedColumnAsync(RunspaceTabViewModel owner, CancellationTokenSource history,
        HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> source, IColumn column, string key, GridLength expectedWidth)
    {
        var grid = ResultsTreeGrid;
        var top = TopLevel.GetTopLevel(grid);
        var index = Enumerable.Range(0, source.Columns.Count).FirstOrDefault(i => ReferenceEquals(source.Columns[i], column), -1);
        var request = ++_capturedColumnFitRequest;
        var context = _resultHeaderFocusRequest;
        if (index < 0 || !IsCurrent())
        {
            return;
        }

        var direction = grid.FlowDirection;
        var fontSize = grid.FontSize;
        var face = new Typeface(grid.FontFamily, grid.FontStyle, grid.FontWeight, grid.FontStretch);
        var headerFace = new Typeface(grid.FontFamily, grid.FontStyle, FontWeight.SemiBold, grid.FontStretch);
        var culture = CultureInfo.CurrentCulture;
        var width = Math.Max(RunspaceTabViewModel.MinimumResultColumnWidth(false, index),
            Measure(FirstDisplayLine(ResultTableColumn.Label(key)), headerFace) + 32);
        var cache = new Dictionary<string, double>(StringComparer.Ordinal);
        var count = 0;
        foreach (var (captured, reserve) in Visit(source.Items, 0))
        {
            var text = FirstDisplayLine(captured);
            if (!cache.TryGetValue(text, out var measured))
            {
                measured = Measure(text, face);
                if (cache.Count < 512)
                {
                    cache.Add(text, measured);
                }
            }
            width = Math.Max(width, measured + reserve);
            if (width >= MaximumCapturedResultWidth)
            {
                break;
            }
            if (++count % 32 == 0)
            {
                // Shape text in short UI batches, yielding to pointer, keyboard and layout work.
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (!IsCurrent())
                {
                    return;
                }
            }
        }

        if (IsCurrent())
        {
            source.Columns.SetColumnWidth(index, new GridLength(Math.Min(MaximumCapturedResultWidth, Math.Ceiling(width))));
        }

        bool IsCurrent() => request == _capturedColumnFitRequest && context == _resultHeaderFocusRequest && !owner.IsBusy &&
            IsCurrentResultActionGrid(grid, owner) && ReferenceEquals(owner.ResultHistory, history) && !history.IsCancellationRequested &&
            top is not null && ReferenceEquals(TopLevel.GetTopLevel(grid), top) && ReferenceEquals(grid.Source, source) &&
            index >= 0 && index < source.Columns.Count &&
            ReferenceEquals(source.Columns[index], column) && column.Width == expectedWidth;

        double Measure(string text, Typeface typeface) => text.Length == 0 ? 0 :
            new FormattedText(text, culture, direction, typeface, fontSize, Brushes.Black).Width;

        static string FirstDisplayLine(string text)
        {
            var prefix = text.AsSpan(0, Math.Min(text.Length, 1024));
            var end = prefix.IndexOfAny('\r', '\n');
            return text[..(end < 0 ? prefix.Length : end)];
        }

        IEnumerable<(string Text, double Reserve)> Visit(IEnumerable<ResultTreeNodeViewModel> nodes, int depth)
        {
            // Use projection models, not realized grid rows. Folded children stay folded.
            var padding = index == 0 ? 30 + depth * 20 : 10;
            foreach (var node in nodes)
            {
                if (node.Row is { } row)
                {
                    yield return (row[key], padding);
                }
                else
                {
                    if (index == 0)
                    {
                        var badge = node.GroupItemCount is { } groupCount ? 12 + groupCount.ToString(culture).Length * 7 : 0;
                        yield return (node.GroupKey, padding + badge);
                    }
                    foreach (var item in Visit(node.Children, depth + 1))
                    {
                        yield return item;
                    }
                }
            }
        }
    }
}
