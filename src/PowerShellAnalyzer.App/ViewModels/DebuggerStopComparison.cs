namespace PowerShellAnalyzer.App.ViewModels;

public static class DebuggerStopComparison
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal static IReadOnlyList<ComparedLocal> Compare(DebuggerStopArchive.RecordedFrame baseline, DebuggerStopArchive.RecordedFrame selection)
    {
        if (!baseline.HasVerifiedLocals || !selection.HasVerifiedLocals) return [];
        var before = baseline.Locals.ToLookup(local => local.Name, Names);
        var after = selection.Locals.ToLookup(local => local.Name, Names);
        var names = before.Select(group => group.Key).Union(after.Select(group => group.Key), Names);
        var rows = new List<ComparedLocal>();
        var knowsBefore = HasCompleteNames(baseline);
        var knowsAfter = HasCompleteNames(selection);

        foreach (var name in names)
        {
            var oldRows = before[name].Take(2).ToArray();
            var newRows = after[name].Take(2).ToArray();
            var older = oldRows is [var singleBefore] ? singleBefore : null;
            var newer = newRows is [var singleAfter] ? singleAfter : null;
            var result =
                oldRows.Length > 1 || newRows.Length > 1 || older is { HasCompleteName: false } || newer is { HasCompleteName: false }
                    ? Difference.Unavailable
                : older is null ? knowsBefore ? Difference.OnlySelected : Difference.Unavailable
                : newer is null ? knowsAfter ? Difference.OnlyBaseline : Difference.Unavailable
                : !older.HasComparableValue || !newer.HasComparableValue ? Difference.Unavailable
                : older.Type == newer.Type && older.Value == newer.Value ? Difference.Same : Difference.Value;
            rows.Add(new(newer?.Name ?? older?.Name ?? name, older, newer, result));
        }
        return rows.OrderBy(row => row.Result).ThenBy(row => row.Name, Names).ToArray();
    }

    private static bool HasCompleteNames(DebuggerStopArchive.RecordedFrame stop) =>
        stop.OmittedLocals == 0 && stop.Locals.All(local => local.HasCompleteName);

    public enum Difference { Value, OnlySelected, OnlyBaseline, Unavailable, Same }

    public sealed record ComparedLocal(string Name, DebuggerStopArchive.RecordedLocal? Before,
        DebuggerStopArchive.RecordedLocal? After, Difference Result)
    {
        public string BaselineValue => Display(Before);
        public string SelectedValue => Display(After);
        public string BaselineDetails => Before?.Details ?? "No recorded value";
        public string SelectedDetails => After?.Details ?? "No recorded value";
        public bool IsDifference => Result is Difference.Value or Difference.OnlySelected or Difference.OnlyBaseline;
        public bool IsUncertain => Result == Difference.Unavailable;
        public string Status => Result switch
        {
            Difference.Value => "Different",
            Difference.OnlySelected => "Selected only",
            Difference.OnlyBaseline => "Baseline only",
            Difference.Unavailable => "Not compared",
            _ => "Same capture"
        };

        private static string Display(DebuggerStopArchive.RecordedLocal? local) => local?.Value switch
        {
            null => "No capture",
            "" => "(empty string)",
            var value => value
        };
    }
}
