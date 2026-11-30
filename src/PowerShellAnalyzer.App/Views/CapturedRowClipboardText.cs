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
            source.Columns.Select(column => row[column.Tag as string ?? string.Empty])),
        ResultTreeNodeViewModel group => group.Label,
        HierarchicalResultNodeViewModel { IsContinuation: true } => string.Empty,
        HierarchicalResultNodeViewModel { UsesKeyValueLayout: true } node => JoinCells([node.Name, node.Contents]),
        HierarchicalResultNodeViewModel node => JoinCells([node.Name, node.TypeName, node.Contents]),
        _ => string.Empty
    };

    public static string? FormatCell(object model, string? columnKey, int columnIndex) => model switch
    {
        ResultTreeNodeViewModel { Row: { } row } when columnKey is not null => row[columnKey],
        ResultTreeNodeViewModel { IsGroup: true } group when columnIndex == 0 => group.Label,
        HierarchicalResultNodeViewModel { IsContinuation: false, IsPlaceholder: false } node => columnIndex switch
        {
            0 => node.Name,
            1 => node.MiddleText,
            2 when !node.UsesSpanningLayout => node.Contents,
            _ => null
        },
        _ => null
    };

    private static string JoinCells(IEnumerable<string> cells) => string.Join('\t', cells.Select(cell =>
        cell.IndexOfAny(['\t', '\r', '\n', '"']) >= 0 ? "\"" + cell.Replace("\"", "\"\"") + "\"" : cell));
}
