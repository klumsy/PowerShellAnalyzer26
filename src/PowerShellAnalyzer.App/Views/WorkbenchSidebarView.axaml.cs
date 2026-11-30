using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class WorkbenchSidebarView : UserControl
{
    public event EventHandler<RoutedEventArgs>? OpenFolderRequested;

    public static IValueConverter PathOrNull { get; } = new FuncValueConverter<string, string?>(GetPathOrNull);

    public static IValueConverter EmptyTitle { get; } = new FuncValueConverter<string, string>(path =>
        GetPathOrNull(path) is null ? "No folder open" : "This folder is empty");

    public WorkbenchSidebarView()
    {
        InitializeComponent();
        SidebarExplorerTree.AddHandler(TreeViewItem.ExpandedEvent, OnTreeItemExpanded, RoutingStrategies.Bubble);
        SidebarExplorerTree.AddHandler(TreeViewItem.CollapsedEvent, OnTreeItemCollapsed, RoutingStrategies.Bubble);
        SidebarExplorerTree.AddHandler(KeyDownEvent, OnExplorerKeyDown, RoutingStrategies.Tunnel);
        SidebarExplorerTree.ContextRequested += OnExplorerContextRequested;
    }

    private static string? GetPathOrNull(string? path) =>
        string.IsNullOrWhiteSpace(path) || path == "No folder opened." ? null : path;

    private void OnOpenFolderClick(object? sender, RoutedEventArgs e) => OpenFolderRequested?.Invoke(this, e);

    private async void OnExplorerRowTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: FileExplorerItemViewModel { IsPlaceholder: false } item } &&
            DataContext is MainWindowViewModel viewModel)
        {
            e.Handled = true;
            await viewModel.ActivateFileExplorerItemAsync(item);
        }
    }

    private async void OnExplorerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None &&
            FindRow(e.Source)?.DataContext is FileExplorerItemViewModel { IsPlaceholder: false } item &&
            DataContext is MainWindowViewModel viewModel)
        {
            e.Handled = true;
            await viewModel.ActivateFileExplorerItemAsync(item);
        }
    }

    private void OnExplorerContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var row = FindRow(e.Source);
        if (row?.DataContext is not FileExplorerItemViewModel { IsPlaceholder: false } item ||
            DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        var open = new MenuItem
        {
            Header = item.IsDirectory ? item.IsExpanded ? "Collapse" : "Expand" : "Open",
            IsEnabled = !item.IsDirectory || item.HasChildren
        };
        open.Click += async (_, _) => await viewModel.ActivateFileExplorerItemAsync(item);

        var copyPath = new MenuItem { Header = "Copy Path" };
        copyPath.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(item.FullPath);
            }
        };

        e.Handled = true;
        var menu = new ContextMenu { ItemsSource = new[] { open, copyPath } };
        menu.Closed += (_, _) => row.ClearValue(ContextMenuProperty);
        row.ContextMenu = menu;
        menu.Open(row);
    }

    private static TreeViewItem? FindRow(object? source) =>
        source as TreeViewItem ?? (source as Control)?.FindAncestorOfType<TreeViewItem>();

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
