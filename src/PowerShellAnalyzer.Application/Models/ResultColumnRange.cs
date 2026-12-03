using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace PowerShellAnalyzer.Application.Models;

public enum ResultRangeKind { Number, Date }

public sealed partial record ResultColumnRange
{
    private static readonly string[] TimestampFormats =
        ["yyyy-MM-dd'T'HH:mmK", "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"];

    private readonly ResultNumberSortKey? _lowerNumber;
    private readonly ResultNumberSortKey? _upperNumber;
    private readonly long? _lowerDate;
    private readonly long? _upperDate;

    private ResultColumnRange(ResultRangeKind kind, string lower, string upper, ResultNumberSortKey? lowerNumber = null,
        ResultNumberSortKey? upperNumber = null, long? lowerDate = null, long? upperDate = null)
    {
        (Kind, Lower, Upper) = (kind, lower, upper);
        (_lowerNumber, _upperNumber, _lowerDate, _upperDate) = (lowerNumber, upperNumber, lowerDate, upperDate);
    }

    public ResultRangeKind Kind { get; }
    public string Lower { get; }
    public string Upper { get; }

    public bool Includes(ResultTableRow row, string column) => Includes(row.GetSortKey(column));

    private bool Includes(ResultSortKey key) => Kind switch
    {
        ResultRangeKind.Number => key.FiniteNumber is { } number &&
            (_lowerNumber is not { } min || number.CompareTo(min) >= 0) && (_upperNumber is not { } max || number.CompareTo(max) <= 0),
        ResultRangeKind.Date => key.CapturedDateTicks is { } ticks &&
            (_lowerDate is not { } start || ticks >= start) && (_upperDate is not { } end || ticks <= end),
        _ => false
    };

    public static (ResultColumnRange? Range, string Error) Parse(ResultRangeKind kind, string lower, string upper)
    {
        lower = lower.Trim();
        upper = upper.Trim();
        if (lower.Length == 0 && upper.Length == 0) return (null, "");

        if (kind == ResultRangeKind.Number)
        {
            var min = ReadNumber(lower);
            var max = ReadNumber(upper);
            if ((lower.Length > 0 && min is null) || (upper.Length > 0 && max is null))
                return (null, "Enter a finite number using a decimal point, or leave a bound blank.");
            if (min is { } first && max is { } last && first.CompareTo(last) > 0)
                return (null, "The minimum cannot exceed the maximum.");
            return (new(kind, lower, upper, min, max), "");
        }

        var start = ReadDate(lower, upperBound: false);
        var end = ReadDate(upper, upperBound: true);
        if ((lower.Length > 0 && start is null) || (upper.Length > 0 && end is null))
            return (null, "Enter an ISO date or timestamp, for example 2026-01-31 or 2026-01-31T18:00:00Z.");
        if (start > end) return (null, "The start cannot be later than the end.");
        return (new(kind, lower, upper, lowerDate: start, upperDate: end), "");
    }

    private static ResultNumberSortKey? ReadNumber(string text)
    {
        if (text.Length is 0 or > 128 || DecimalPattern().Match(text) is not { Success: true } match) return null;
        var whole = match.Groups["whole"].Value;
        var fraction = match.Groups["fraction"].Value;
        if (!BigInteger.TryParse(whole + fraction, NumberStyles.None, CultureInfo.InvariantCulture, out var significand)) return null;
        var power = match.Groups["power"];
        var exponent = 0;
        if (power.Success && (!int.TryParse(power.ValueSpan, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent) ||
            exponent is < -1024 or > 1024)) return null;
        return ResultNumberSortKey.DecimalBound(text[0] == '-' ? -significand : significand, exponent - fraction.Length);
    }

    private static long? ReadDate(string text, bool upperBound)
    {
        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return (long)date.DayNumber * TimeSpan.TicksPerDay + (upperBound ? TimeSpan.TicksPerDay - 1 : 0);
        return DateTimeOffset.TryParseExact(text, TimestampFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal,
            out var timestamp) ? timestamp.UtcTicks : null;
    }

    [GeneratedRegex(@"\A[+-]?(?<whole>[0-9]*)(?:\.(?<fraction>[0-9]*))?(?:[eE](?<power>[+-]?[0-9]+))?\z", RegexOptions.NonBacktracking)]
    private static partial Regex DecimalPattern();
}
