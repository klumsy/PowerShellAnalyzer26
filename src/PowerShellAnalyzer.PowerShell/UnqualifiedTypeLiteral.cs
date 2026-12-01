namespace PowerShellAnalyzer.PowerShell;

internal static class UnqualifiedTypeLiteral
{
    private const int MaxNesting = 24;

    internal static bool TryFindEnd(ReadOnlySpan<char> source, out int last)
    {
        last = 0;
        var cursor = 1;
        if (!ReadType(source, ref cursor, 0) || !Take(source, ref cursor, ']'))
        {
            return false;
        }

        last = cursor - 1;
        return true;
    }

    private static bool ReadType(ReadOnlySpan<char> source, ref int cursor, int depth)
    {
        SkipSpace(source, ref cursor);
        if (depth == MaxNesting || !ReadName(source, ref cursor))
        {
            return false;
        }
        while (cursor < source.Length && source[cursor] is '.' or '+')
        {
            cursor++;
            if (!ReadName(source, ref cursor))
            {
                return false;
            }
        }

        // A comma may separate generic arguments or specify an array rank, but
        // never follow the completed type itself (which would name an assembly).
        var hasSuffix = false;
        while (Take(source, ref cursor, '['))
        {
            var rank = Take(source, ref cursor, ',');
            while (rank && Take(source, ref cursor, ',')) { }
            if (!Take(source, ref cursor, ']'))
            {
                if (rank || hasSuffix || !ReadType(source, ref cursor, depth + 1))
                {
                    return false;
                }
                while (Take(source, ref cursor, ','))
                {
                    if (!ReadType(source, ref cursor, depth + 1))
                    {
                        return false;
                    }
                }
                if (!Take(source, ref cursor, ']'))
                {
                    return false;
                }
            }
            hasSuffix = true;
        }

        return true;
    }

    private static bool ReadName(ReadOnlySpan<char> source, ref int cursor)
    {
        if (cursor >= source.Length || !(char.IsLetter(source[cursor]) || source[cursor] == '_'))
        {
            return false;
        }
        do
        {
            cursor++;
        }
        while (cursor < source.Length && (char.IsLetterOrDigit(source[cursor]) || source[cursor] == '_'));
        return true;
    }

    private static bool Take(ReadOnlySpan<char> source, ref int cursor, char character)
    {
        SkipSpace(source, ref cursor);
        if (cursor >= source.Length || source[cursor] != character)
        {
            return false;
        }
        cursor++;
        return true;
    }

    private static void SkipSpace(ReadOnlySpan<char> source, ref int cursor)
    {
        while (cursor < source.Length && source[cursor] is ' ' or '\t' or '\r' or '\n')
        {
            cursor++;
        }
    }
}
