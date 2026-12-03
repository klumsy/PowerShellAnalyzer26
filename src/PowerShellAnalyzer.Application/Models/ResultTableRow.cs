using System.Management.Automation;

namespace PowerShellAnalyzer.Application.Models;

public sealed class ResultTableRow
{
    private readonly IReadOnlyDictionary<string, string> _cells;
    private readonly IReadOnlyDictionary<string, ResultSortKey>? _typedSortKeys;
    private readonly IReadOnlyDictionary<string, object>? _capturedSequenceNotes;

    public ResultTableRow(object? source, IReadOnlyDictionary<string, string> cells, int outputIndex)
        : this(source, cells, outputIndex, null)
    {
    }

    internal ResultTableRow(object? source, IReadOnlyDictionary<string, string> cells, int outputIndex,
        IReadOnlyDictionary<string, ResultSortKey>? typedSortKeys, Type? outputClass = null,
        IReadOnlyDictionary<string, object>? capturedSequenceNotes = null)
    {
        Source = source;
        _cells = cells;
        _typedSortKeys = typedSortKeys;
        _capturedSequenceNotes = capturedSequenceNotes;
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

    internal bool CanPatchCapturedNotes => _capturedSequenceNotes is { Count: > 0 } || Source is PSObject { BaseObject: PSCustomObject };

    public ResultGroupingKey GetGroupingKey(string columnName) => GetSortKey(columnName).ToGroupingKey();

    public double? GetCapturedChartNumber(string columnName) => GetSortKey(columnName).ChartNumber;

    public ResultRangeKind? GetCapturedRangeKind(string columnName)
    {
        var key = GetSortKey(columnName);
        return key.FiniteNumber is not null ? ResultRangeKind.Number : key.CapturedDateTicks is not null ? ResultRangeKind.Date : null;
    }

    public IEnumerable<string> CapturedNumericColumns => _typedSortKeys is null ? [] :
        _typedSortKeys.Where(pair => pair.Key != ResultTableColumn.OutputClassKey && pair.Value.FiniteNumber is not null)
            .Select(pair => pair.Key);

    internal ResultTableRow WithConfirmedSequence(string column, object previous, object replacement, string display)
    {
        if (_capturedSequenceNotes?.TryGetValue(column, out var captured) != true || !ReferenceEquals(captured, previous))
        {
            return this;
        }
        var cells = new Dictionary<string, string>(_cells, StringComparer.Ordinal) { [column] = display };
        var sequences = new Dictionary<string, object>(_capturedSequenceNotes, StringComparer.Ordinal) { [column] = replacement };
        return new ResultTableRow(Source, cells, OutputIndex, _typedSortKeys, OutputClass, sequences);
    }

    internal ResultTableRow WithConfirmedScalar(string column, string previousDisplay, ResultSortKey previous,
        object replacement, string display)
    {
        if (!MatchesCapturedScalar(column, previousDisplay, previous))
            return this;

        var cells = new Dictionary<string, string>(_cells, StringComparer.Ordinal) { [column] = display };
        var sort = _typedSortKeys is null ? new(StringComparer.Ordinal) :
            new Dictionary<string, ResultSortKey>(_typedSortKeys, StringComparer.Ordinal);
        if (ResultSortKey.CaptureTyped(replacement, display) is { } key) sort[column] = key;
        else sort.Remove(column);
        return new ResultTableRow(Source, cells, OutputIndex, sort, OutputClass, _capturedSequenceNotes);
    }

    internal bool MatchesCapturedScalar(string column, string display, ResultSortKey previous) =>
        _cells.TryGetValue(column, out var captured) && captured == display &&
        GetSortKey(column).ToGroupingKey().Equals(previous.ToGroupingKey());

    internal ResultSortKey GetSortKey(string columnName) =>
        columnName == ResultTableColumn.OutputClassKey && _cells.TryGetValue(columnName, out var outputClass)
            ? ResultSortKey.OutputClass(outputClass, OutputClass)
            : _typedSortKeys?.TryGetValue(columnName, out var typed) == true ? typed
            : _cells.TryGetValue(columnName, out var display) ? ResultSortKey.Display(display)
            : ResultSortKey.Missing;
}
