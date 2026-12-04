using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private ContextMenu? _hierarchyPathMenu;
    private long _hierarchyPathRevealRequest;

    private void RefreshResultHierarchyPath()
    {
        _hierarchyPathRevealRequest++;
        CloseHierarchyPathMenu();
        var path = CaptureHierarchyPath();
        ResultHierarchyPathButton.IsVisible = path is not null;
        if (path is null) return;

        var names = path.Parts.Select(part => part.Label).ToArray();
        var caption = names.Length > 4
            ? string.Join(" \u203a ", names[0], "\u2026", names[^2], names[^1])
            : string.Join(" \u203a ", names);
        ResultHierarchyPathText.Text = caption;
        AutomationProperties.SetName(ResultHierarchyPathButton, $"Selected result path: {caption}");
        ToolTip.SetTip(ResultHierarchyPathButton, FullHierarchyPath(path));
    }

    private void OnResultHierarchyPathClick(object? sender, RoutedEventArgs e)
    {
        var grid = HierarchicalResultsTreeGrid;
        if (CaptureHierarchyPath() is not { } path || !IsCurrentResultActionGrid(grid, path.Runspace)) return;

        CloseHierarchyPathMenu();
        var menu = new ContextMenu { Placement = PlacementMode.BottomEdgeAlignedLeft };
        _hierarchyPathMenu = menu;
        foreach (var part in path.Parts.Take(path.Parts.Count - 1))
        {
            var ancestor = new MenuItem
            {
                Header = new TextBlock
                {
                    Text = part.Path.Count == 1 ? part.Label : $"{new string(' ', Math.Min(part.Path.Count - 1, 7) * 2)}\u203a {part.Label}",
                    MaxWidth = 320,
                    TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
                },
                StaysOpenOnClick = true,
            };
            AutomationProperties.SetName(ancestor, $"Go to {part.Label}");
            ToolTip.SetTip(ancestor, part.Label);
            ancestor.Click += (_, _) =>
            {
                if (!ReferenceEquals(_hierarchyPathMenu, menu) || !menu.IsOpen) return;
                CloseHierarchyPathMenu();
                TryRevealHierarchyAncestor(path, part);
            };
            menu.Items.Add(ancestor);
        }

        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        var copy = new MenuItem { Header = "Copy Result Path", StaysOpenOnClick = true };
        copy.Click += async (_, _) =>
        {
            if (!ReferenceEquals(_hierarchyPathMenu, menu) || !menu.IsOpen) return;
            CloseHierarchyPathMenu();
            if (OwnsHierarchyPath(path)) await CopyCapturedRowTextAsync(FullHierarchyPath(path));
        };
        menu.Items.Add(copy);
        menu.Items.Add(HierarchyOverviewAction(path.Runspace, path.Source, () =>
        {
            if (!ReferenceEquals(_hierarchyPathMenu, menu) || !menu.IsOpen || !OwnsHierarchyPath(path)) return false;
            CloseHierarchyPathMenu();
            return true;
        }));
        ResultHierarchyPathButton.ContextMenu = menu;
        menu.Open(ResultHierarchyPathButton);
    }

    private bool TryGoToHierarchyParent(object? origin)
    {
        var grid = HierarchicalResultsTreeGrid;
        if (CaptureHierarchyPath() is not { Parts.Count: > 1 } path ||
            FindResultActionRow(grid, origin, allowGridSelection: true) is not { Row: IModelIndexableRow row } ||
            row.ModelIndexPath != path.Parts[^1].Path || !ReferenceEquals(row.Model, path.Parts[^1].Node))
            return false;

        TryRevealHierarchyAncestor(path, path.Parts[^2]);
        return true;
    }

    private void TryRevealHierarchyAncestor(HierarchyPath path, HierarchyPathPart part)
    {
        var grid = HierarchicalResultsTreeGrid;
        var selection = path.Source.RowSelection!;
        var focus = TopLevel.GetTopLevel(grid)?.FocusManager;
        var focusOrigin = focus?.GetFocusedElement();
        if (!OwnsHierarchyPath(path) || grid.QueryCancelSelection() || !OwnsHierarchyPath(path) ||
            !ReferenceEquals(focus?.GetFocusedElement(), focusOrigin) || !IsCurrentAncestor())
            return;

        selection.SelectedIndex = part.Path;
        var request = ++_hierarchyPathRevealRequest;
        Dispatcher.UIThread.Post(() =>
        {
            if (CanFocus() && path.Source.Rows.ModelIndexToRowIndex(part.Path) is >= 0 and var index &&
                grid.RowsPresenter?.BringIntoView(index) is TreeDataGridRow row && CanFocus() &&
                ReferenceEquals(row.Model, part.Node))
            {
                row.TryGetCell(0)?.Focus(NavigationMethod.Tab);
            }
        }, DispatcherPriority.Loaded);

        bool IsCurrentAncestor() => path.Source.TryGetModelAt(part.Path, out var model) && ReferenceEquals(model, part.Node) &&
            path.Source.Rows.ModelIndexToRowIndex(part.Path) >= 0;

        bool CanFocus() => request == _hierarchyPathRevealRequest && OwnsHierarchySource(path) && IsCurrentAncestor() &&
            selection.SelectedIndex == part.Path && ReferenceEquals(selection.SelectedItem, part.Node) &&
            (ReferenceEquals(focus?.GetFocusedElement(), focusOrigin) || focus?.GetFocusedElement() is null or TopLevel);
    }

    private HierarchyPath? CaptureHierarchyPath()
    {
        if (_trackedRunspace is not { SelectedWorkspaceTab: RunspaceWorkspaceTab.ResultsExplorer, ShowHierarchicalResults: true,
                HierarchicalResultsTreeSource: { RowSelection: { } selection } source } runspace ||
            selection.SelectedItem is not { IsPlaceholder: false, IsContinuation: false } current)
            return null;

        var index = selection.SelectedIndex;
        if (index.Count == 0) return null;
        var parts = new List<HierarchyPathPart>(index.Count);
        for (var depth = 1; depth <= index.Count; depth++)
        {
            var path = index.Slice(0, depth);
            if (!source.TryGetModelAt(path, out var node) || node is null) return null;
            var name = node.Name.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
            var label = depth == 1 ? $"Output [{name}]" :
                node.Shape == ResultHierarchyRowShape.Sequence ? $"[{name}]" :
                name.Length == 0 ? "\"\"" : name;
            parts.Add(new(path, node, label));
        }

        return ReferenceEquals(parts[^1].Node, current) ? new(runspace, source, runspace.ResultHistory, parts) : null;
    }

    private bool OwnsHierarchySource(HierarchyPath path) =>
        IsCurrentResultActionGrid(HierarchicalResultsTreeGrid, path.Runspace) &&
        ReferenceEquals(path.Runspace.HierarchicalResultsTreeSource, path.Source) &&
        ReferenceEquals(path.Runspace.ResultHistory, path.History);

    private bool OwnsHierarchyPath(HierarchyPath path) => OwnsHierarchySource(path) &&
        path.Source.RowSelection is { } selection && selection.SelectedIndex == path.Parts[^1].Path &&
        ReferenceEquals(selection.SelectedItem, path.Parts[^1].Node) &&
        path.Source.TryGetModelAt(selection.SelectedIndex, out var current) && ReferenceEquals(current, selection.SelectedItem);

    private static string FullHierarchyPath(HierarchyPath path) => string.Join(" \u203a ", path.Parts.Select(part => part.Label));

    private void CloseHierarchyPathMenu()
    {
        var menu = _hierarchyPathMenu;
        _hierarchyPathMenu = null;
        menu?.Close();
        ResultHierarchyPathButton.ContextMenu = null;
    }

    private sealed record HierarchyPath(RunspaceTabViewModel Runspace,
        HierarchicalTreeDataGridSource<HierarchicalResultNodeViewModel> Source, CancellationTokenSource History, IReadOnlyList<HierarchyPathPart> Parts);
    private sealed record HierarchyPathPart(IndexPath Path, HierarchicalResultNodeViewModel Node, string Label);
}
