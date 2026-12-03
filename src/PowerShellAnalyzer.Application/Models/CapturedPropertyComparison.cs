namespace PowerShellAnalyzer.Application.Models;

public static partial class CapturedPropertyComparison
{
    public static Snapshot Capture(string label, ObjectInspectionSnapshot snapshot, CancellationToken token)
    {
        var nested = snapshot.Tree.Where(root => root.CapturedPath == CapturedPropertyPath.Root)
            .SelectMany(root => root.Children).Where(node => node.CapturedPath is not null)
            .ToLookup(node => node.CapturedPath!, StringComparer.Ordinal);
        var budget = NestedLimit;
        var properties = new Dictionary<string, Property>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in snapshot.SummaryEntries)
        {
            token.ThrowIfCancellationRequested();
            var path = CapturedPropertyPath.Property(CapturedPropertyPath.Root, entry.Name);
            var node = nested[path].Take(2).ToArray();
            var value = node is [var single] ? single : null;
            properties.TryAdd(entry.Name, new(entry.Name, entry.IsDeferred ? "Not read" : entry.Value,
                entry.ValueType?.FullName, entry.RawValue is null,
                entry.IsDeferred || entry.IsError || node.Length > 1 || entry.ComparisonKind == InspectionComparisonKind.Unavailable ||
                value?.ComparisonKind == InspectionComparisonKind.Unavailable)
            {
                Branch = value is not null && IsBranch(value.ComparisonKind)
                    ? CaptureBranch(value, ref budget, token)
                    : IsBranch(entry.ComparisonKind) ? new(entry.ComparisonKind, entry.ValueType?.FullName, false, []) : null
            });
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
            CompareProperty(after?.Name ?? before!.Name, before, after, baseline.HasCompleteProperties, current.HasCompleteProperties, rows, token);
        }
        return rows.AsReadOnly();
    }

    public sealed record Snapshot(string Label, string TypeName, bool IsPreview, IReadOnlyDictionary<string, Property> Properties)
    {
        public string TypeLabel => IsPreview ? $"{TypeName} (preview)" : TypeName;
        public bool HasCompleteProperties { get; init; } = !IsPreview;
    }

    public sealed record Pair(Snapshot Baseline, Snapshot Current, IReadOnlyList<Row> Rows);

    public sealed record Property(string Name, string Display, string? TypeName, bool IsNull, bool IsUnavailable)
    {
        internal Branch? Branch { get; init; }
    }

    public enum Difference { Added, Removed, Changed, Unavailable, SameDisplay }

    public sealed record Row(string Name, Difference Kind, string BaselineValue, string CurrentValue, string? BaselineType, string? CurrentType)
    {
        public bool IsNested { get; init; }
        public string? CoverageNotice { get; init; }
        public string Status => Kind == Difference.SameDisplay ? "Same display" : Kind.ToString();
        public bool IsAdded => Kind == Difference.Added;
        public bool IsRemoved => Kind == Difference.Removed;
        public bool IsChanged => Kind == Difference.Changed;
        private bool HasTypeChange => IsChanged && BaselineType is not null && CurrentType is not null && BaselineType != CurrentType;
        public string BaselineCell => HasTypeChange ? WithShortType(BaselineValue, BaselineType!) : BaselineValue;
        public string CurrentCell => HasTypeChange ? WithShortType(CurrentValue, CurrentType!) : CurrentValue;
        public string BaselineDetails => WithCoverage(BaselineValue, BaselineType);
        public string CurrentDetails => WithCoverage(CurrentValue, CurrentType);

        private string WithCoverage(string value, string? type) => CoverageNotice is null
            ? WithType(value, type) : $"{WithType(value, type)}\n{CoverageNotice}";

        private static string WithType(string value, string? type) => type is null ? value : $"{value}\nType: {type}";
        private static string WithShortType(string value, string type) =>
            $"{value}  [{(type.Contains('[') ? type : type[(type.LastIndexOf('.') + 1)..])}]";
    }
}
