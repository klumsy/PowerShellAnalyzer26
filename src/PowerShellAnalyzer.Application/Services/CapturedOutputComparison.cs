using System.Collections.Immutable;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public static class CapturedOutputComparison
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public enum Status { Added, Removed, Changed, SameCaptured, Unavailable }

    public sealed record Side(PipelineOutputCapture Capture, bool CompletedWithoutErrors)
    {
        public bool HasAllRows => CompletedWithoutErrors && Capture.Objects.Count == Capture.TotalOutputs;
    }

    public sealed record ComparedOutputField(string Name, Status Difference, CapturedOutputScalar? Before, CapturedOutputScalar? After)
    {
        public ImmutableArray<int> BeforeIndexes { get; init; }
        public ImmutableArray<int> AfterIndexes { get; init; }
        public string State => StatusLabel(Difference);
        public string BeforeText => Before?.Text ?? (Difference == Status.Added ? "(not present)" : "(not captured)");
        public string AfterText => After?.Text ?? (Difference == Status.Removed ? "(not present)" : "(not captured)");
        public string BeforeType => Before?.TypeLabel ?? "";
        public string AfterType => After?.TypeLabel ?? "";
    }

    public sealed record ComparedOutputRow(string Identity, Status Difference, string BeforeRow, string AfterRow, string Detail,
        IReadOnlyList<ComparedOutputField> Fields)
    {
        public int? BeforeNumber { get; init; }
        public int? AfterNumber { get; init; }
        public string State => StatusLabel(Difference);
        public bool IsAdded => Difference == Status.Added;
        public bool IsRemoved => Difference == Status.Removed;
        public bool IsChanged => Difference == Status.Changed;
        public bool IsUnavailable => Difference == Status.Unavailable;
    }

    public static IReadOnlyList<string> MatchKeys(Side baseline, Side current) =>
        Keys(current).Intersect(Keys(baseline), Names).Order(Names).ToArray();

    public static IReadOnlyList<ComparedOutputRow> Compare(Side baseline, Side current, string? matchKey, CancellationToken token) =>
        PairRows(baseline.Capture.Objects, current.Capture.Objects, baseline.HasAllRows, current.HasAllRows, matchKey,
            row => row.Number, ReadKey, CompareRow, token);

    internal static IReadOnlyList<ComparedOutputRow> PairRows<T>(IReadOnlyList<T> baseline, IReadOnlyList<T> current,
        bool baselineComplete, bool currentComplete, string? matchKey, Func<T, int> number, Func<T, string, CapturedOutputScalar?> readKey,
        Func<string, T?, T?, bool, bool, CancellationToken, ComparedOutputRow> compare, CancellationToken token) where T : class
    {
        if (!string.IsNullOrEmpty(matchKey))
            return CompareKeys(baseline, current, baselineComplete, currentComplete, matchKey, number, readKey, compare, token);
        var left = baseline.ToDictionary(number);
        var right = current.ToDictionary(number);
        return left.Keys.Union(right.Keys).Order().Select(position =>
        {
            token.ThrowIfCancellationRequested();
            return compare($"#{position}", left.GetValueOrDefault(position), right.GetValueOrDefault(position),
                baselineComplete, currentComplete, token) with
            { BeforeNumber = left.ContainsKey(position) ? position : null, AfterNumber = right.ContainsKey(position) ? position : null };
        }).ToArray();
    }

    private static IReadOnlyList<ComparedOutputRow> CompareKeys<T>(IReadOnlyList<T> baseline, IReadOnlyList<T> current,
        bool baselineComplete, bool currentComplete, string name, Func<T, int> number, Func<T, string, CapturedOutputScalar?> readKey,
        Func<string, T?, T?, bool, bool, CancellationToken, ComparedOutputRow> compare, CancellationToken token) where T : class
    {
        var left = Index(baseline, name, readKey, token);
        var right = Index(current, name, readKey, token);
        var result = new List<ComparedOutputRow>();
        foreach (var key in right.Keys.Keys.Union(left.Keys.Keys))
        {
            token.ThrowIfCancellationRequested();
            var before = left.Keys.GetValueOrDefault(key) ?? [];
            var after = right.Keys.GetValueOrDefault(key) ?? [];
            var label = $"{key.Text}  [{key.TypeLabel}]";
            if (before.Count > 1 || after.Count > 1)
            {
                result.Add(new(label, Status.Unavailable, RowNumbers(before, number), RowNumbers(after, number),
                    "Duplicate typed key in the captured rows; no pairing was guessed.", []));
                continue;
            }
            result.Add(compare(label, before.FirstOrDefault(), after.FirstOrDefault(),
                baselineComplete && left.Unknown.Count == 0, currentComplete && right.Unknown.Count == 0, token) with
            { BeforeNumber = before.Count == 1 ? number(before[0]) : null, AfterNumber = after.Count == 1 ? number(after[0]) : null });
        }

        foreach (var row in right.Unknown)
            result.Add(new($"#{number(row)}", Status.Unavailable, "", $"#{number(row)}", $"Current row has no comparable {name} key.", [])
            { AfterNumber = number(row) });
        foreach (var row in left.Unknown)
            result.Add(new($"#{number(row)}", Status.Unavailable, $"#{number(row)}", "", $"Baseline row has no comparable {name} key.", [])
            { BeforeNumber = number(row) });
        return result.ToArray();
    }

    private static ComparedOutputRow CompareRow(string label, CapturedPipelineObject? before, CapturedPipelineObject? after,
        bool baselineComplete, bool currentComplete, CancellationToken token)
    {
        var beforeNumber = before is null ? "" : $"#{before.Number}";
        var afterNumber = after is null ? "" : $"#{after.Number}";
        if (before is null || after is null)
        {
            var removed = after is null;
            var row = before ?? after!;
            if (!(removed ? currentComplete : baselineComplete))
                return new(label, Status.Unavailable, beforeNumber, afterNumber,
                    "The other side is partial or has an unavailable key; absence is not proven.", []);
            var state = removed ? Status.Removed : Status.Added;
            var fields = row.ComparableShape?.Fields.Select(field => new ComparedOutputField(field.Name,
                field.Scalar is null ? Status.Unavailable : state, removed ? field.Scalar : null,
                removed ? null : field.Scalar)).ToArray() ?? [];
            return new(label, state, beforeNumber, afterNumber, removed ? "Only in baseline" : "Only in current", fields);
        }

        if (before.ComparableShape is not { } left || after.ComparableShape is not { } right)
            return new(label, Status.Unavailable, beforeNumber, afterNumber,
                "A comparable scalar or stored property bag was not captured on both sides.", []);

        var fieldsBefore = ProjectFields(left);
        var fieldsAfter = ProjectFields(right);
        var details = new List<ComparedOutputField>();
        foreach (var name in fieldsAfter.Keys.Union(fieldsBefore.Keys, Names).Order(Names))
        {
            token.ThrowIfCancellationRequested();
            fieldsBefore.TryGetValue(name, out var first);
            fieldsAfter.TryGetValue(name, out var last);
            var difference = (first, last) switch
            {
                (null, { Scalar: not null }) when left.IsComplete => Status.Added,
                ({ Scalar: not null }, null) when right.IsComplete => Status.Removed,
                ({ Scalar: { } a }, { Scalar: { } b }) => a == b ? Status.SameCaptured : Status.Changed,
                _ => Status.Unavailable
            };
            details.Add(new(last?.Name ?? first?.Name ?? name, difference, first?.Scalar, last?.Scalar));
        }

        var count = details.Count(field => field.Difference is Status.Added or Status.Removed or Status.Changed);
        var unavailable = !left.IsComplete || !right.IsComplete || details.Any(field => field.Difference == Status.Unavailable);
        var typeChanged = before.TypeName != after.TypeName;
        var stateOfRow = count > 0 || typeChanged ? Status.Changed : unavailable ? Status.Unavailable : Status.SameCaptured;
        var description = stateOfRow switch
        {
            Status.Changed => (typeChanged ? $"Type: {before.TypeLabel} to {after.TypeLabel}; " : "") +
                $"{count} field{(count == 1 ? "" : "s")} changed" + (unavailable ? "; some values unavailable" : ""),
            Status.Unavailable => "No observed changes; some values were unavailable.",
            _ => "No differences in captured fields."
        };
        return new(label, stateOfRow, beforeNumber, afterNumber, description, details.ToArray());
    }

    private static Dictionary<string, CapturedOutputField> ProjectFields(CapturedOutputShape shape) =>
        shape.Fields.GroupBy(field => field.Name, Names).ToDictionary(group => group.Key,
            group => group.Count() == 1 ? group.First() : new(group.Key, null), Names);

    private static IEnumerable<string> Keys(Side side) =>
        side.Capture.Objects.SelectMany(row => row.ComparableShape?.Fields ?? [])
            .Where(field => field.Scalar is { TypeName: not "null" }).Select(field => field.Name);

    private static CapturedOutputScalar? ReadKey(CapturedPipelineObject row, string name) =>
        row.ComparableShape?.Fields.Where(field => Names.Equals(field.Name, name)).Take(2).ToArray() is
            [{ Scalar: { TypeName: not "null" } scalar }] ? scalar : null;

    private static (Dictionary<CapturedOutputScalar, List<T>> Keys, List<T> Unknown)
        Index<T>(IReadOnlyList<T> rows, string name, Func<T, string, CapturedOutputScalar?> readKey, CancellationToken token)
    {
        var keys = new Dictionary<CapturedOutputScalar, List<T>>();
        var unknown = new List<T>();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (readKey(row, name) is not { } scalar)
            {
                unknown.Add(row);
                continue;
            }
            if (!keys.TryGetValue(scalar, out var positions)) keys[scalar] = positions = [];
            positions.Add(row);
        }
        return (keys, unknown);
    }

    private static string RowNumbers<T>(IReadOnlyList<T> rows, Func<T, int> number) => rows.Count switch
    {
        0 => "", 1 => $"#{number(rows[0])}", _ => $"{rows.Count} rows"
    };

    private static string StatusLabel(Status difference) => difference == Status.SameCaptured ? "Same captured" : difference.ToString();
}
