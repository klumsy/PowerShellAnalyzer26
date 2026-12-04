namespace PowerShellAnalyzer.Application.Models;

public static partial class CapturedPropertyComparison
{
    private const int NestedLimit = 1500;
    private const int DepthLimit = 12;
    private const int PathLimit = 512;
    private const int DisplayLimit = 1024;

    internal sealed record Branch(InspectionComparisonKind Kind, string? Type, bool Complete, IReadOnlyList<Child> Children);
    internal sealed record Child(string Key, string Path, Property Value);

    private static bool IsBranch(InspectionComparisonKind kind) =>
        kind is InspectionComparisonKind.PropertyBag or InspectionComparisonKind.Array or InspectionComparisonKind.Dictionary;

    private static Branch CaptureBranch(ObjectInspectionNode node, ref int remaining, CancellationToken token, int depth = 0)
    {
        var children = new List<Child>();
        var complete = node.ComparisonChildrenComplete && node.CollectionContinuation is null;
        if (node.CapturedPath is not { } parent || depth >= DepthLimit)
            return new(node.ComparisonKind, node.ComparisonType, false, []);

        foreach (var child in node.Children)
        {
            token.ThrowIfCancellationRequested();
            if (remaining <= 0)
            {
                complete = false;
                break;
            }
            if (child.CapturedPath is not { Length: <= PathLimit } path || path.Length <= parent.Length ||
                !path.StartsWith(parent, StringComparison.Ordinal) || !IsStableChild(node.ComparisonKind, path.AsSpan(parent.Length)))
            {
                complete = false;
                continue;
            }
            remaining--;
            var key = node.ComparisonKind == InspectionComparisonKind.PropertyBag ? child.Name : path[parent.Length..];
            var isBranch = IsBranch(child.ComparisonKind);
            var value = child.ComparisonKind == InspectionComparisonKind.Scalar
                ? CaptureScalar(child.Name, child.DisplayValue, child.ComparisonType, child.ComparisonType == "null")
                : new Property(child.Name, Bound(child.DisplayValue), child.ComparisonType, false, !isBranch)
                {
                    Branch = isBranch ? CaptureBranch(child, ref remaining, token, depth + 1) : null
                };
            children.Add(new(key, path, value));
        }
        return new(node.ComparisonKind, node.ComparisonType, complete, children.AsReadOnly());
    }

    private static bool IsStableChild(InspectionComparisonKind kind, ReadOnlySpan<char> suffix) => kind switch
    {
        InspectionComparisonKind.PropertyBag => suffix[0] == '.',
        InspectionComparisonKind.Dictionary => suffix.StartsWith("['", StringComparison.Ordinal) && suffix.EndsWith("']", StringComparison.Ordinal),
        InspectionComparisonKind.Array => suffix.Length > 2 && suffix[0] == '[' && suffix[^1] == ']' &&
            suffix[1..^1].IndexOfAnyExceptInRange('0', '9') < 0,
        _ => false
    };

    private static void CompareProperty(string name, string path, Property? before, Property? after, bool knowsBefore, bool knowsAfter,
        List<Row> rows, CancellationToken token, bool nested = false)
    {
        if (before is { IsUnavailable: false, Branch: { } oldBranch } && after is { IsUnavailable: false, Branch: { } newBranch } &&
            oldBranch.Kind == newBranch.Kind && oldBranch.Type == newBranch.Type)
        {
            var start = rows.Count;
            CompareChildren(oldBranch, newBranch, rows, token);
            if (!oldBranch.Complete || !newBranch.Complete)
                rows.Insert(start, Describe(Difference.Unavailable, "Some children were not captured or could not be matched."));
            else if (rows.Count == start)
                rows.Add(Describe(Difference.SameDisplay));
            return;
        }

        var difference = (before, after) switch
        {
            (null, _) => knowsBefore ? Difference.Added : Difference.Unavailable,
            (_, null) => knowsAfter ? Difference.Removed : Difference.Unavailable,
            ({ IsUnavailable: true }, _) or (_, { IsUnavailable: true }) => Difference.Unavailable,
            ({ Branch: { } }, { Branch: { } }) => Difference.Changed,
            ({ Branch: not null }, _) or (_, { Branch: not null }) when before.TypeName == after.TypeName => Difference.Unavailable,
            _ => (before.Scalar?.Text ?? before.Display) == (after.Scalar?.Text ?? after.Display) &&
                 before.TypeName == after.TypeName && before.IsNull == after.IsNull
                ? Difference.SameDisplay : Difference.Changed
        };
        rows.Add(Describe(difference));

        Row Describe(Difference kind, string? coverage = null) =>
            new(name, kind, Show(before, knowsBefore), Show(after, knowsAfter), before?.TypeName, after?.TypeName)
            {
                Path = path,
                BaselineScalar = before?.Scalar,
                CurrentScalar = after?.Scalar,
                BaselineAbsent = before is null && knowsBefore,
                CurrentAbsent = after is null && knowsAfter,
                IsNested = nested,
                CoverageNotice = coverage
            };

        static string Show(Property? value, bool known) => value?.Display ?? (known ? "(not present)" : "(not captured)");
    }

    private static void CompareChildren(Branch baseline, Branch current, List<Row> rows, CancellationToken token)
    {
        var comparer = baseline.Kind == InspectionComparisonKind.PropertyBag ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var before = baseline.Children.ToLookup(child => child.Key, comparer);
        var after = current.Children.ToLookup(child => child.Key, comparer);
        var keys = before.Select(group => group.Key).Union(after.Select(group => group.Key), comparer);
        if (baseline.Kind != InspectionComparisonKind.Array) keys = keys.OrderBy(key => key, comparer);
        foreach (var key in keys)
        {
            token.ThrowIfCancellationRequested();
            var left = before[key].Take(2).ToArray();
            var right = after[key].Take(2).ToArray();
            var path = right.FirstOrDefault()?.Path ?? left[0].Path;
            if (left.Length > 1 || right.Length > 1)
            {
                rows.Add(new(path, Difference.Unavailable, "(ambiguous)", "(ambiguous)", null, null)
                {
                    IsNested = true, CoverageNotice = "More than one captured entry has this name."
                });
                continue;
            }
            CompareProperty(path, path, left.FirstOrDefault()?.Value, right.FirstOrDefault()?.Value,
                baseline.Complete, current.Complete, rows, token, nested: true);
        }
    }

    private static Property CaptureScalar(string name, string text, string? type, bool isNull)
    {
        var complete = text.Length <= ResultSnapshot.MaxTextLength;
        return new(name, Bound(text), type, isNull, !complete)
        {
            Scalar = complete ? new(type ?? (isNull ? "null" : "Captured value"), text) : null
        };
    }

    private static string Bound(string text)
    {
        if (text.Length <= DisplayLimit) return text;
        var end = DisplayLimit - 3;
        if (char.IsHighSurrogate(text[end - 1])) end--;
        return string.Concat(text.AsSpan(0, end), "...");
    }
}
