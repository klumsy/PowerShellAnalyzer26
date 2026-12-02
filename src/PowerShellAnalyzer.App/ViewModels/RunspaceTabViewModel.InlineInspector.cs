namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private readonly HashSet<string> _expandedInlinePropertyPaths = new(StringComparer.Ordinal);
    private IReadOnlyList<object>? _inlineSheetItems;
    private string? _inlineSelectionPath;

    public object? InspectorSheetSelection => (object?)FindInlineSheetRow(_inlineSelectionPath) ?? SelectedInspectorEntry;
    internal string? InlineSelectionPath => _inlineSelectionPath;

    internal InspectorInlineRowViewModel? FindInlineSheetRow(string? path) => path is null ? null :
        _inlineSheetItems?.OfType<InspectorInlineRowViewModel>().FirstOrDefault(row => row.Node.CapturedPath == path);

    internal void ClearInlineInspectorState()
    {
        _expandedInlinePropertyPaths.Clear();
        SetInlineSelectionPath(null);
    }

    internal void SetInlineSelectionPath(string? path)
    {
        if (path == _inlineSelectionPath) return;
        _inlineSelectionPath = path;
        NotifyInlineSheetSelection();
    }

    internal void NotifyInlineSheetSelection() => OnPropertyChanged(nameof(InspectorSheetSelection));

    internal bool SetInlineInspectorExpanded(object item, bool expanded)
    {
        if (!InspectorSheetItems.Any(candidate => ReferenceEquals(item, candidate))) return false;
        var path = item switch
        {
            PropertyEntryViewModel { CanExpandInline: true } root => root.CapturedPath,
            InspectorInlineRowViewModel { CanExpand: true } child => child.Node.CapturedPath,
            _ => null
        };
        if (path is null || !(expanded ? _expandedInlinePropertyPaths.Add(path) : _expandedInlinePropertyPaths.Remove(path))) return false;
        RefreshInlineInspectorSheet();
        return true;
    }

    internal void RefreshInlineInspectorSheet()
    {
        var previous = InspectorSheetItems;
        ProjectInlineInspectorSheet();
        NotifyInspectorSheetReplacement(previous);
    }

    private void ProjectInlineInspectorSheet()
    {
        var roots = PropertyTree.SelectMany(static root => root.Children).Where(node => node is { CapturedPath: not null, Children.Count: > 0 })
            .ToLookup(node => node.CapturedPath!, StringComparer.Ordinal);
        var original = _categorizedSheetItems ?? InspectorEntries;
        List<object>? rows = null;
        for (var index = 0; index < original.Count; index++)
        {
            var item = original[index];
            rows?.Add(item);
            if (item is not PropertyEntryViewModel entry) continue;
            var branch = roots[entry.CapturedPath].FirstOrDefault();
            entry.SetInlineExpansion(branch is not null, branch is not null && _expandedInlinePropertyPaths.Contains(entry.CapturedPath));
            if (!entry.IsExpandedInline || branch is null) continue;

            // Keep the existing root/category projection when every branch is closed.
            rows ??= [.. original.Take(index + 1)];
            AppendChildren(branch, depth: 1, rows);
        }
        _inlineSheetItems = rows;

        void AppendChildren(PropertyNodeViewModel branch, int depth, List<object> destination)
        {
            foreach (var child in branch.Children)
            {
                var isExpanded = child.CapturedPath is { } path && child.Children.Count > 0 && _expandedInlinePropertyPaths.Contains(path);
                destination.Add(new InspectorInlineRowViewModel(child, branch.CapturedPath!, depth, isExpanded));
                if (isExpanded) AppendChildren(child, depth + 1, destination);
            }
        }
    }
}

public sealed class InspectorInlineRowViewModel(PropertyNodeViewModel node, string parentPath, int depth, bool expanded) : ViewModelBase
{
    public PropertyNodeViewModel Node { get; } = node;
    internal string ParentPath { get; } = parentPath;
    public double IndentWidth { get; } = Math.Min(depth, 4) * 10;
    public bool CanExpand => Node.CapturedPath is not null && Node.Children.Count > 0;
    public bool IsExpanded { get; } = expanded;
    public string ExpansionLabel => $"{(IsExpanded ? "Collapse" : "Expand")} {Node.Name}";
}
