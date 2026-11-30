using System.Management.Automation;

namespace PowerShellAnalyzer.Application.Models;

internal readonly struct ResultSortKey
{
    private enum Kind { Number, Date, Display, Missing }

    private readonly Kind _kind;
    private readonly ResultNumberSortKey _number;
    private readonly long _ticks;
    private readonly string? _display;

    private ResultSortKey(Kind kind, ResultNumberSortKey number = default, long ticks = 0, string? display = null)
    {
        _kind = kind;
        _number = number;
        _ticks = ticks;
        _display = display;
    }

    public static ResultSortKey Missing => new(Kind.Missing);
    public bool IsMissing => _kind == Kind.Missing;

    public static ResultSortKey Display(string text) => new(Kind.Display, display: text);

    public static ResultSortKey? CaptureTyped(object? value)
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
            _ when ResultNumberSortKey.Capture(value) is { } number => new(Kind.Number, number: number),
            _ => null
        };
    }

    public static int Compare(ResultSortKey left, ResultSortKey right, bool descending)
    {
        if (left._kind == Kind.Missing || right._kind == Kind.Missing)
        {
            return ((int)left._kind).CompareTo((int)right._kind);
        }

        return descending ? right.ComparePresent(left) : left.ComparePresent(right);
    }

    private int ComparePresent(ResultSortKey other) => _kind != other._kind ? ((int)_kind).CompareTo((int)other._kind) : _kind switch
    {
        Kind.Number => _number.CompareTo(other._number),
        Kind.Date => _ticks.CompareTo(other._ticks),
        _ => StringComparer.OrdinalIgnoreCase.Compare(_display, other._display)
    };
}
