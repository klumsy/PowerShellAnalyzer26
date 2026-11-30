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
        IReadOnlyDictionary<string, ResultSortKey>? typedSortKeys, Type? outputClass = null)
    {
        Source = source;
        _cells = cells;
        _typedSortKeys = typedSortKeys;
        OutputIndex = outputIndex;
        OutputClass = outputClass;
    }

    public object? Source { get; }
    public int OutputIndex { get; }
    public Type? OutputClass { get; }

    public string this[string columnName] =>
        _cells.TryGetValue(columnName, out var value)
            ? value
            : string.Empty;

    public IReadOnlyDictionary<string, string> Cells => _cells;

    public ResultGroupingKey GetGroupingKey(string columnName) => GetSortKey(columnName).ToGroupingKey();

    internal ResultSortKey GetSortKey(string columnName) =>
        columnName == ResultTableColumn.OutputClassKey && _cells.TryGetValue(columnName, out var outputClass)
            ? ResultSortKey.OutputClass(outputClass, OutputClass)
            : _typedSortKeys?.TryGetValue(columnName, out var typed) == true ? typed
            : _cells.TryGetValue(columnName, out var display) ? ResultSortKey.Display(display)
            : ResultSortKey.Missing;
}
