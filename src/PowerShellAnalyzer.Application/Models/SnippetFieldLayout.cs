namespace PowerShellAnalyzer.Application.Models;

public readonly record struct SnippetFieldOccurrence(string Value, int Offset);

public static class SnippetFieldLayout
{
    public static IReadOnlyList<SnippetFieldOccurrence> Resolve(SnippetDefinition snippet)
    {
        if (snippet.EditableFields is not { Count: > 0 and <= 12 } fields ||
            snippet.ScriptText is not { Length: > 0 and <= 16384 } source)
        {
            return [];
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var occurrences = new List<SnippetFieldOccurrence>();
        foreach (var field in fields)
        {
            if (string.IsNullOrWhiteSpace(field) || field.Contains('\n') || field.Contains('\r') ||
                field.Contains('\t') || !seen.Add(field))
            {
                return [];
            }

            var offset = source.IndexOf(field, StringComparison.Ordinal);
            if (offset < 0)
            {
                return [];
            }

            do
            {
                if (occurrences.Count == 64)
                {
                    return [];
                }
                occurrences.Add(new(field, offset));
                offset = source.IndexOf(field, offset + 1, StringComparison.Ordinal);
            }
            while (offset >= 0);
        }

        occurrences.Sort(static (left, right) => left.Offset.CompareTo(right.Offset));
        for (var index = 1; index < occurrences.Count; index++)
        {
            var previous = occurrences[index - 1];
            // Adjacent fields would share moving anchors when one field is edited.
            if (occurrences[index].Offset <= previous.Offset + previous.Value.Length)
            {
                return [];
            }
        }
        return occurrences;
    }
}
