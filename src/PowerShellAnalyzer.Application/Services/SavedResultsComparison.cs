using System.Collections.Immutable;
using System.Text.Json;
using PowerShellAnalyzer.Application.Models;
using static PowerShellAnalyzer.Application.Services.CapturedOutputComparison;

namespace PowerShellAnalyzer.Application.Services;

public static class SavedResultsComparison
{
    private const int PathLimit = 512;
    private static readonly StringComparer RecordNames = StringComparer.OrdinalIgnoreCase;

    public static IReadOnlyList<string> MatchKeys(ResultSnapshot baseline, ResultSnapshot current)
    {
        var left = Keys(baseline);
        var right = Keys(current);
        var keys = baseline.Roots.Count == 0 ? right : current.Roots.Count == 0 ? left : right.Intersect(left, RecordNames);
        return keys.Distinct(RecordNames).Order(RecordNames).ToArray();
    }

    public static IReadOnlyList<ComparedOutputRow> Compare(ResultSnapshot baseline, ResultSnapshot current, string? key,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var before = Rows(baseline);
        var after = Rows(current);
        return PairRows(before, after, !baseline.OutputIncomplete && before.Length == baseline.OutputCount,
            !current.OutputIncomplete && after.Length == current.OutputCount, key,
            row => row.Number, ReadKey, CompareRow, token);
    }

    private static SnapshotRow[] Rows(ResultSnapshot snapshot) =>
        snapshot.Roots.Select((root, index) => new SnapshotRow(index + 1, root, snapshot.HasOmissions)).ToArray();

    private static IEnumerable<string> Keys(ResultSnapshot snapshot) => snapshot.Roots
        .Where(node => node.Kind == ResultSnapshotKind.Record)
        .SelectMany(row => row.Children)
        .Where(field => field.Kind == ResultSnapshotKind.Scalar && !string.IsNullOrWhiteSpace(field.Name) &&
            HasIdentity(field.Name, snapshot.HasOmissions) &&
            IsComparable(field, snapshot.HasOmissions))
        .Select(field => field.Name);

    private static CapturedOutputScalar? ReadKey(SnapshotRow row, string name)
    {
        if (row.Node.Kind != ResultSnapshotKind.Record ||
            row.Node.Children.Where(field => RecordNames.Equals(field.Name, name)).Take(2).ToArray() is not
                [{ Kind: ResultSnapshotKind.Scalar } field] ||
            !HasIdentity(field.Name, row.Partial) || !IsComparable(field, row.Partial)) return null;
        return Value(field);
    }

    private static ComparedOutputRow CompareRow(string identity, SnapshotRow? before, SnapshotRow? after,
        bool knowsBefore, bool knowsAfter, CancellationToken token)
    {
        var fields = new List<ComparedOutputField>();
        var oldRow = before is null ? "" : $"#{before.Number}";
        var newRow = after is null ? "" : $"#{after.Number}";
        if (before is null && !knowsBefore || after is null && !knowsAfter)
            return new(identity, Status.Unavailable, oldRow, newRow,
                "The other capture is incomplete or has unavailable keys; absence is not proven.", []);

        CompareNode("$", before?.Node, after?.Node, before?.Partial == true, after?.Partial == true,
            knowsBefore: true, knowsAfter: true, [], [], fields, token);
        var changes = fields.Count(field => field.Difference is Status.Added or Status.Removed or Status.Changed);
        var partial = fields.Any(field => field.Difference == Status.Unavailable);
        var state = before is null ? Status.Added : after is null ? Status.Removed :
            changes > 0 ? Status.Changed : partial ? Status.Unavailable : Status.SameCaptured;
        var detail = state switch
        {
            Status.Added => "Only in current snapshot",
            Status.Removed => "Only in baseline snapshot",
            Status.Changed => $"{changes} captured path{(changes == 1 ? "" : "s")} changed" +
                (partial ? "; coverage is partial" : ""),
            Status.Unavailable => "No observed changes; coverage is partial.",
            _ => "No differences in captured fields."
        };
        return new(identity, state, oldRow, newRow, detail, fields.ToArray());
    }

