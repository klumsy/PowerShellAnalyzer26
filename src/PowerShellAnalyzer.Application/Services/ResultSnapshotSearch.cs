using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public enum ResultSnapshotSearchField { All, Path, Value, Type }

public sealed record ResultSnapshotSearchHit(ResultSnapshotNode Node, int[] Indexes);

public static class ResultSnapshotSearch
{
    public static IReadOnlyList<ResultSnapshotSearchHit> Find(ResultSnapshot snapshot, string query,
        ResultSnapshotSearchField field, CancellationToken token, Func<ResultSnapshotNode, string?>? capturedPath = null)
    {
        query = query.Trim();
        if (query.Length == 0) return [];
        var hitList = new List<ResultSnapshotSearchHit>();
        var indexes = new List<int>();
        char[] path = new char[256];
        Visit(snapshot.Roots, null, 0);
        return hitList;

        void Visit(IReadOnlyList<ResultSnapshotNode> nodes, ResultSnapshotNode? parent, int prefixLength)
        {
            var dictionaryKeys = StringKeys(parent);
            for (var index = 0; index < nodes.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var node = nodes[index];
                var suffix = capturedPath is null ? Segment(parent, node, index, dictionaryKeys) : string.Empty;
                var length = prefixLength + suffix.Length;
                if (path.Length < length) Array.Resize(ref path, Math.Max(length, path.Length * 2));
                suffix.AsSpan().CopyTo(path.AsSpan(prefixLength));
                indexes.Add(index);
                if (((field is ResultSnapshotSearchField.All or ResultSnapshotSearchField.Path) &&
                        ((capturedPath is null ? path.AsSpan(0, length) : capturedPath(node).AsSpan())
                            .Contains(query, StringComparison.OrdinalIgnoreCase) || Matches(node.Name))) ||
                    ((field is ResultSnapshotSearchField.All or ResultSnapshotSearchField.Value) &&
                        node.Kind is (ResultSnapshotKind.Scalar or ResultSnapshotKind.Null) && Matches(node.Text)) ||
                    ((field is ResultSnapshotSearchField.All or ResultSnapshotSearchField.Type) &&
                        (Matches(node.TypeName) || node.KeyTypeName is { } keyType && Matches(keyType))))
                    hitList.Add(new(node, indexes.ToArray()));
                if (node.Children.Count > 0) Visit(node.Children, node, length);
                indexes.RemoveAt(indexes.Count - 1);
            }
        }

        bool Matches(string text) => text.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    public static string? GetPath(ResultSnapshot snapshot, IReadOnlyList<int> indexes)
    {
        if (indexes.Count == 0) return null;
        var nodes = snapshot.Roots;
        ResultSnapshotNode? parent = null;
        var path = new System.Text.StringBuilder();
        foreach (var index in indexes)
        {
            if (index < 0 || index >= nodes.Count) return null;
            var node = nodes[index];
            path.Append(Segment(parent, node, index, StringKeys(parent)));
            parent = node;
            nodes = node.Children;
        }
        return path.ToString();
    }

    private static HashSet<string>? StringKeys(ResultSnapshotNode? parent) => parent?.Kind == ResultSnapshotKind.Dictionary
        ? parent.Children.Where(child => child.KeyTypeName == nameof(String))
            .GroupBy(child => child.Name, StringComparer.Ordinal)
            .Where(group => group.Count() == 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal)
        : null;

    private static string Segment(ResultSnapshotNode? parent, ResultSnapshotNode node, int index, HashSet<string>? keys) =>
        parent?.Kind switch
        {
            null => CapturedPropertyPath.Index("Output", index),
            ResultSnapshotKind.Record => CapturedPropertyPath.Property(string.Empty, node.Name),
            ResultSnapshotKind.Dictionary => CapturedPropertyPath.DictionaryKey(string.Empty,
                node.KeyTypeName == nameof(String) && keys?.Contains(node.Name) == true ? node.Name : null, index),
            _ => CapturedPropertyPath.Index(string.Empty, index)
        };
}
