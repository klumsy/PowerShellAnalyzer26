using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class WorkbenchSidebarView : UserControl
{
    public WorkbenchSidebarView()
    {
        InitializeComponent();
        SidebarExplorerTree.AddHandler(TreeViewItem.ExpandedEvent, OnTreeItemExpanded, RoutingStrategies.Bubble);
        SidebarExplorerTree.AddHandler(TreeViewItem.CollapsedEvent, OnTreeItemCollapsed, RoutingStrategies.Bubble);
    }

    private static void OnTreeItemExpanded(object? sender, RoutedEventArgs e)
    {
        if (e.Source is TreeViewItem treeViewItem &&
            treeViewItem.DataContext is FileExplorerItemViewModel item &&
            !item.IsPlaceholder)
        {
            item.IsExpanded = true;
        }
    }

    private static void OnTreeItemCollapsed(object? sender, RoutedEventArgs e)
    {
        if (e.Source is TreeViewItem treeViewItem &&
            treeViewItem.DataContext is FileExplorerItemViewModel item &&
            !item.IsPlaceholder)
        {
            item.IsExpanded = false;
        }
    }
}