    private static void CompareNode(string path, ResultSnapshotNode? before, ResultSnapshotNode? after,
        bool partialBefore, bool partialAfter, bool knowsBefore, bool knowsAfter,
        ImmutableArray<int> beforePath, ImmutableArray<int> afterPath,
        List<ComparedOutputField> fields, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var first = before is not null && IsComparable(before, partialBefore) ? Value(before) : null;
        var last = after is not null && IsComparable(after, partialAfter) ? Value(after) : null;
        if (before is not null && first is null || after is not null && last is null)
        {
            AddField(Status.Unavailable);
            return;
        }
        if (before is null || after is null)
        {
            var addition = before is null;
            var state = addition ? (knowsBefore ? Status.Added : Status.Unavailable) :
                (knowsAfter ? Status.Removed : Status.Unavailable);
            AddField(state);
            if (state != Status.Unavailable && (before ?? after) is { Children.Count: > 0 } addedOrRemoved)
                CompareChildren(path, addedOrRemoved.Kind, before, after, partialBefore, partialAfter, beforePath, afterPath, fields, token);
            return;
        }

        if (before.Kind == after.Kind && IsBranch(before))
        {
            if (before.TypeName != after.TypeName)
                AddField(Status.Changed);
            else if (before.Children.Count == 0 && after.Children.Count == 0)
            {
                AddField(KnowsChildren(before, partialBefore) && KnowsChildren(after, partialAfter)
                    ? Status.SameCaptured : Status.Unavailable);
                return;
            }
            CompareChildren(path, before.Kind, before, after, partialBefore, partialAfter, beforePath, afterPath, fields, token);
            return;
        }
        AddField(before.Kind == after.Kind && first == last ? Status.SameCaptured : Status.Changed);

        void AddField(Status state) => fields.Add(new(path, state, first, last)
        {
            BeforeIndexes = before is null ? default : beforePath,
            AfterIndexes = after is null ? default : afterPath
        });
    }

    private static void CompareChildren(string parent, ResultSnapshotKind kind, ResultSnapshotNode? before, ResultSnapshotNode? after,
        bool partialBefore, bool partialAfter, ImmutableArray<int> beforePath, ImmutableArray<int> afterPath,
        List<ComparedOutputField> fields, CancellationToken token)
    {
        var left = Index(kind, before, partialBefore, token);
        var right = Index(kind, after, partialAfter, token);
        var knowsBefore = KnowsChildren(before, partialBefore) && !left.Unknown;
        var knowsAfter = KnowsChildren(after, partialAfter) && !right.Unknown;
        var firstField = fields.Count;
        if (left.Unknown || right.Unknown)
            fields.Add(new(parent + " [unmatched child]", Status.Unavailable, null, null));
        foreach (var key in left.Children.Keys.Union(right.Children.Keys))
        {
            token.ThrowIfCancellationRequested();
            var matchesBefore = left.Children.GetValueOrDefault(key);
            var matchesAfter = right.Children.GetValueOrDefault(key);
            var old = matchesBefore?.FirstOrDefault();
            var next = matchesAfter?.FirstOrDefault();
            var path = PathFor(parent, kind, key, (next ?? old)!.Node);
            if (path is null || matchesBefore?.Count > 1 || matchesAfter?.Count > 1)
            {
                fields.Add(new(path ?? parent + " [path limit]", Status.Unavailable, null, null));
                continue;
            }
            CompareNode(path, old?.Node, next?.Node, partialBefore, partialAfter,
                knowsBefore, knowsAfter,
                old is null ? beforePath : beforePath.Add(old.Index), next is null ? afterPath : afterPath.Add(next.Index), fields, token);
        }
        if (before is not null && after is not null && (!knowsBefore || !knowsAfter) &&
            fields.FindIndex(firstField, field => field.Difference == Status.Unavailable) < 0)
            fields.Add(new(parent + " [partial children]", Status.Unavailable, Value(before), Value(after))
            {
                BeforeIndexes = beforePath,
                AfterIndexes = afterPath
            });
    }

