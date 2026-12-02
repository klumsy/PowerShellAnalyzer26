namespace PowerShellAnalyzer.Application.Models;

public sealed class ResultTableRow
{
    private readonly IReadOnlyDictionary<string, string> _cells;
    private readonly IReadOnlyDictionary<string, ResultSortKey>? _typedSortKeys;
    private readonly IReadOnlyDictionary<string, object>? _capturedArrayNotes;

    public ResultTableRow(object? source, IReadOnlyDictionary<string, string> cells, int outputIndex)
        : this(source, cells, outputIndex, null)
    {
    }

    internal ResultTableRow(object? source, IReadOnlyDictionary<string, string> cells, int outputIndex,
        IReadOnlyDictionary<string, ResultSortKey>? typedSortKeys, Type? outputClass = null,
        IReadOnlyDictionary<string, object>? capturedArrayNotes = null)
    {
        Source = source;
        _cells = cells;
        _typedSortKeys = typedSortKeys;
        _capturedArrayNotes = capturedArrayNotes;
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

    public double? GetCapturedChartNumber(string columnName) => GetSortKey(columnName).ChartNumber;

    public IEnumerable<string> CapturedNumericColumns => _typedSortKeys is null ? [] :
        _typedSortKeys.Where(pair => pair.Key != ResultTableColumn.OutputClassKey && pair.Value.FiniteNumber is not null)
            .Select(pair => pair.Key);

    internal ResultTableRow WithConfirmedArray(string column, object previous, Array replacement, string display)
    {
        if (_capturedArrayNotes?.TryGetValue(column, out var captured) != true || !ReferenceEquals(captured, previous))
        {
            return this;
        }
        var cells = new Dictionary<string, string>(_cells, StringComparer.Ordinal) { [column] = display };
        var arrays = new Dictionary<string, object>(_capturedArrayNotes, StringComparer.Ordinal) { [column] = replacement };
        return new ResultTableRow(Source, cells, OutputIndex, _typedSortKeys, OutputClass, arrays);
    }

    internal ResultTableRow WithConfirmedScalar(string column, string previousDisplay, ResultSortKey previous,
        object replacement, string display)
    {
        if (!_cells.TryGetValue(column, out var captured) || captured != previousDisplay ||
            !GetSortKey(column).ToGroupingKey().Equals(previous.ToGroupingKey()))
            return this;

        var cells = new Dictionary<string, string>(_cells, StringComparer.Ordinal) { [column] = display };
        var sort = _typedSortKeys is null ? new(StringComparer.Ordinal) :
            new Dictionary<string, ResultSortKey>(_typedSortKeys, StringComparer.Ordinal);
        if (ResultSortKey.CaptureTyped(replacement, display) is { } key) sort[column] = key;
        else sort.Remove(column);
        return new ResultTableRow(Source, cells, OutputIndex, sort, OutputClass, _capturedArrayNotes);
    }

    internal ResultSortKey GetSortKey(string columnName) =>
        columnName == ResultTableColumn.OutputClassKey && _cells.TryGetValue(columnName, out var outputClass)
            ? ResultSortKey.OutputClass(outputClass, OutputClass)
            : _typedSortKeys?.TryGetValue(columnName, out var typed) == true ? typed
            : _cells.TryGetValue(columnName, out var display) ? ResultSortKey.Display(display)
            : ResultSortKey.Missing;
}
