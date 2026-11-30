using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class WorkbenchSidebarView
{
    private bool TryPageExplorer(int direction)
    {
        if (_explorerRowMenu?.IsOpen == true || !SidebarExplorerTree.IsKeyboardFocusWithin ||
            DataContext is not MainWindowViewModel owner ||
            SidebarExplorerTree.FindDescendantOfType<ScrollContentPresenter>() is not { Bounds.Height: > 0 } viewport)
        {
            return false;
        }

        var rows = GetExplorerNavigationRows();
        var focused = FindRow(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement());
        var start = Array.IndexOf(rows, focused);
        if (start < 0)
        {
            start = Array.FindIndex(rows, row => ReferenceEquals(row.DataContext, SidebarExplorerTree.SelectedItem));
        }
        if (start < 0 || rows[start].DataContext is not FileExplorerItemViewModel current ||
            owner.CaptureExplorerRow(current) is null || FindExplorerHeader(rows[start]) is not { Bounds.Height: > 0 } origin ||
            origin.TranslatePoint(default, viewport) is not { } originPoint)
        {
            return false;
        }

        // An expanded TreeViewItem includes its descendants. Measure headers and retain one row of overlap.
        var distance = Math.Max(origin.Bounds.Height, viewport.Bounds.Height - origin.Bounds.Height);
        var target = start;
        for (var index = start + direction; index >= 0 && index < rows.Length; index += direction)
        {
            if (FindExplorerHeader(rows[index])?.TranslatePoint(default, viewport) is not { } point)
            {
                continue;
            }
            var delta = (point.Y - originPoint.Y) * direction;
            if (delta <= 0)
            {
                continue;
            }
            if (delta > distance + 0.5 && target != start)
            {
                break;
            }
            target = index;
            if (delta >= distance)
            {
                break;
            }
        }

        if (target != start && rows[target].DataContext is FileExplorerItemViewModel item &&
            owner.CaptureExplorerRow(item) is { } witness)
        {
            TryFocusExplorerNavigationRow(rows[target], item, witness.IsCurrent);
        }
        return true;
    }
}
