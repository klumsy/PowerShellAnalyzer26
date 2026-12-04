using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed record InspectorSheetShare(string Source, IReadOnlyList<InspectorSheetShare.Row> Rows)
{
    internal const int RowLimit = 4_096;
    private const int TextLimit = 2_000_000;
    private static readonly string TypeColumn = ResultTableColumn.PropertyKey("Type");
    internal static IReadOnlyList<string> Columns { get; } = Array.AsReadOnly(new[] { "Path", "Value", TypeColumn });
    public string Coverage => $"{Rows.Count:N0} captured {(Rows.Count == 1 ? "row" : "rows")} in sheet order";

    internal static InspectorSheetShare? Capture(string source, IReadOnlyList<object> sheet, out string error)
    {
        var rows = new List<Row>();
        long characters = 0;
        foreach (var item in sheet)
        {
            var row = item switch
            {
                PropertyEntryViewModel entry => new Row(entry.CapturedPath, entry.DisplayValue, entry.TypeName),
                InspectorInlineRowViewModel { IsRootCollectionHeader: false, Node: { CapturedPath: { } path, IsCollectionPage: false } node } =>
                    new Row(path, node.DisplayValue, node.TypeName),
                _ => null
            };
            if (row is null) continue;
            characters += (long)row.Path.Length + row.Value.Length + row.Type.Length;
            if (rows.Count == RowLimit || characters > TextLimit)
            {
                error = "Too many captured values to share. Filter Properties or collapse a branch and try again.";
                return null;
            }
            rows.Add(row);
        }
        error = rows.Count == 0 ? "There are no captured property rows to share." : "";
        return rows.Count == 0 ? null : new(source, rows.AsReadOnly());
    }

    internal IEnumerable<ResultTableRow> ToTableRows() => Rows.Select((row, index) => new ResultTableRow(null,
        new Dictionary<string, string>(StringComparer.Ordinal) { ["Path"] = row.Path, ["Value"] = row.Value, [TypeColumn] = row.Type }, index));

    public sealed record Row(string Path, string Value, string Type);
}
