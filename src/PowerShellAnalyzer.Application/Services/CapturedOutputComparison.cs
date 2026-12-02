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
        public string State => StatusLabel(Difference);
        public string BeforeText => Before?.Text ?? (Difference == Status.Added ? "(not present)" : "(not captured)");
        public string AfterText => After?.Text ?? (Difference == Status.Removed ? "(not present)" : "(not captured)");
        public string BeforeType => Before?.TypeLabel ?? "";
        public string AfterType => After?.TypeLabel ?? "";
    }

    public sealed record ComparedOutputRow(string Identity, Status Difference, string BeforeRow, string AfterRow, string Detail,
        IReadOnlyList<ComparedOutputField> Fields)
    {
        public string State => StatusLabel(Difference);
        public bool IsAdded => Difference == Status.Added;
        public bool IsRemoved => Difference == Status.Removed;
        public bool IsChanged => Difference == Status.Changed;
        public bool IsUnavailable => Difference == Status.Unavailable;
    }

    public static IReadOnlyList<string> MatchKeys(Side baseline, Side current) =>
        Keys(current).Intersect(Keys(baseline), Names).Order(Names).ToArray();

    public static IReadOnlyList<ComparedOutputRow> Compare(Side baseline, Side current, string? matchKey, CancellationToken token) =>
        string.IsNullOrEmpty(matchKey) ? ComparePositions(baseline, current, token) : CompareKeys(baseline, current, matchKey, token);

    private static IReadOnlyList<ComparedOutputRow> ComparePositions(Side baseline, Side current, CancellationToken token)
    {
        var left = baseline.Capture.Objects.ToDictionary(row => row.Number);
        var right = current.Capture.Objects.ToDictionary(row => row.Number);
        return left.Keys.Union(right.Keys).Order().Select(number =>
        {
            token.ThrowIfCancellationRequested();
            return CompareRow($"#{number}", left.GetValueOrDefault(number), right.GetValueOrDefault(number),
                baseline.HasAllRows, current.HasAllRows, token);
        }).ToArray();
    }

    private static IReadOnlyList<ComparedOutputRow> CompareKeys(Side baseline, Side current, string name, CancellationToken token)
    {
        var left = Index(baseline, name, token);
        var right = Index(current, name, token);
        var result = new List<ComparedOutputRow>();
        foreach (var key in right.Keys.Keys.Union(left.Keys.Keys))
        {
            token.ThrowIfCancellationRequested();
            var before = left.Keys.GetValueOrDefault(key) ?? [];
            var after = right.Keys.GetValueOrDefault(key) ?? [];
            var label = $"{key.Text}  [{key.TypeLabel}]";
            if (before.Count > 1 || after.Count > 1)
            {
                result.Add(new(label, Status.Unavailable, RowNumbers(before), RowNumbers(after),
                    "Duplicate typed key in the captured rows; no pairing was guessed.", []));
                continue;
            }
            result.Add(CompareRow(label, before.FirstOrDefault(), after.FirstOrDefault(),
                baseline.HasAllRows && left.Unknown.Count == 0, current.HasAllRows && right.Unknown.Count == 0, token));
        }

        foreach (var row in right.Unknown)
            result.Add(new($"#{row.Number}", Status.Unavailable, "", $"#{row.Number}", $"Current row has no comparable {name} key.", []));
        foreach (var row in left.Unknown)
            result.Add(new($"#{row.Number}", Status.Unavailable, $"#{row.Number}", "", $"Baseline row has no comparable {name} key.", []));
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

    private static (Dictionary<CapturedOutputScalar, List<CapturedPipelineObject>> Keys, List<CapturedPipelineObject> Unknown)
        Index(Side side, string name, CancellationToken token)
    {
        var keys = new Dictionary<CapturedOutputScalar, List<CapturedPipelineObject>>();
        var unknown = new List<CapturedPipelineObject>();
        foreach (var row in side.Capture.Objects)
        {
            token.ThrowIfCancellationRequested();
            var candidates = row.ComparableShape?.Fields.Where(field => Names.Equals(field.Name, name)).Take(2).ToArray();
            if (candidates is not [ { Scalar: { TypeName: not "null" } scalar } ])
            {
                unknown.Add(row);
                continue;
            }
            if (!keys.TryGetValue(scalar, out var positions)) keys[scalar] = positions = [];
            positions.Add(row);
        }
        return (keys, unknown);
    }

    private static string RowNumbers(IReadOnlyList<CapturedPipelineObject> rows) => rows.Count switch
    {
        0 => "", 1 => $"#{rows[0].Number}", _ => $"{rows.Count} rows"
    };

    private static string StatusLabel(Status difference) => difference == Status.SameCaptured ? "Same captured" : difference.ToString();
}
