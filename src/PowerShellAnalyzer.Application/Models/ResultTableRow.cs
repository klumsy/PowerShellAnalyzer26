namespace PowerShellAnalyzer.Application.Models;

public sealed class ResultTableRow
{
    private readonly IReadOnlyDictionary<string, string> _cells;

    public ResultTableRow(object? source, IReadOnlyDictionary<string, string> cells, int outputIndex)
    {
        Source = source;
        _cells = cells;
        OutputIndex = outputIndex;
    }

    public object? Source { get; }
    public int OutputIndex { get; }

    public string this[string columnName] =>
        _cells.TryGetValue(columnName, out var value)
            ? value
            : string.Empty;

    public IReadOnlyDictionary<string, string> Cells => _cells;
}
