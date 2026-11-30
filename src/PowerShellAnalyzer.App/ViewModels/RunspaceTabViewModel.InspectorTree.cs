using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private InspectorTargetViewModel? _treeExpansionTarget;
    private readonly HashSet<string> _expandedPropertyPaths = new(StringComparer.Ordinal);
    private long _propertyTreeVersion;
    private IReadOnlyList<PropertyNodeViewModel> _propertyTree = [];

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
        }

        var version = ++_propertyTreeVersion;
        var searching = filter.Length > 0;
        PropertyTree = snapshot.Tree.Select(Project).OfType<PropertyNodeViewModel>().ToArray();

        PropertyNodeViewModel? Project(ObjectInspectionNode node)
        {
            var children = node.Children.Select(Project).OfType<PropertyNodeViewModel>().ToArray();
            if (children.Length == 0 && !MatchesInspectorFilter(filter, node.Name, node.TypeName, node.DisplayValue))
            {
                return null;
            }

            var path = node.CapturedPath;
            var canExpand = children.Length > 0;
            // Searching opens the matching paths without changing the user's unfiltered tree.
            var expand = canExpand && (searching || path is not null && _expandedPropertyPaths.Contains(path));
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
                });
        }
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
