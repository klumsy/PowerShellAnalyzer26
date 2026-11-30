using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerLayoutUiTests
{
    [AvaloniaFact]
    public async Task ExplorerFitsPathsAndPreservesDisclosureAndSelectionAcrossPaneWidths()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var root = Directory.CreateTempSubdirectory("psa-explorer-layout");

        try
        {
            var sidebar = UiTestHost.FindRequiredDescendant<WorkbenchSidebarView>(shell.Window, "WorkbenchSidebar");
            var tree = UiTestHost.FindRequiredDescendant<TreeView>(sidebar, "SidebarExplorerTree");
            var emptyState = UiTestHost.FindRequiredDescendant<StackPanel>(sidebar, "ExplorerEmptyState");
            var pathLabel = UiTestHost.FindRequiredDescendant<TextBlock>(sidebar, "ExplorerWorkspacePath");
            Assert.True(emptyState.IsEffectivelyVisible);
            Assert.Contains(emptyState.Children.OfType<TextBlock>(), block => block.Text == "No folder open");
            Assert.False(pathLabel.IsEffectivelyVisible);

            var workspace = root.CreateSubdirectory(new string('w', 30));
            await shell.ViewModel.OpenFolderAsync(workspace.FullName);
            await UiTestHost.WaitForAsync(() => pathLabel.IsEffectivelyVisible && emptyState.IsEffectivelyVisible &&
                emptyState.Children.OfType<TextBlock>().Any(block => block.Text == "This folder is empty"));

            var folder = workspace.CreateSubdirectory("scripts");
            var fileName = new string('W', 27) + ".ps1";
            var filePath = Path.Combine(folder.FullName, fileName);
            await File.WriteAllTextAsync(filePath, "'explorer layout'");
            await shell.ViewModel.OpenFolderAsync(workspace.FullName);
            await Dispatcher.UIThread.InvokeAsync(() => shell.Window.SetSidebarPaneWidth(180));
            await UiTestHost.WaitForAsync(() => sidebar.Bounds.Width == 180 &&
                !emptyState.IsEffectivelyVisible && VisibleChevrons(tree).Length == 1);

            var folderItem = Assert.Single(shell.ViewModel.FileExplorerItems);
            Assert.Equal(FileExplorerLoadState.NotLoaded, folderItem.LoadState);
            Assert.Equal(workspace.FullName, ToolTip.GetTip(pathLabel));
            await ClickAsync(shell.Window, Assert.Single(VisibleChevrons(tree)));
            await UiTestHost.WaitForAsync(() => folderItem.LoadState == FileExplorerLoadState.Loaded &&
                tree.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == fileName && block.Bounds.Width > 0));

            var fileItem = Assert.Single(folderItem.Children);
            var fileContainer = tree.GetVisualDescendants().OfType<TreeViewItem>()
                .Single(item => ReferenceEquals(item.DataContext, fileItem));
            var label = fileContainer.GetVisualDescendants().OfType<TextBlock>()
                .Single(block => block.Classes.Contains("explorer-item-name"));
            var marker = fileContainer.GetVisualDescendants().OfType<TextBlock>()
                .Single(block => block.Classes.Contains("explorer-dirty-marker"));
            var row = UiTestHost.FindRequiredDescendant<Border>(fileContainer, "PART_LayoutRoot");

            Assert.Single(VisibleChevrons(tree));
            Assert.Equal(filePath, ToolTip.GetTip(Assert.IsType<Grid>(label.GetVisualParent())));
            Assert.True(Assert.Single(label.TextLayout.TextLines).HasCollapsed);

            await ClickAsync(shell.Window, label);
            await UiTestHost.WaitForAsync(() => shell.ViewModel.SelectedDocument?.SourcePath == filePath && fileContainer.IsSelected);
            await Dispatcher.UIThread.InvokeAsync(() => shell.ViewModel.SelectedDocument!.Text = "'unsaved'");
            await UiTestHost.WaitForAsync(() => marker.IsEffectivelyVisible && marker.Bounds.Width > 0);
            var dirtyTab = Assert.Single(shell.Window.GetVisualDescendants().OfType<Ellipse>(), ellipse =>
                ellipse.Name == "DocumentTabDirtyMark" && ellipse.IsEffectivelyVisible);
            var tab = dirtyTab.GetVisualAncestors().OfType<TabItem>().First();
            var tabTitle = UiTestHost.FindRequiredDescendant<TextBlock>(tab, "DocumentTabTitle");
            var closeButton = UiTestHost.FindRequiredDescendant<Button>(tab, "DocumentCloseButton");
            Assert.True(Assert.Single(tabTitle.TextLayout.TextLines).HasCollapsed);
            Assert.Equal("Unsaved changes", ToolTip.GetTip(dirtyTab));
            Assert.True(RightEdge(tabTitle, tab) <= dirtyTab.TranslatePoint(default, tab)!.Value.X);
            Assert.True(RightEdge(dirtyTab, tab) <= closeButton.TranslatePoint(default, tab)!.Value.X);
            Assert.InRange(RightEdge(marker, row), 0, row.Bounds.Width);
            AssertSelectedRowFitsTree(row, tree);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "explorer-layout-narrow.png", shell.ContentRoot)));

            await Dispatcher.UIThread.InvokeAsync(() => shell.Window.SetSidebarPaneWidth(420));
            await UiTestHost.WaitForAsync(() => sidebar.Bounds.Width == 420 &&
                !Assert.Single(label.TextLayout.TextLines).HasCollapsed);
            Assert.True(fileContainer.IsSelected);
            AssertSelectedRowFitsTree(row, tree);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "explorer-layout-wide.png", shell.ContentRoot)));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static ToggleButton[] VisibleChevrons(Visual root) => root.GetVisualDescendants()
        .OfType<ToggleButton>()
        .Where(button => button.Name == "PART_ExpandCollapseChevron" && button.IsEffectivelyVisible)
        .ToArray();

    private static async Task ClickAsync(Window window, Control control)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var center = new Point(control.Bounds.Width / 2, control.Bounds.Height / 2);
            var point = control.TranslatePoint(center, window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        });
    }

    private static double RightEdge(Control control, Visual relativeTo) =>
        control.TranslatePoint(new Point(control.Bounds.Width, 0), relativeTo)!.Value.X;

    private static void AssertSelectedRowFitsTree(Border row, TreeView tree)
    {
        Assert.InRange(row.Bounds.Height, 22, 24);
        Assert.InRange(RightEdge(row, tree), tree.Bounds.Width - 2, tree.Bounds.Width + 0.5);
    }
}
