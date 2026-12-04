using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private InspectorTargetViewModel? _treeExpansionTarget;
    private readonly HashSet<string> _expandedPropertyPaths = new(StringComparer.Ordinal);
    private long _propertyTreeVersion;
    private IReadOnlyList<PropertyNodeViewModel> _propertyTree = [];
    internal PropertyNodeViewModel? InspectorCollectionPageRequest { get; set; }

    public IReadOnlyList<PropertyNodeViewModel> PropertyTree
    {
        get => _propertyTree;
        private set => SetProperty(ref _propertyTree, value);
    }

    public bool HasNoMatchingInspectorTreeNodes => CurrentInspectorSnapshot is not null &&
        !string.IsNullOrWhiteSpace(InspectorSearchText) && PropertyTree.Count == 0;

    public bool HasInspectorTreeSearchMatches => !string.IsNullOrWhiteSpace(InspectorSearchText) && PropertyTree.Count > 0;

    internal void ClearInspectorTree()
    {
        _propertyTreeVersion++;
        _treeExpansionTarget = null;
        _expandedPropertyPaths.Clear();
        ClearInlineInspectorState();
        PropertyTree = [];
    }

    internal void ProjectInspectorTree(string filter)
    {
        if (CurrentInspectorSnapshot is not { } snapshot)
        {
            ClearInspectorTree();
            return;
        }

        if (!ReferenceEquals(_treeExpansionTarget, InspectedTarget))
        {
            _treeExpansionTarget = InspectedTarget;
            _expandedPropertyPaths.Clear();
            ClearInlineInspectorState();
        }

        var version = ++_propertyTreeVersion;
        var searching = filter.Length > 0;
        var matchingCollections = searching ? CapturedInspectorEntries.Where(entry => entry.HasCapturedCollectionItems &&
                MatchesInspectorFilter(filter, entry.Name, entry.TypeName, entry.DisplayValue))
            .Select(entry => entry.CapturedPath).ToHashSet() : null;
        var editableRootCollections = snapshot is { IsPreview: false } && InspectedTarget is { DebuggerScope: null }
            ? snapshot.SummaryEntries.Where(entry => entry.CanEditCollection)
                .Select(entry => CapturedPropertyPath.Property(CapturedPropertyPath.Root, entry.Name)).ToHashSet(StringComparer.Ordinal) : null;
        PropertyTree = snapshot.Tree.Select(node => ProjectInspectorNode(node, filter, matchingCollections, version, keep: false, editableRootCollections))
            .OfType<PropertyNodeViewModel>().ToArray();
    }

    private PropertyNodeViewModel? ProjectInspectorNode(ObjectInspectionNode node, string filter,
        HashSet<string>? matchingCollections, long version, bool keep, HashSet<string>? editableRootCollections = null)
    {
        var searching = filter.Length != 0;
        // A matching sheet collection keeps its captured items in order. Tree-only matches
        // elsewhere still narrow to the matching paths.
        var keepChildren = keep || node.CapturedPath is { } collectionPath && matchingCollections?.Contains(collectionPath) == true;
        var children = node.Children.Select(child => ProjectInspectorNode(child, filter, matchingCollections, version, keepChildren, editableRootCollections))
            .OfType<PropertyNodeViewModel>().ToList();
        var matches = MatchesInspectorFilter(filter, node.Name, node.TypeName, node.DisplayValue);
        if (!keep && children.Count == 0 && !matches)
        {
            return null;
        }
        if (!searching && node.CollectionContinuation is { } continuation)
        {
            children.Add(PropertyNodeViewModel.CollectionPage(continuation));
        }

        var path = node.CapturedPath;
        var canExpand = children.Count > 0;
        // Searching opens the matching paths without changing the user's unfiltered tree.
        var expand = canExpand && (searching && !keep || path is not null && _expandedPropertyPaths.Contains(path));
        var preview = node.Children.Count > 0 ? node.TypeName : node.DisplayValue;
        return new(node.Name, node.TypeName, node.DisplayValue, path, children, preview, expand,
            searching || !canExpand || path is null ? null : expanded =>
            {
                if (version != _propertyTreeVersion)
                {
                    return;
                }
                if (expanded)
                {
                    _expandedPropertyPaths.Add(path);
                }
                else
                {
                    _expandedPropertyPaths.Remove(path);
                }
            })
            {
                CapturedValue = node.CapturedValue,
                CollectionDrillValue = node.CollectionDrillValue,
                HasCapturedChildren = node.Children.Any(child => child.CapturedPath is not null),
                HasCapturedCollectionItems = node.HasCapturedCollectionItems,
                CanEditNestedNote = node.CanEditNestedNote,
                CanEditNestedCollection = node.CanEditNestedCollection,
                TreeEditKind = editableRootCollections is null || path is null ? InspectorTreeEditKind.None :
                    node.CanEditNestedCollection || editableRootCollections.Contains(path) ? InspectorTreeEditKind.Items :
                    node.CanEditNestedNote ? InspectorTreeEditKind.Value : InspectorTreeEditKind.None,
                MatchesInspectorFilter = searching && matches && path is not null,
                HasInspectorFilterMatch = searching && (matches && path is not null || children.Any(child => child.HasInspectorFilterMatch))
            };
    }

    internal PropertyNodeViewModel? FindInspectorPageParent(PropertyNodeViewModel marker) => Find(PropertyTree, marker);

    internal PropertyNodeViewModel? FindInspectorTreeNode(string path) => FindByPath(PropertyTree, path);

    internal IReadOnlyList<PropertyNodeViewModel> FindInspectorTreeTrail(string capturedPath)
    {
        var trail = new List<PropertyNodeViewModel>();
        Visit(PropertyTree);
        return trail;

        bool Visit(IEnumerable<PropertyNodeViewModel> nodes)
        {
            foreach (var node in nodes)
            {
                trail.Add(node);
                if (node.CapturedPath == capturedPath || Visit(node.Children)) return true;
                trail.RemoveAt(trail.Count - 1);
            }
            return false;
        }
    }

    private static PropertyNodeViewModel? FindByPath(IEnumerable<PropertyNodeViewModel> nodes, string path)
    {
        foreach (var node in nodes)
        {
            if (node.CapturedPath == path) return node;
            if (FindByPath(node.Children, path) is { } child) return child;
        }
        return null;
    }

    private static PropertyNodeViewModel? Find(IEnumerable<PropertyNodeViewModel> nodes, PropertyNodeViewModel marker)
    {
        foreach (var node in nodes)
        {
            if (node.Children.Contains(marker))
            {
                return node;
            }
            if (Find(node.Children, marker) is { } nested)
            {
                return nested;
            }
        }
        return null;
    }

    internal bool AppendInspectorCollectionPage(ObjectInspectionSnapshot snapshot, PropertyNodeViewModel branch,
        PropertyNodeViewModel marker, IObjectInspectionCollectionContinuation continuation, ObjectInspectionCollectionPage page)
    {
        if (!ReferenceEquals(CurrentInspectorSnapshot, snapshot) || !ReferenceEquals(FindInspectorPageParent(marker), branch) ||
            !ReferenceEquals(marker.CollectionContinuation, continuation) || branch.CapturedPath is not { } path)
        {
            return false;
        }

        IReadOnlyList<ObjectInspectionNode> appended = [];
        var found = false;
        var updated = ReplaceBranch(snapshot.Tree);
        if (!found)
        {
            return false;
        }

        CurrentInspectorSnapshot = snapshot with { Tree = updated };
        var index = branch.Children.IndexOf(marker);
        foreach (var item in appended)
        {
            if (ProjectInspectorNode(item, string.Empty, null, _propertyTreeVersion, keep: true) is { } projected)
            {
                branch.Children.Insert(index++, projected);
            }
        }
        // Keep the same focusable row while another page is available.
        if (page.Continuation is { } next)
        {
            marker.AdvanceCollectionPage(next);
        }
        else
        {
            branch.Children.Remove(marker);
        }
        return true;

        IReadOnlyList<ObjectInspectionNode> ReplaceBranch(IReadOnlyList<ObjectInspectionNode> nodes)
        {
            ObjectInspectionNode[]? replacement = null;
            for (var i = 0; i < nodes.Count && !found; i++)
            {
                var node = nodes[i];
                if (node.CapturedPath == path && ReferenceEquals(node.CollectionContinuation, continuation))
                {
                    found = true;
                    replacement = nodes.ToArray();
                    replacement[i] = node.AppendCapturedCollectionPage(page);
                    appended = replacement[i].Children.Skip(node.Children.Count).ToArray();
                }
                else if (node.Children.Count > 0)
                {
                    var children = ReplaceBranch(node.Children);
                    if (found)
                    {
                        replacement = nodes.ToArray();
                        replacement[i] = node with { Children = children };
                    }
                }
            }
            return replacement ?? nodes;
        }
    }

    internal IReadOnlyList<PropertyNodeViewModel> FindInspectorCollectionPath(PropertyEntryViewModel entry)
    {
        if (entry.HasCapturedCollectionItems)
        {
            foreach (var root in PropertyTree)
            {
                if (root.Children.FirstOrDefault(node => node.CapturedPath == entry.CapturedPath && node.Children.Count > 0) is { } branch)
                {
                    return [root, branch];
                }
            }
        }
        return [];
    }

    internal IReadOnlyList<PropertyNodeViewModel> FindInspectorTreeMatchPath()
    {
        var filter = InspectorSearchText.Trim();
        var path = new List<PropertyNodeViewModel>();
        if (filter.Length > 0)
        {
            FindMatch(PropertyTree);
        }
        return path;

        bool FindMatch(IEnumerable<PropertyNodeViewModel> nodes)
        {
            foreach (var node in nodes)
            {
                path.Add(node);
                if (MatchesInspectorFilter(filter, node.Name, node.TypeName, node.DisplayValue) || FindMatch(node.Children))
                {
                    return true;
                }
                path.RemoveAt(path.Count - 1);
            }
            return false;
        }
    }

    internal static bool MatchesInspectorFilter(string filter, params string?[] values) =>
        filter.Length == 0 || values.Any(value => value?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true);
}
