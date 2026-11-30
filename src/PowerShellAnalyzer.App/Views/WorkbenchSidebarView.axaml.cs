using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class WorkbenchSidebarView : UserControl
{
    public static IValueConverter PathOrNull { get; } = new FuncValueConverter<string, string?>(GetPathOrNull);

    public static IValueConverter EmptyTitle { get; } = new FuncValueConverter<string, string>(path =>
        GetPathOrNull(path) is null ? "No folder open" : "This folder is empty");

    public WorkbenchSidebarView()
    {
        InitializeComponent();
        SidebarExplorerTree.AddHandler(TreeViewItem.ExpandedEvent, OnTreeItemExpanded, RoutingStrategies.Bubble);
        SidebarExplorerTree.AddHandler(TreeViewItem.CollapsedEvent, OnTreeItemCollapsed, RoutingStrategies.Bubble);
    }

    private static string? GetPathOrNull(string? path) =>
        string.IsNullOrWhiteSpace(path) || path == "No folder opened." ? null : path;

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
