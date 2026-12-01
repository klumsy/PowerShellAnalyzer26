namespace PowerShellAnalyzer.Application.Models;

public static class CapturedPropertyComparison
{
    public static Snapshot Capture(string label, ObjectInspectionSnapshot snapshot, CancellationToken token)
    {
        var properties = new Dictionary<string, Property>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in snapshot.SummaryEntries)
        {
            token.ThrowIfCancellationRequested();
            properties.TryAdd(entry.Name, new(entry.Name, entry.IsDeferred ? "Not read" : entry.Value,
                entry.ValueType?.FullName, entry.RawValue is null, entry.IsDeferred || entry.IsError));
        }

        return new(label, snapshot.TypeName, snapshot.IsPreview, properties.AsReadOnly());
    }

    public static IReadOnlyList<Row> Compare(Snapshot baseline, Snapshot current, CancellationToken token)
    {
        var names = baseline.Properties.Keys.Union(current.Properties.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase);
        var rows = new List<Row>();
        foreach (var name in names)
        {
            token.ThrowIfCancellationRequested();
            baseline.Properties.TryGetValue(name, out var before);
            current.Properties.TryGetValue(name, out var after);
            var difference = (before, after) switch
            {
                (null, _) => baseline.IsPreview ? Difference.Unavailable : Difference.Added,
                (_, null) => current.IsPreview ? Difference.Unavailable : Difference.Removed,
                ({ IsUnavailable: true }, _) or (_, { IsUnavailable: true }) => Difference.Unavailable,
                _ => before == after ? Difference.SameDisplay : Difference.Changed
            };
            rows.Add(new(after?.Name ?? before!.Name, difference, Show(before, baseline.IsPreview), Show(after, current.IsPreview),
                before?.TypeName, after?.TypeName));
        }
        return rows.AsReadOnly();

        static string Show(Property? property, bool preview) => property?.Display ?? (preview ? "(not captured)" : "(not present)");
    }

    public sealed record Snapshot(string Label, string TypeName, bool IsPreview, IReadOnlyDictionary<string, Property> Properties)
    {
        public string TypeLabel => IsPreview ? $"{TypeName} (preview)" : TypeName;
    }

    public sealed record Property(string Name, string Display, string? TypeName, bool IsNull, bool IsUnavailable);

    public enum Difference { Added, Removed, Changed, Unavailable, SameDisplay }

    public sealed record Row(string Name, Difference Kind, string BaselineValue, string CurrentValue, string? BaselineType, string? CurrentType)
    {
        public string Status => Kind == Difference.SameDisplay ? "Same display" : Kind.ToString();
        public bool IsAdded => Kind == Difference.Added;
        public bool IsRemoved => Kind == Difference.Removed;
        public bool IsChanged => Kind == Difference.Changed;
        private bool HasTypeChange => IsChanged && BaselineType is not null && CurrentType is not null && BaselineType != CurrentType;
        public string BaselineCell => HasTypeChange ? WithShortType(BaselineValue, BaselineType!) : BaselineValue;
        public string CurrentCell => HasTypeChange ? WithShortType(CurrentValue, CurrentType!) : CurrentValue;
        public string BaselineDetails => WithType(BaselineValue, BaselineType);
        public string CurrentDetails => WithType(CurrentValue, CurrentType);

        private static string WithType(string value, string? type) => type is null ? value : $"{value}\nType: {type}";
        private static string WithShortType(string value, string type) =>
            $"{value}  [{(type.Contains('[') ? type : type[(type.LastIndexOf('.') + 1)..])}]";
    }
}
