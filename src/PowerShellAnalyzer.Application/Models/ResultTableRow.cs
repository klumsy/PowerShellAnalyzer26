namespace PowerShellAnalyzer.Application.Models;

public sealed class ResultTableRow
{
    private readonly IReadOnlyDictionary<string, string> _cells;
    private readonly IReadOnlyDictionary<string, ResultSortKey>? _typedSortKeys;

    public ResultTableRow(object? source, IReadOnlyDictionary<string, string> cells, int outputIndex)
        : this(source, cells, outputIndex, null)
    {
    }

    internal ResultTableRow(object? source, IReadOnlyDictionary<string, string> cells, int outputIndex,
        IReadOnlyDictionary<string, ResultSortKey>? typedSortKeys)
    {
        Source = source;
        _cells = cells;
        _typedSortKeys = typedSortKeys;
        OutputIndex = outputIndex;
    }

    public object? Source { get; }
    public int OutputIndex { get; }

    public string this[string columnName] =>
        _cells.TryGetValue(columnName, out var value)
            ? value
            : string.Empty;

    public IReadOnlyDictionary<string, string> Cells => _cells;

    public string? GetGroupingValue(string columnName) => _cells.TryGetValue(columnName, out var display) &&
        !string.IsNullOrWhiteSpace(display) && !GetSortKey(columnName).IsMissing ? display : null;

    internal ResultSortKey GetSortKey(string columnName) =>
        _typedSortKeys?.TryGetValue(columnName, out var typed) == true ? typed
            : _cells.TryGetValue(columnName, out var display) ? ResultSortKey.Display(display)
            : ResultSortKey.Missing;
}
