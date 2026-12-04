using System.Globalization;

namespace PowerShellAnalyzer.App.ViewModels;

internal readonly record struct QuickOpenCoordinate(int Line, int Column)
{
    internal bool IsValid => Line > 0 && Column > 0;

    internal static QuickOpenCoordinate? Split(string query, out string fileQuery)
    {
        fileQuery = query;
        if (!TryReadSuffix(query.AsSpan(), out var split, out var number)) return null;

        if (TryReadSuffix(query.AsSpan(0, split), out var priorSplit, out var line))
        {
            fileQuery = query[..priorSplit];
            return new(line, number);
        }

        fileQuery = query[..split];
        return new(number, 1);
    }

    private static bool TryReadSuffix(ReadOnlySpan<char> value, out int split, out int number)
    {
        split = value.LastIndexOf(':');
        number = 0;
        if (split <= 0 || split == value.Length - 1 ||
            OperatingSystem.IsWindows() && split == 1 && char.IsAsciiLetter(value[0])) return false;

        var digits = value[(split + 1)..];
        foreach (var digit in digits)
        {
            if (!char.IsAsciiDigit(digit)) return false;
        }

        // An overflowing suffix is still a requested coordinate, not a fuzzy file query.
        int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out number);
        return true;
    }

    internal int GetOffset(string text)
    {
        if (!IsValid) throw new ArgumentException("Line and column must be positive whole numbers.");
        var start = 0;
        for (var line = 1; line < Line; line++)
        {
            var breakIndex = text.AsSpan(start).IndexOfAny('\r', '\n');
            if (breakIndex < 0) throw new ArgumentException($"This source has no line {Line}.");
            start += breakIndex + 1;
            if (text[start - 1] == '\r' && start < text.Length && text[start] == '\n') start++;
        }

        var end = text.AsSpan(start).IndexOfAny('\r', '\n');
        if (Column - 1 > (end < 0 ? text.Length - start : end))
            throw new ArgumentException($"Line {Line} has no column {Column}.");
        return start + (Column - 1);
    }
}
