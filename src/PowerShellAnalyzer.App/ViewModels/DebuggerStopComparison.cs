using System.Globalization;
using System.Text;
using PowerShellAnalyzer.Application.Models;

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
            IReadOnlyList<ComparedLocal>? members = null;
            if (older is { HasCompleteName: true, Structure: { Shape: { } shape } left } &&
                newer is { HasCompleteName: true, Structure: { } right } && shape == right.Shape)
            {
                var differences = new List<ComparedLocal>();
                CompareMembers(differences, "", shape, left.Members, right.Members, left.IsShapeComplete, right.IsShapeComplete);
                members = differences.OrderBy(row => row.Result).ToArray();
                result = members.Any(row => row.IsDifference) ? Difference.MemberValues : Difference.Members;
            }
            rows.Add(new(newer?.Name ?? older?.Name ?? name, older, newer, result) { Members = members });
        }
        return rows.OrderBy(row => row.Result).ThenBy(row => row.Name, Names).ToArray();
    }

    private static bool HasCompleteNames(DebuggerStopArchive.RecordedFrame stop) =>
        stop.OmittedLocals == 0 && stop.Locals.All(local => local.HasCompleteName);

    private static void CompareMembers(List<ComparedLocal> rows, string parent, DebugCapturedLocalShape shape,
        IReadOnlyList<DebugCapturedLocalMember> before, IReadOnlyList<DebugCapturedLocalMember> after,
        bool completeBefore, bool completeAfter)
    {
        var comparer = shape == DebugCapturedLocalShape.Properties ? Names : StringComparer.Ordinal;
        var left = before.Where(member => member.ComparisonName is not null).ToLookup(member => member.ComparisonName!, comparer);
        var right = after.Where(member => member.ComparisonName is not null).ToLookup(member => member.ComparisonName!, comparer);
        var leftPartial = !completeBefore || before.Any(member => member.ComparisonName is null);
        var rightPartial = !completeAfter || after.Any(member => member.ComparisonName is null);

        foreach (var key in left.Select(group => group.Key).Union(right.Select(group => group.Key), comparer))
        {
            var oldRows = left[key].Take(2).ToArray();
            var newRows = right[key].Take(2).ToArray();
            var old = oldRows is [var onlyOld] ? onlyOld : null;
            var current = newRows is [var onlyNew] ? onlyNew : null;
            var path = parent + FormatSegment(shape, current?.ComparisonName ?? old?.ComparisonName ?? key);
            if (old?.ChildShape is { } childShape && current is { ChildShape: { } currentShape } &&
                childShape == currentShape && old.TypeName == current.TypeName)
            {
                CompareMembers(rows, path, childShape, old.Children, current.Children, old.IsChildShapeComplete, current.IsChildShapeComplete);
                continue;
            }

            var result = oldRows.Length > 1 || newRows.Length > 1 ? Difference.Unavailable
                : old is null ? leftPartial ? Difference.Unavailable : Difference.OnlySelected
                : current is null ? rightPartial ? Difference.Unavailable : Difference.OnlyBaseline
                : old.ComparisonValue is { } a && current.ComparisonValue is { } b ? a == b ? Difference.Same : Difference.Value
                : (old.ChildShape is not null || old.ComparisonValue is not null) &&
                    (current.ChildShape is not null || current.ComparisonValue is not null) &&
                    old.TypeName != current.TypeName ? Difference.Value
                : Difference.Unavailable;
            rows.Add(new(path, Project(old), Project(current), result));
        }

        if (leftPartial || rightPartial)
        {
            const string label = "Incomplete capture";
            rows.Add(new(parent.Length == 0 ? "(uncaptured members)" : parent + " (uncaptured members)",
                leftPartial ? new("", "", label, null, null) : null, rightPartial ? new("", "", label, null, null) : null,
                Difference.Unavailable));
        }

        static DebuggerStopArchive.RecordedLocal? Project(DebugCapturedLocalMember? member) => member is null ? null
            : new(member.Name, member.TypeName ?? "", member.ComparisonValue is { } scalar ? Escape(scalar.Text) : member.Value, null, null);
    }

    private static string FormatSegment(DebugCapturedLocalShape shape, string name) => shape switch
    {
        DebugCapturedLocalShape.Array => name,
        DebugCapturedLocalShape.StringKeys => "[\"" + Escape(name, quote: true) + "\"]",
        _ when name.Length > 0 && (char.IsAsciiLetter(name[0]) || name[0] == '_') &&
            name.All(character => char.IsAsciiLetterOrDigit(character) || character == '_') => "." + name,
        _ => ".\"" + Escape(name, quote: true) + "\""
    };

    private static string Escape(string text, bool quote = false)
    {
        var safe = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            safe.Append(character switch
            {
                '\\' => "\\\\",
                '"' when quote => "\\\"",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ when char.IsControl(character) || char.GetUnicodeCategory(character) is UnicodeCategory.Format or
                    UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator => $"\\u{(int)character:X4}",
                _ => character.ToString()
            });
        }
        return safe.ToString();
    }

    public enum Difference { Value, MemberValues, OnlySelected, OnlyBaseline, Unavailable, Members, Same }

    public sealed record ComparedLocal(string Name, DebuggerStopArchive.RecordedLocal? Before,
        DebuggerStopArchive.RecordedLocal? After, Difference Result)
    {
        public IReadOnlyList<ComparedLocal>? Members { get; init; }
        public string BaselineValue => Display(Before);
        public string SelectedValue => Display(After);
        public string BaselineDetails => Before?.Details ?? "No recorded value";
        public string SelectedDetails => After?.Details ?? "No recorded value";
        public bool IsDifference => Result is Difference.Value or Difference.MemberValues or Difference.OnlySelected or Difference.OnlyBaseline;
        public bool IsUncertain => Result == Difference.Unavailable || Result == Difference.Members && Members?.Any(row => row.IsUncertain) == true;
        public string Status => Result switch
        {
            Difference.Value => "Different",
            Difference.MemberValues => "Members differ",
            Difference.OnlySelected => "Selected only",
            Difference.OnlyBaseline => "Baseline only",
            Difference.Unavailable => "Not compared",
            Difference.Members => IsUncertain ? "Partial members" : "View members",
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
