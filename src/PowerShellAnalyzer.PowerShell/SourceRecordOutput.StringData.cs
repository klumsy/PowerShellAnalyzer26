using System.Text.RegularExpressions;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceRecordOutput
{
    internal static Output? ReadStringData(string text, char delimiter, CancellationToken token)
    {
        if (text.Length > 32_768) return null;
        var fields = new Dictionary<string, Value>(Names);
        foreach (var segment in text.AsSpan().Split('\n'))
        {
            token.ThrowIfCancellationRequested();
            var line = text.AsSpan()[segment].Trim();
            if (line.IsEmpty || line[0] == '#') continue;
            var separator = line.IndexOf(delimiter);
            if (separator <= 0 || fields.Count >= 128) return null;
            var key = line[..separator].Trim().ToString();
            if (!IsStoredFieldName(key) || fields.ContainsKey(key)) return null;
            try
            {
                // Invalid value escapes fail the native conversion, so they cannot yield a partial dictionary.
                fields.Add(key, new LiteralText(Regex.Unescape(line[(separator + 1)..].Trim().ToString())));
            }
            catch (ArgumentException)
            {
                return null;
            }
        }
        if (fields.Count == 0) return null;
        var record = new Fields(fields, IsDictionary: true);
        return new(record, 1) { ExactRows = [record] };
    }
}
