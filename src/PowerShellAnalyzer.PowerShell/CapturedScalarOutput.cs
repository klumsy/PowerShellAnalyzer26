using System.Globalization;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class CapturedScalarOutput
{
    private const int MaxText = 320;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    internal static CapturedOutputScalar? Read(object? value)
    {
        var text = value switch
        {
            null => "<null>",
            string { Length: <= MaxText } textValue => textValue,
            char character => character.ToString(),
            bool boolean => boolean ? "true" : "false",
            DateTime time => time.ToString("O", Invariant),
            DateTimeOffset time => time.ToString("O", Invariant),
            DateOnly date => date.ToString("O", Invariant),
            TimeOnly time => time.ToString("O", Invariant),
            TimeSpan duration => duration.ToString("c", Invariant),
            Guid identifier => identifier.ToString("D"),
            decimal number => number.ToString("G29", Invariant),
            Half or float or double => ((IFormattable)value).ToString("R", Invariant),
            sbyte or byte or short or ushort or int or uint or long or ulong or nint or nuint or Int128 or UInt128 =>
                ((IFormattable)value).ToString(null, Invariant),
            _ => null
        };
        return text is null ? null : new(value?.GetType().FullName ?? "null", text);
    }
}
