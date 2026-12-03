using System.Globalization;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed record InspectorObjectChoice(InspectorTargetViewModel Target, string Identity, string TypeName, string SourceKind, int? Ordinal)
{
    public string OrdinalLabel => Ordinal is { } ordinal ? $"#{ordinal.ToString(CultureInfo.InvariantCulture)}" : string.Empty;

    public string AccessibleLabel => $"{OrdinalLabel} {Identity}, {SourceKind}, {TypeName}";

    internal static InspectorObjectChoice Capture(InspectorTargetViewModel target) =>
        new(target, target.PickerIdentity, target.TypeName, target.SourceKind, target.PickerOrdinal);

    internal static InspectorObjectChoice[] Filter(InspectorObjectChoice[] captures, string query, CancellationToken token)
    {
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0) return captures;
        var parsed = terms.Select(term => (Text: term, Ordinal: term.Length > 1 && term[0] == '#' &&
            int.TryParse(term.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? (int?)number : null)).ToArray();
        var matches = new List<InspectorObjectChoice>();
        foreach (var row in captures)
        {
            token.ThrowIfCancellationRequested();
            var all = true;
            foreach (var term in parsed)
            {
                if (term.Ordinal is { } ordinal ? row.Ordinal == ordinal :
                    row.Identity.Contains(term.Text, StringComparison.OrdinalIgnoreCase) ||
                    row.TypeName.Contains(term.Text, StringComparison.OrdinalIgnoreCase) ||
                    row.SourceKind.Contains(term.Text, StringComparison.OrdinalIgnoreCase)) continue;
                all = false;
                break;
            }
            if (all) matches.Add(row);
        }
        return matches.ToArray();
    }
}
