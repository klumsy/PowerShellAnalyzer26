using static PowerShellAnalyzer.Application.Services.CapturedOutputComparison;

namespace PowerShellAnalyzer.Application.Services;

public static class OutputComparisonSearch
{
    public sealed record Hit(int RowIndex, ComparedOutputRow Row, int FieldIndex, ComparedOutputField? Field);

    public static IReadOnlyList<Hit> Find(IReadOnlyList<ComparedOutputRow> rows, string query, bool includeSameFields,
        CancellationToken token)
    {
        query = query.Trim();
        if (query.Length == 0) return [];

        var hits = new List<Hit>();
        for (var i = 0; i < rows.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[i];
            var first = hits.Count;
            var visibleIndex = 0;
            foreach (var field in row.Fields)
            {
                token.ThrowIfCancellationRequested();
                if (!includeSameFields && field.Difference == Status.SameCaptured) continue;
                if (Contains(field.Name) || Contains(field.Before?.Text) || Contains(field.After?.Text))
                    hits.Add(new(i, row, visibleIndex, field));
                visibleIndex++;
            }

            if (first == hits.Count && (Contains(row.Identity) || Contains(row.BeforeRow) || Contains(row.AfterRow)))
                hits.Add(new(i, row, -1, null));
        }
        return hits;

        bool Contains(string? text) => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
    }
}
