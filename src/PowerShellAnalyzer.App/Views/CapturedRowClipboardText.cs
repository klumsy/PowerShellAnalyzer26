using Avalonia.Controls;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

internal static class CapturedRowClipboardText
{
    public static string Format(ProviderItemViewModel item) =>
        JoinCells([item.Name, item.SizeDisplay, item.LastModifiedDisplay, item.ItemKind]);

    public static string Format(object model, ITreeDataGridSource source) => model switch
    {
        ResultTreeNodeViewModel { Row: { } row } => JoinCells(
            source.Columns.Select(column => row[column.Header as string ?? string.Empty])),
        ResultTreeNodeViewModel group => group.Label,
        HierarchicalResultNodeViewModel { IsContinuation: true } => string.Empty,
        HierarchicalResultNodeViewModel { UsesKeyValueLayout: true } node => JoinCells([node.Name, node.Contents]),
        HierarchicalResultNodeViewModel node => JoinCells([node.Name, node.TypeName, node.Contents]),
        _ => string.Empty
    };

    private static string JoinCells(IEnumerable<string> cells) => string.Join('\t', cells.Select(cell =>
        cell.IndexOfAny(['\t', '\r', '\n', '"']) >= 0 ? "\"" + cell.Replace("\"", "\"\"") + "\"" : cell));
}
