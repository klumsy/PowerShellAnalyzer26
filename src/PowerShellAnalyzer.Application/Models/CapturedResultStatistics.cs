using System.Globalization;
using System.Numerics;

namespace PowerShellAnalyzer.Application.Models;

public sealed record ResultStatistic
{
    internal ResultStatistic(string text, bool isRounded) => (Text, IsRounded) = (text, isRounded);

    public string Text { get; }
    public bool IsRounded { get; }
    public string Display => IsRounded ? "\u2248" + Text : Text;
}

public sealed record CapturedResultStatistics(int Rows, int Numbers, ResultStatistic? Sum, ResultStatistic? Average,
    ResultStatistic? Minimum, ResultStatistic? Maximum);

public sealed class CapturedResultAccumulator
{
    private Fraction _sum = new(BigInteger.Zero, BigInteger.One);
    private ResultNumberSortKey _minimum;
    private ResultNumberSortKey _maximum;
    private bool _floating;
    private int _rows;
    private int _numbers;

    public void Add(ResultTableRow row, string? column)
    {
        _rows++;
        if (column is null || row.GetSortKey(column).FiniteNumber is not { } number) return;
        var (numerator, denominator, floating) = number.FiniteRatio;
        _sum = _sum.Add(new(numerator, denominator));
        _floating |= floating;
        RecordRange(number, number);
        _numbers++;
    }

    public void Merge(CapturedResultAccumulator child)
    {
        _rows += child._rows;
        if (child._numbers == 0) return;
        _sum = _sum.Add(child._sum);
        _floating |= child._floating;
        RecordRange(child._minimum, child._maximum);
        _numbers += child._numbers;
    }

    public CapturedResultStatistics Summarize() => _numbers == 0 ? new(_rows, 0, null, null, null, null)
        : new(_rows, _numbers, FormatMetric(average: false), FormatMetric(average: true),
            FormatNumber(_minimum), FormatNumber(_maximum));

    public ResultStatistic? FormatMetric(bool average) => _numbers == 0 ? null : Metric(average).Format(_floating);

    public int CompareMetric(CapturedResultAccumulator other, bool average, bool descending)
    {
        // Groups without a captured finite number stay last in either direction.
        if (_numbers == 0 || other._numbers == 0) return (_numbers == 0).CompareTo(other._numbers == 0);
        var left = Metric(average);
        var right = other.Metric(average);
        var comparison = (left.Numerator * right.Denominator).CompareTo(right.Numerator * left.Denominator);
        return descending ? -comparison : comparison;
    }

    private Fraction Metric(bool average) => average ? _sum with { Denominator = _sum.Denominator * _numbers } : _sum;

    private void RecordRange(ResultNumberSortKey minimum, ResultNumberSortKey maximum)
    {
        if (_numbers == 0 || minimum.CompareTo(_minimum) < 0) _minimum = minimum;
        if (_numbers == 0 || maximum.CompareTo(_maximum) > 0) _maximum = maximum;
    }

    private static ResultStatistic FormatNumber(ResultNumberSortKey number)
    {
        var (numerator, denominator, floating) = number.FiniteRatio;
        return new Fraction(numerator, denominator).Format(floating);
    }

    private readonly record struct Fraction(BigInteger Numerator, BigInteger Denominator)
    {
        public Fraction Add(Fraction other)
        {
            if (Denominator == other.Denominator) return new(Numerator + other.Numerator, Denominator);
            var common = BigInteger.GreatestCommonDivisor(Denominator, other.Denominator);
            var left = Denominator / common;
            var right = other.Denominator / common;
            return new(Numerator * right + other.Numerator * left, left * other.Denominator);
        }

        public ResultStatistic Format(bool floating)
        {
            var invariant = CultureInfo.InvariantCulture;
            var magnitude = BigInteger.Abs(Numerator);
            var integer = BigInteger.DivRem(magnitude, Denominator, out var fractional);
            if (fractional.IsZero)
                return new(Numerator.Sign < 0 ? "-" + integer.ToString(invariant) : integer.ToString(invariant), false);

            var digits = floating ? 15 : 28;
            var exponent = 0;
            if (magnitude * BigInteger.Pow(10, digits) < Denominator)
            {
                // Preserve very small finite nonzero values instead of rounding them to zero.
                var shift = Denominator.ToString(invariant).Length - magnitude.ToString(invariant).Length;
                if (magnitude * BigInteger.Pow(10, shift) < Denominator) shift++;
                magnitude *= BigInteger.Pow(10, shift);
                exponent = -shift;
                digits--;
            }

            var scale = BigInteger.Pow(10, digits);
            var rounded = BigInteger.DivRem(magnitude * scale, Denominator, out var remainder);
            var midpoint = (remainder * 2).CompareTo(Denominator);
            if (midpoint > 0 || midpoint == 0 && !rounded.IsEven) rounded++;
            if (exponent != 0 && rounded >= 10 * scale)
            {
                rounded /= 10;
                exponent++;
            }
            var whole = BigInteger.DivRem(rounded, scale, out var part);
            var tail = part.IsZero ? "" : "." + part.ToString(invariant).PadLeft(digits, '0').TrimEnd('0');
            var power = exponent == 0 ? "" : "e" + exponent.ToString(invariant);
            return new((Numerator.Sign < 0 ? "-" : "") + whole.ToString(invariant) + tail + power, !remainder.IsZero);
        }
    }
}
