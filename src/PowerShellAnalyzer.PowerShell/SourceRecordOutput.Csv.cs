namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceRecordOutput
{
    internal static Output? ReadCsv(string text, char delimiter, IReadOnlyList<string>? headerOverride, CancellationToken token)
    {
        if (text.Length > DiskSiblingSource.MaximumBytes || text.Contains('\0')) return null;

        var columns = headerOverride;
        var offset = 0;
        var records = 0;
        while (offset < text.Length)
        {
            token.ThrowIfCancellationRequested();
            if (text[offset] is '\r' or '\n')
            {
                NextLine(text, ref offset);
                continue;
            }
            // TYPE and W3C directives can change how PowerShell understands the stream.
            if (text[offset] == '#') return null;

            var readHeader = columns is null;
            var names = readHeader ? new List<string>() : null;
            var fields = 0;
            do
            {
                if (++fields > 128 || !ReadCsvField(text, delimiter, readHeader, ref offset, out var field))
                    return null;
                if (readHeader) names!.Add(field!);
                if (offset == text.Length || text[offset] is '\r' or '\n') break;
                offset++; // The only other allowed terminator is the delimiter.
            }
            while (true);

            if (readHeader) columns = names;
            else records++;
            if (offset < text.Length) NextLine(text, ref offset);
        }
        if (columns is null || records == 0) return null;

        var generated = 0;
        var members = new Dictionary<string, Value>(Names);
        foreach (var raw in columns)
        {
            var name = raw.Length == 0 ? $"H{++generated}" : raw;
            if (name.Length > 256 || string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) ||
                Reserved.Contains(name) || !members.TryAdd(name, Unknown))
                return null;
        }
        return new(new Fields(members), records);
    }

    private static bool ReadCsvField(string text, char delimiter, bool capture, ref int offset, out string? field)
    {
        field = null;
        if (offset < text.Length && text[offset] == '"')
        {
            var start = ++offset;
            while (offset < text.Length)
            {
                if (text[offset++] != '"') continue;
                if (offset < text.Length && text[offset] == '"')
                {
                    offset++;
                    continue;
                }
                if (offset < text.Length && text[offset] != delimiter && text[offset] is not ('\r' or '\n'))
                    return false;
                if (capture) field = text[start..(offset - 1)].Replace("\"\"", "\"", StringComparison.Ordinal);
                return true;
            }
            return false;
        }

        var bareStart = offset;
        while (offset < text.Length && text[offset] != delimiter && text[offset] is not ('\r' or '\n'))
        {
            if (text[offset++] == '"') return false;
        }
        if (capture)
        {
            var raw = text.AsSpan(bareStart, offset - bareStart);
            // PowerShell's whitespace rules for loose headers are not RFC-delimited syntax.
            if (!raw.SequenceEqual(raw.Trim())) return false;
            field = raw.ToString();
        }
        return true;
    }

    private static void NextLine(string text, ref int offset)
    {
        if (text[offset++] == '\r' && offset < text.Length && text[offset] == '\n') offset++;
    }
}
