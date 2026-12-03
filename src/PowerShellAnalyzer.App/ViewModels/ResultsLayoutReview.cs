using System.Globalization;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class ResultsLayoutReview
{
    internal ResultsLayoutReview(ResultsLayout incoming, ResultsLayout before, string fileName, string runspace)
    {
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
        Notice = matches.Length == 0 || incoming.Columns.Any(column => column.Key != ResultTableColumn.OutputClassKey) &&
            matches.All(column => column.Key == ResultTableColumn.OutputClassKey)
            ? "No saved result properties match this output."
            : !After.Columns.Any(column => column.Shown) ? "This layout would hide every column."
            : skippedRules > 0 ? $"{skippedRules} unavailable grouping or sort rules will be skipped. Your filter stays as it is."
            : "Only the table arrangement changes. Your results and filter stay as they are.";
        CanApply = matches.Length > 0 && After.Columns.Any(column => column.Shown) &&
            (incoming.Columns.All(column => column.Key == ResultTableColumn.OutputClassKey) ||
             matches.Any(column => column.Key != ResultTableColumn.OutputClassKey));
    }

    internal ResultsLayout Before { get; }
    internal ResultsLayout After { get; }
    public string FileName { get; }
    public string Target { get; }
    public string Summary { get; }
    public string Notice { get; }
    public string Grouping { get; }
    public string Sorting { get; }
    public bool CanApply { get; }
    public IReadOnlyList<ColumnRow> Columns { get; }

    private static ColumnRow Row(ResultsLayoutColumn column, string state) =>
        new(ResultTableColumn.Label(column.Key), column.Shown ? "Shown" : "Hidden",
            column.Width?.ToString("0.#", CultureInfo.InvariantCulture) ?? "Auto", state);

    private static string Describe(IEnumerable<string> keys) => string.Join("  /  ", keys);

    public sealed record ColumnRow(string Name, string Visibility, string Width, string State)
    {
        public bool Unavailable => State == "Unavailable";
    }
}
