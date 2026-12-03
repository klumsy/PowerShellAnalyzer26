using System.Management.Automation;

namespace PowerShellAnalyzer.Application.Models;

internal readonly struct ResultSortKey
{
    private enum Kind { Number, Date, Display, OutputClass, Missing, Deferred, ReadError }

    private readonly Kind _kind;
    private readonly ResultNumberSortKey _number;
    private readonly long _ticks;
    private readonly string? _display;
    private readonly Type? _groupingType;

    private ResultSortKey(Kind kind, ResultNumberSortKey number = default, long ticks = 0, string? display = null,
        Type? groupingType = null)
    {
        _kind = kind;
        _number = number;
        _ticks = ticks;
        _display = display;
        _groupingType = groupingType;
    }

    public static ResultSortKey Missing => new(Kind.Missing);
    public static ResultSortKey Deferred => new(Kind.Deferred);
    public static ResultSortKey ReadError => new(Kind.ReadError);
    private bool IsUnavailable => _kind is Kind.Missing or Kind.Deferred or Kind.ReadError;
    internal bool IsNumber => _kind == Kind.Number;
    internal double? ChartNumber => _kind == Kind.Number ? _number.ChartNumber : null;
    internal ResultNumberSortKey? FiniteNumber => _kind == Kind.Number && _number.IsFinite ? _number : null;
    internal long? CapturedDateTicks => _kind == Kind.Date ? _ticks : null;

    public static ResultSortKey Display(string text) => new(Kind.Display, display: text);
    public static ResultSortKey OutputClass(string text, Type? type) =>
        new(Kind.OutputClass, display: text, groupingType: type);

    public static ResultSortKey? CaptureTyped(object? value, string display)
    {
        if (value is PSObject wrapper)
        {
            value = wrapper.BaseObject;
        }

        return value switch
        {
            null => Missing,
            // Timestamp offsets identify instants; DateTime keeps its native wall-clock ordering.
            DateTimeOffset timestamp => new(Kind.Date, ticks: timestamp.UtcTicks),
            DateTime date => new(Kind.Date, ticks: date.Ticks),
            DateOnly date => new(Kind.Date, ticks: (long)date.DayNumber * TimeSpan.TicksPerDay),
            bool or char or Guid or TimeSpan or Enum => new(Kind.Display, display: display, groupingType: value.GetType()),
            _ when ResultNumberSortKey.Capture(value) is { } number => new(Kind.Number, number: number),
            _ => null
        };
    }

    public static int Compare(ResultSortKey left, ResultSortKey right, bool descending)
    {
        if (left.IsUnavailable || right.IsUnavailable)
        {
            return left.IsUnavailable.CompareTo(right.IsUnavailable);
        }

        return descending ? right.ComparePresent(left) : left.ComparePresent(right);
    }

    public ResultGroupingKey ToGroupingKey() => _kind switch
    {
        Kind.Number => new(ResultGroupingKind.Number, number: _number),
        Kind.Date => new(ResultGroupingKind.Date, ticks: _ticks),
        Kind.Deferred => new(ResultGroupingKind.Deferred),
        Kind.ReadError => new(ResultGroupingKind.ReadError),
        Kind.Display or Kind.OutputClass when !string.IsNullOrWhiteSpace(_display) || _groupingType is not null =>
            new(ResultGroupingKind.Display, text: _display, displayType: _groupingType),
        _ => default
    };

    private int ComparePresent(ResultSortKey other) => _kind != other._kind ? ((int)_kind).CompareTo((int)other._kind) : _kind switch
    {
        Kind.Number => _number.CompareTo(other._number),
        Kind.Date => _ticks.CompareTo(other._ticks),
        Kind.OutputClass => CompareOutputClass(other),
        _ => StringComparer.OrdinalIgnoreCase.Compare(_display, other._display)
    };

    private int CompareOutputClass(ResultSortKey other)
    {
        var comparison = StringComparer.OrdinalIgnoreCase.Compare(_display, other._display);
        if (comparison != 0)
        {
            return comparison;
        }
        comparison = StringComparer.Ordinal.Compare(_groupingType?.FullName, other._groupingType?.FullName);
        return comparison != 0 ? comparison : StringComparer.Ordinal.Compare(
            _groupingType?.AssemblyQualifiedName, other._groupingType?.AssemblyQualifiedName);
    }
}
