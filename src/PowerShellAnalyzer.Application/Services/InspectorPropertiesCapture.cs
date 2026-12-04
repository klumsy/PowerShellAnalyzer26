using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public sealed record InspectorPropertiesCapture(ResultSnapshot Snapshot, IReadOnlyDictionary<ResultSnapshotNode, string> Paths)
{
    public static InspectorPropertiesCapture? FromInspection(ObjectInspectionSnapshot inspection, CancellationToken token)
    {
        if (inspection.Tree is not [var root]) return null;

        var paths = new Dictionary<ResultSnapshotNode, string>(ReferenceEqualityComparer.Instance);
        var remainingText = ResultSnapshot.MaxTotalText;
        var remainingNodes = ResultSnapshot.MaxNodes;
        var omissions = inspection.IsPreview || inspection.HasDeferredReads;
        var captured = ReadNode(root, 0);
        var ambiguous = paths.Values.GroupBy(path => path, StringComparer.Ordinal)
            .Where(group => group.Skip(1).Any()).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var node in paths.Where(pair => ambiguous.Contains(pair.Value)).Select(pair => pair.Key).ToArray())
            paths.Remove(node);
        return new(new(DateTimeOffset.UtcNow, 1, [captured], omissions || ambiguous.Count > 0), paths.AsReadOnly());

        ResultSnapshotNode ReadNode(ObjectInspectionNode node, int depth)
        {
            token.ThrowIfCancellationRequested();
            remainingNodes--;
            var kind = KindOf(node.ComparisonKind, node.TypeName, node.Children.Count > 0);
            var name = Limit(node.Name);
            var type = Limit(node.TypeName);
            var text = Limit(node.DisplayValue);
            var path = RetainPath(node.CapturedPath);
            var children = new List<ResultSnapshotNode>();
            omissions |= node.CollectionContinuation is not null ||
                kind is ResultSnapshotKind.Opaque or ResultSnapshotKind.Deferred ||
                (node.ComparisonKind is InspectionComparisonKind.PropertyBag or InspectionComparisonKind.Array or InspectionComparisonKind.Dictionary)
                    && !node.ComparisonChildrenComplete;

            foreach (var child in node.Children)
            {
                if (!CanAdd(depth)) break;
                children.Add(ReadNode(child, depth + 1));
            }

            if (depth == 0)
            {
                // The sheet may contain more top-level properties than the captured Details tree.
                var represented = node.Children.Select(child => child.CapturedPath).OfType<string>().ToHashSet(StringComparer.Ordinal);
                foreach (var entry in inspection.SummaryEntries)
                {
                    token.ThrowIfCancellationRequested();
                    var propertyPath = CapturedPropertyPath.Property(CapturedPropertyPath.Root, entry.Name);
                    if (!represented.Add(propertyPath)) continue;
                    if (!CanAdd(depth)) break;
                    remainingNodes--;
                    var entryType = entry.ValueType?.Name ?? (entry.IsError ? string.Empty : "null");
                    var entryKind = entry.IsDeferred ? ResultSnapshotKind.Deferred : KindOf(entry.ComparisonKind, entryType, false);
                    omissions |= entryKind is not (ResultSnapshotKind.Scalar or ResultSnapshotKind.Null);
                    var property = new ResultSnapshotNode(Limit(entry.Name), Limit(entryType), Limit(entry.Value), entryKind, []);
                    if (RetainPath(propertyPath) is { } retained) paths.Add(property, retained);
                    children.Add(property);
                }
            }

            var result = new ResultSnapshotNode(name, type, text, kind, children.AsReadOnly());
            if (path is not null) paths.Add(result, path);
            return result;
        }

        bool CanAdd(int parentDepth)
        {
            if (remainingNodes > 0 && remainingText > 0 && parentDepth < ResultSnapshot.MaxDepth) return true;
            omissions = true;
            return false;
        }

        string Limit(string text)
        {
            var length = Math.Min(text.Length, Math.Min(remainingText, ResultSnapshot.MaxTextLength));
            remainingText -= length;
            if (length == text.Length) return text;
            omissions = true;
            return length > 0 ? text[..(length - 1)] + "\u2026" : string.Empty;
        }

        string? RetainPath(string? path)
        {
            if (path is null) return null;
            if (path.Length > ResultSnapshot.MaxTextLength || path.Length > remainingText)
            {
                omissions = true;
                return null;
            }
            remainingText -= path.Length;
            return path;
        }
    }

    private static ResultSnapshotKind KindOf(InspectionComparisonKind kind, string type, bool hasChildren) => kind switch
    {
        InspectionComparisonKind.Scalar => type == "null" ? ResultSnapshotKind.Null : ResultSnapshotKind.Scalar,
        InspectionComparisonKind.PropertyBag => ResultSnapshotKind.Record,
        InspectionComparisonKind.Array => ResultSnapshotKind.Sequence,
        InspectionComparisonKind.Dictionary => ResultSnapshotKind.Dictionary,
        InspectionComparisonKind.Unavailable => ResultSnapshotKind.Deferred,
        _ => hasChildren ? ResultSnapshotKind.Record : ResultSnapshotKind.Opaque
    };
}
