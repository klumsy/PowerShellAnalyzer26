using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed class InspectorDrillPages
{
    private readonly string _memberPath;
    private readonly Dictionary<string, Branch> _branches = new(StringComparer.Ordinal);

    private InspectorDrillPages(string memberPath) => _memberPath = memberPath;

    internal static InspectorDrillPages? Capture(ObjectInspectionSnapshot? snapshot, string memberPath)
    {
        if (snapshot is not { IsPreview: false }) return null;

        var plan = new InspectorDrillPages(memberPath);
        var nodes = snapshot.Tree;
        while (nodes.FirstOrDefault(node => plan.IsAncestor(node.CapturedPath)) is { } ancestor)
        {
            if (ancestor is { CapturedPath: { } path, HasCapturedCollectionItems: true } &&
                (ancestor.CapturedValue ?? ancestor.CollectionDrillValue)?.Value is { } collection)
            {
                plan._branches.Add(path, new(collection, ancestor.Children.Count));
            }
            nodes = ancestor.Children;
        }
        return plan._branches.Count == 0 ? null : plan;
    }

    internal ObjectInspectionSnapshot Restore(ObjectInspectionSnapshot snapshot, CancellationToken token)
    {
        if (snapshot.IsPreview) return snapshot;
        var tree = RestoreAncestors(snapshot.Tree);
        return ReferenceEquals(tree, snapshot.Tree) ? snapshot : snapshot with { Tree = tree };

        IReadOnlyList<ObjectInspectionNode> RestoreAncestors(IReadOnlyList<ObjectInspectionNode> nodes)
        {
            for (var i = 0; i < nodes.Count; i++)
            {
                var current = nodes[i];
                if (current.CapturedPath is not { } path || !IsAncestor(path)) continue;
                token.ThrowIfCancellationRequested();
                if (_branches.TryGetValue(path, out var branch))
                {
                    if ((current.CapturedValue ?? current.CollectionDrillValue)?.Value is not { } collection ||
                        !RunspaceTabViewModel.IsSameInspectorObject(collection, branch.Collection))
                        return nodes;
                    current = RestoreBranch(current, branch.Count, token);
                }

                var children = RestoreAncestors(current.Children);
                if (!ReferenceEquals(children, current.Children)) current = current with { Children = children };
                if (ReferenceEquals(nodes[i], current)) return nodes;
                var updated = nodes.ToArray();
                updated[i] = current;
                return updated;
            }
            return nodes;
        }
    }

    private bool IsAncestor(string? path) => path is not null && path.Length < _memberPath.Length &&
        _memberPath.StartsWith(path, StringComparison.Ordinal) && _memberPath[path.Length] is '[' or '.';

    private static ObjectInspectionNode RestoreBranch(ObjectInspectionNode branch, int previouslyLoaded, CancellationToken token)
    {
        var continuation = branch.CollectionContinuation;
        if (continuation is null || branch.Children.Count >= previouslyLoaded) return branch;

        // Replay only the visited prefix from the new capture; never reuse stale row values or old cursors.
        var appended = new List<ObjectInspectionNode>();
        string? notice = null;
        while (continuation is not null && branch.Children.Count + appended.Count < previouslyLoaded)
        {
            token.ThrowIfCancellationRequested();
            var page = continuation.ReadNext();
            token.ThrowIfCancellationRequested();
            appended.AddRange(page.Items);
            notice = page.Notice;
            continuation = page.Continuation;
            if (notice is not null || page.Items.Count == 0) break;
        }
        return branch.AppendCapturedCollectionPage(new(appended, continuation, notice));
    }

    private sealed record Branch(object Collection, int Count);
}