    private static (Dictionary<ChildKey, List<ChildSlot>> Children, bool Unknown) Index(
        ResultSnapshotKind kind, ResultSnapshotNode? branch, bool partial, CancellationToken token)
    {
        var children = new Dictionary<ChildKey, List<ChildSlot>>();
        var unknown = false;
        if (branch is null) return (children, false);
        for (var index = 0; index < branch.Children.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var child = branch.Children[index];
            ChildKey? key = kind switch
            {
                ResultSnapshotKind.Sequence => new("", null, index),
                ResultSnapshotKind.Record when HasIdentity(child.Name, partial) => new(child.Name.ToUpperInvariant(), null, 0),
                ResultSnapshotKind.Dictionary when HasMapKey(child, partial) => new(child.Name, child.KeyTypeName, 0),
                _ => null
            };
            if (key is null)
            {
                unknown = true;
                continue;
            }
            if (!children.TryGetValue(key.Value, out var matches)) children[key.Value] = matches = [];
            matches.Add(new(child, index));
        }
        return (children, unknown);
    }

    private static string? PathFor(string parent, ResultSnapshotKind kind, ChildKey key, ResultSnapshotNode child)
    {
        if (parent.Length + child.Name.Length + (key.Type?.Length ?? 0) >= PathLimit)
            return null;
        if (kind == ResultSnapshotKind.Sequence) return $"{parent}[{key.Index}]";
        if (kind == ResultSnapshotKind.Record && child.Name.Length > 0 &&
            (char.IsAsciiLetter(child.Name[0]) || child.Name[0] == '_') &&
            child.Name.All(character => char.IsAsciiLetterOrDigit(character) || character == '_'))
            return $"{parent}.{child.Name}";
        var type = key.Type is not (null or "String") ? ": " + JsonSerializer.Serialize(key.Type) : "";
        var path = $"{parent}[{JsonSerializer.Serialize(child.Name)}{type}]";
        return path.Length <= PathLimit ? path : null;
    }

    private static bool HasMapKey(ResultSnapshotNode node, bool partial) =>
        HasIdentity(node.Name, partial) && node.KeyTypeName is { } type && HasIdentity(type, partial) &&
        (!partial || type is not ("SecureString" or "PSCredential") &&
            !node.Name.StartsWith("<key ", StringComparison.Ordinal));

    private static bool IsComparable(ResultSnapshotNode node, bool partial) =>
        node.Kind == ResultSnapshotKind.Null ||
        HasIdentity(node.TypeName, partial) && (IsBranch(node) ||
            node.Kind == ResultSnapshotKind.Scalar && (!partial || !MayBeClipped(node.Text)));

    private static bool HasIdentity(string text, bool partial) => !partial || !MayBeClipped(text);
    private static bool MayBeClipped(string text) => text.Length == 0 || text[^1] == '\u2026';
    private static bool KnowsChildren(ResultSnapshotNode? node, bool partial) =>
        node is null || (node.ChildrenComplete ?? !partial);

    private static bool IsBranch(ResultSnapshotNode node) =>
        node.Kind is ResultSnapshotKind.Record or ResultSnapshotKind.Dictionary or ResultSnapshotKind.Sequence;

    private static CapturedOutputScalar Value(ResultSnapshotNode node) =>
        node.Kind == ResultSnapshotKind.Null ? new("null", "<null>") : new(node.TypeName, node.Text);

    private sealed record SnapshotRow(int Number, ResultSnapshotNode Node, bool Partial);
    private sealed record ChildSlot(ResultSnapshotNode Node, int Index);
    private readonly record struct ChildKey(string Name, string? Type, int Index);
}
