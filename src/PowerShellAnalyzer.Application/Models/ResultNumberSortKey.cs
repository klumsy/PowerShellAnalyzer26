using System.Globalization;
using System.Numerics;

namespace PowerShellAnalyzer.Application.Models;

// Exact ratios avoid collapsing large integers or nearby decimals when a column also contains doubles.
internal readonly struct ResultNumberSortKey : IEquatable<ResultNumberSortKey>
{
    private enum Kind { NaN, NegativeInfinity, Finite, PositiveInfinity }

    private readonly Kind _kind;
    private readonly BigInteger _numerator;
    private readonly BigInteger _denominator;
    private readonly double _chartNumber;
    private readonly bool _floating;

    private ResultNumberSortKey(Kind kind, BigInteger numerator = default, BigInteger denominator = default, double chartNumber = 0,
        bool floating = false)
    {
        _kind = kind;
        _numerator = numerator;
        _denominator = denominator;
        _chartNumber = chartNumber;
        _floating = floating;
    }

    internal double? ChartNumber => _kind == Kind.Finite && double.IsFinite(_chartNumber) ? _chartNumber : null;
    internal bool IsFinite => _kind == Kind.Finite;
    internal (BigInteger Numerator, BigInteger Denominator, bool Floating) FiniteRatio => (_numerator, _denominator, _floating);

    internal string? ToFilterIdentity()
    {
        if (_kind != Kind.Finite) return _kind.ToString();
        if (_numerator.GetBitLength() > 1276 || _denominator.GetBitLength() > 1276) return null;
        var divisor = BigInteger.GreatestCommonDivisor(_numerator, _denominator);
        return (_numerator / divisor).ToString(CultureInfo.InvariantCulture) + "/" +
            (_denominator / divisor).ToString(CultureInfo.InvariantCulture);
    }

    internal static ResultNumberSortKey? FromFilterIdentity(string text)
    {
        if (text is "NaN" or "NegativeInfinity" or "PositiveInfinity") return new(Enum.Parse<Kind>(text));
        var slash = text.IndexOf('/');
        if (slash is < 1 or > 385 || text.Length - slash - 1 is < 1 or > 384 ||
            !BigInteger.TryParse(text.AsSpan(0, slash), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var numerator) ||
            !BigInteger.TryParse(text.AsSpan(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var denominator) ||
            denominator <= 0) return null;
        return new(Kind.Finite, numerator, denominator, double.NaN);
    }

    internal static ResultNumberSortKey DecimalBound(BigInteger significand, int exponent) => exponent >= 0
        ? new(Kind.Finite, significand * BigInteger.Pow(10, exponent), BigInteger.One, double.NaN)
        : new(Kind.Finite, significand, BigInteger.Pow(10, -exponent), double.NaN);

    public static ResultNumberSortKey? Capture(object value) => value switch
    {
        sbyte number => Integer(number),
        byte number => Integer(number),
        short number => Integer(number),
        ushort number => Integer(number),
        int number => Integer(number),
        uint number => Integer(number),
        long number => Integer(number),
        ulong number => Integer(number),
        nint number => Integer((long)number),
        nuint number => Integer((ulong)number),
        Int128 number => Integer(number),
        UInt128 number => Integer(number),
        BigInteger number => Integer(number),
        decimal number => Decimal(number),
        double number => Floating(number),
        float number => Floating(number),
        Half number => Floating((double)number),
        _ => null
    };

    public int CompareTo(ResultNumberSortKey other)
    {
        if (_kind != other._kind || _kind != Kind.Finite)
        {
            return ((int)_kind).CompareTo((int)other._kind);
        }

        return _denominator == other._denominator
            ? _numerator.CompareTo(other._numerator)
            : (_numerator * other._denominator).CompareTo(other._numerator * _denominator);
    }

    public bool Equals(ResultNumberSortKey other) => CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is ResultNumberSortKey other && Equals(other);

    public override int GetHashCode()
    {
        if (_kind != Kind.Finite)
        {
            return (int)_kind;
        }

        // Decimal and floating-point captures can represent the same exact ratio differently.
        var divisor = _denominator.IsOne ? BigInteger.One : BigInteger.GreatestCommonDivisor(_numerator, _denominator);
        return HashCode.Combine(_numerator / divisor, _denominator / divisor);
    }

    private static ResultNumberSortKey Integer(BigInteger value) => new(Kind.Finite, value, BigInteger.One, (double)value);

    private static ResultNumberSortKey Decimal(decimal value)
    {
        if (decimal.Truncate(value) == value)
        {
            return new(Kind.Finite, new BigInteger(value), BigInteger.One, (double)value);
        }

        Span<int> bits = stackalloc int[4];
        decimal.GetBits(value, bits);
        BigInteger magnitude = (UInt128)(uint)bits[0] | ((UInt128)(uint)bits[1] << 32) | ((UInt128)(uint)bits[2] << 64);
        var scale = (bits[3] >> 16) & 0xff;
        return new(Kind.Finite, bits[3] < 0 ? -magnitude : magnitude, BigInteger.Pow(10, scale), (double)value);
    }

    private static ResultNumberSortKey Floating(double value)
    {
        if (double.IsNaN(value)) return new(Kind.NaN);
        if (double.IsNegativeInfinity(value)) return new(Kind.NegativeInfinity);
        if (double.IsPositiveInfinity(value)) return new(Kind.PositiveInfinity);
        if (value == 0) return Integer(BigInteger.Zero);

        // A finite IEEE 754 double is its (possibly subnormal) significand times a power of two.
        var bits = BitConverter.DoubleToUInt64Bits(value);
        var biasedExponent = (int)((bits >> 52) & 0x7ff);
        var significand = bits & 0x000f_ffff_ffff_ffff;
        var exponent = biasedExponent == 0 ? -1074 : biasedExponent - 1075;
        if (biasedExponent != 0)
        {
            significand |= 1UL << 52;
        }
        if (exponent < 0)
        {
            var shift = Math.Min(BitOperations.TrailingZeroCount(significand), -exponent);
            significand >>= shift;
            exponent += shift;
        }

        BigInteger numerator = value < 0 ? -(BigInteger)significand : significand;
        return exponent >= 0 ? new(Kind.Finite, numerator << exponent, BigInteger.One, value, floating: true)
            : new(Kind.Finite, numerator, BigInteger.One << -exponent, value, floating: true);
    }
}
