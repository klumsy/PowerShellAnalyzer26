using System.Globalization;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class ResultsLayoutReview : ViewModelBase
{
    private readonly bool _canArrange;
    private readonly bool _saving;
    private bool _includeFilter;

    internal ResultsLayoutReview(ResultsLayout incoming, ResultsLayout before, string fileName, string runspace, bool saving = false)
    {
        _saving = saving;
        Before = before;
        FileName = fileName;
        Target = runspace;
        var existing = before.Columns.Select(column => column.Key).ToHashSet(StringComparer.Ordinal);
        var saved = incoming.Columns.Select(column => column.Key).ToHashSet(StringComparer.Ordinal);
        var matches = incoming.Columns.Where(column => existing.Contains(column.Key)).ToArray();
        var missing = incoming.Columns.Where(column => !existing.Contains(column.Key)).ToArray();
        var extra = before.Columns.Where(column => !saved.Contains(column.Key)).ToArray();
        var group = incoming.GroupBy.Where(key => existing.Contains(RunspaceTabViewModel.ResultGroupColumnKey(key))).ToArray();
        var sort = incoming.SortBy.Where(key => existing.Contains(key.Column)).ToArray();
        var nextGroup = group.Length == 0 && incoming.GroupBy.Count > 0 ? before.GroupBy : group;
        var nextSort = sort.Length == 0 ? before.SortBy : sort;
        var missingMeasure = incoming.GroupOrder?.Column is { } measure && !existing.Contains(measure);
        var groupOrder = nextGroup.Count == 0 ? null : missingMeasure ? before.GroupOrder : incoming.GroupOrder;
        After = new([.. matches, .. extra], nextGroup, nextSort) { GroupOrder = groupOrder };
        Columns = [.. matches.Select(column => Row(column, "Apply")),
            .. extra.Select(column => Row(column, "Keep")),
            .. missing.Select(column => new ColumnRow(ResultTableColumn.Label(column.Key), "-", "-", "Unavailable"))];
        Summary = $"{matches.Length} matching / {missing.Length} unavailable" + (extra.Length > 0 ? $" / {extra.Length} kept" : "");
        Grouping = nextGroup.Count == 0 ? "None" : Describe(nextGroup.Select(key => ResultTableColumn.Label(key)));
        if (groupOrder is not null) Grouping += $" | {groupOrder.Description}";
        Sorting = Describe(nextSort.Select(key => $"{ResultTableColumn.Label(key.Column)} {(key.Descending ? "desc" : "asc")}"));
        var skippedRules = incoming.GroupBy.Count - group.Length + incoming.SortBy.Count - sort.Length + (missingMeasure ? 1 : 0);
        Notice = saving ? "The file will contain filter text and selected values in plain text, but no output rows." :
            matches.Length == 0 || incoming.Columns.Any(column => column.Key != ResultTableColumn.OutputClassKey) &&
            matches.All(column => column.Key == ResultTableColumn.OutputClassKey)
            ? "No saved result properties match this output."
            : !After.Columns.Any(column => column.Shown) ? "This layout would hide every column."
            : skippedRules > 0 ? $"{skippedRules} unavailable grouping or sort rules will be skipped."
            : "Only the table arrangement changes unless you include the saved filter.";
        _canArrange = matches.Length > 0 && After.Columns.Any(column => column.Shown) &&
            (incoming.Columns.All(column => column.Key == ResultTableColumn.OutputClassKey) ||
             matches.Any(column => column.Key != ResultTableColumn.OutputClassKey));
        if (incoming.Filter is not { } filter) return;
        HasFilter = true;
        var matchedRules = filter.Rules.Where(rule => saving || existing.Contains(rule.Column)).ToArray();
        if (filter.Query.Trim().Length != 0 || matchedRules.Length != 0)
            ApplicableFilter = filter with { Rules = matchedRules };
        var skip = filter.Rules.Count - matchedRules.Length;
        FilterSummary = (filter.Query.Trim().Length == 0 ? "" : "Text query  |  ") +
            (saving ? $"{matchedRules.Length} column {(matchedRules.Length == 1 ? "rule" : "rules")}" :
                $"{matchedRules.Length} column {(matchedRules.Length == 1 ? "rule" : "rules")} to apply") +
            (skip > 0 ? $"  |  {skip} unavailable" : "") +
            (filter.KeepAcrossRuns ? "  |  Keep across runs" : "");
        FilterDetails = [
            .. (filter.Query.Trim().Length == 0 ? Array.Empty<string>() : new[] { $"Text query: {Preview(filter.Query)}" }),
            .. filter.Rules.Select(rule => $"{ResultTableColumn.Label(rule.Column)}: {DescribeRule(rule)}" +
                (!saving && !existing.Contains(rule.Column) ? " (unavailable)" : ""))
        ];
    }

    internal ResultsLayout Before { get; }
    internal ResultsLayout After { get; }
    internal ResultsLayoutFilter? ApplicableFilter { get; }
    public string FileName { get; }
    public string Target { get; }
    public string Summary { get; }
    public string Notice { get; }
    public string Grouping { get; }
    public string Sorting { get; }
    public bool CanApply => _canArrange && (!_saving || IncludeFilter);
    public IReadOnlyList<ColumnRow> Columns { get; }
    public string DialogTitle => _saving ? "Save Results Layout with Filter" : "Apply Results Layout";
    public string ActionLabel => _saving ? "Continue to Save" : "Apply Layout";
    public bool HasFilter { get; }
    public bool CanIncludeFilter => ApplicableFilter is not null;
    public string FilterSummary { get; } = "";
    public IReadOnlyList<string> FilterDetails { get; } = [];
    public string IncludeFilterLabel => _saving ? "Include these values in the file" : "Apply saved filter (replaces the current filter)";
    public bool IncludeFilter
    {
        get => _includeFilter;
        set
        {
            if (SetProperty(ref _includeFilter, value && CanIncludeFilter)) OnPropertyChanged(nameof(CanApply));
        }
    }

    private static ColumnRow Row(ResultsLayoutColumn column, string state) =>
        new(ResultTableColumn.Label(column.Key), column.Shown ? "Shown" : "Hidden",
            column.Width?.ToString("0.#", CultureInfo.InvariantCulture) ?? "Auto", state);

    private static string Describe(IEnumerable<string> keys) => string.Join("  /  ", keys);

    private static string DescribeRule(ResultsLayoutFilterRule rule)
    {
        if (rule.Keep is { Count: 0 }) return "Keep no values";
        if (rule.Keep is { } keep) return Choices("Keep", keep);
        var range = rule.Range is { } bounds
            ? $"{bounds.Kind} {(bounds.Lower.Length == 0 ? "any" : Preview(bounds.Lower))} to {(bounds.Upper.Length == 0 ? "any" : Preview(bounds.Upper))}"
            : "";
        return rule.Exclude is { Count: > 0 } excluded
            ? (range.Length == 0 ? "" : range + "; ") + Choices("Exclude", excluded)
            : range;

        static string Choices(string label, IReadOnlyList<ResultsLayoutFilterValue> values) =>
            $"{label} {values.Count}: {string.Join(", ", values.Take(3).Select(Value))}" + (values.Count > 3 ? ", ..." : "");

        static string Value(ResultsLayoutFilterValue value) => value.Data is not { } data ? value.Kind.ToString() :
            value.Kind == ResultsFilterValueKind.Date && long.TryParse(data, CultureInfo.InvariantCulture, out var ticks)
                ? new DateTime(ticks).ToString("s", CultureInfo.InvariantCulture)
                : value.Kind == ResultsFilterValueKind.Number && data.EndsWith("/1", StringComparison.Ordinal)
                    ? Preview(data[..^2]) : $"{value.CaptionKind?.ToString() ?? value.Kind.ToString()} {Preview(data)}";
    }

    private static string Preview(string text) => string.Concat(text.Take(90).Select(character =>
        char.IsControl(character) || char.GetUnicodeCategory(character) == UnicodeCategory.Format || char.IsSurrogate(character)
            ? $"\\u{(int)character:X4}" : character.ToString())) + (text.Length > 90 ? "..." : "");

    public sealed record ColumnRow(string Name, string Visibility, string Width, string State)
    {
        public bool Unavailable => State == "Unavailable";
    }
}
