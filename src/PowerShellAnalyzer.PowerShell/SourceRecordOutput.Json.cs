using System.Text;
using System.Text.Json;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceRecordOutput
{
    internal static Output? ReadJson(string text, bool asHashtable, CancellationToken token)
    {
        if (text.Length > 32_768) return null;
        var remaining = 1024;
        try
        {
            using var parsed = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 12 });
            if (parsed.RootElement.ValueKind == JsonValueKind.Object)
                return ReadValue(parsed.RootElement) is Fields record ? new(record, 1) { ExactRows = [record] } : null;
            if (parsed.RootElement.ValueKind != JsonValueKind.Array || parsed.RootElement.GetArrayLength() is < 1 or > 32)
                return null;
            Fields? common = null;
            var exact = new List<Fields>();
            foreach (var row in parsed.RootElement.EnumerateArray())
            {
                if (ReadValue(row) is not Fields fields) return null;
                exact.Add(fields);
                common = common is null ? fields : (Fields)Common(common, fields);
            }
            return new(common!, exact.Count) { ExactRows = exact };
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or EncoderFallbackException)
        {
            // JSON syntax and Unicode validation may be deferred until a property or string is read.
            return null;
        }

        Value? ReadValue(JsonElement element)
        {
            token.ThrowIfCancellationRequested();
            if (--remaining < 0) return null;
            if (element.ValueKind == JsonValueKind.Object)
            {
                var members = new Dictionary<string, Value>(asHashtable ? StringComparer.Ordinal : Names);
                // Case variants in hashtables have distinct values but an ambiguous completion label.
                var seen = new HashSet<string>(Names);
                foreach (var entry in element.EnumerateObject())
                {
                    var key = entry.Name;
                    if (key.Length > 256 || string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl) ||
                        Reserved.Contains(key) || !seen.Add(key) || ReadValue(entry.Value) is not { } value)
                        return null;
                    members.Add(key, value);
                }
                return new Fields(members, IsDictionary: asHashtable, CaseSensitive: asHashtable);
            }
            if (element.ValueKind == JsonValueKind.Array)
            {
                var items = new List<Value>();
                foreach (var item in element.EnumerateArray())
                {
                    if (ReadValue(item) is not { } value) return null;
                    items.Add(value);
                }
                return new Items(items);
            }
            if (element.ValueKind == JsonValueKind.String) _ = element.GetString();
            if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out var integer))
                return new LiteralInteger(integer, IsInt64: true);
            return Unknown;
        }
    }
}
