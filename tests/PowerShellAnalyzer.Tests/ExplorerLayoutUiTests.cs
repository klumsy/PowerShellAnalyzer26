using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerLayoutUiTests
{
    [AvaloniaFact]
    public async Task ExplorerKeyboardAndContextActionsActivateOnlyTheIntendedRow()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var root = Directory.CreateTempSubdirectory("psa-explorer-keys");
        try
        {
            var folder = root.CreateSubdirectory("scripts");
            var firstPath = Path.Combine(folder.FullName, "alpha.ps1");
            var secondPath = Path.Combine(folder.FullName, "beta.ps1");
            await File.WriteAllTextAsync(firstPath, "'alpha'");
            await File.WriteAllTextAsync(secondPath, "'beta'");
            await shell.ViewModel.OpenFolderAsync(root.FullName);
            var tree = UiTestHost.FindRequiredDescendant<TreeView>(shell.Window, "SidebarExplorerTree");
            var folderItem = Assert.Single(shell.ViewModel.FileExplorerItems);
            await UiTestHost.WaitForAsync(() => Row(folderItem) is not null);
            await Dispatcher.UIThread.InvokeAsync(() => Assert.True(Row(folderItem)!.Focus(NavigationMethod.Directional)));
            await PressAsync(Key.Right, PhysicalKey.ArrowRight);
            await UiTestHost.WaitForAsync(() => folderItem.LoadState == FileExplorerLoadState.Loaded &&
                folderItem.Children.All(child => Row(child)?.IsEffectivelyVisible == true));
            Assert.Single(shell.ViewModel.Documents);

            var firstItem = folderItem.Children[0];
            var secondItem = folderItem.Children[1];
            await PressAsync(Key.Down, PhysicalKey.ArrowDown);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(tree.SelectedItem, firstItem));
            await PressAsync(Key.Down, PhysicalKey.ArrowDown);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(tree.SelectedItem, secondItem));
            Assert.Single(shell.ViewModel.Documents);

            await PressAsync(Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => shell.ViewModel.SelectedDocument?.SourcePath == secondPath);
            await Dispatcher.UIThread.InvokeAsync(() => shell.ViewModel.CloseSelectedDocumentCommand.Execute(null));
            Assert.Single(shell.ViewModel.Documents);
            Assert.Same(secondItem, tree.SelectedItem);
            await Dispatcher.UIThread.InvokeAsync(() => Assert.True(Row(secondItem)!.Focus()));
            await PressAsync(Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => shell.ViewModel.SelectedDocument?.SourcePath == secondPath);
            Assert.Equal(2, shell.ViewModel.Documents.Count);

            var alphaLabel = Row(firstItem)!.GetVisualDescendants().OfType<TextBlock>()
                .Single(block => block.Classes.Contains("explorer-item-name"));
            await ClickAsync(shell.Window, alphaLabel, MouseButton.Right);
            await UiTestHost.WaitForAsync(() => Row(firstItem)?.ContextMenu?.IsOpen == true);
            Assert.Equal(secondPath, shell.ViewModel.SelectedDocument?.SourcePath);
            var copyPath = Assert.Single(Row(firstItem)!.ContextMenu!.Items.OfType<MenuItem>(),
                menuItem => Equals(menuItem.Header, "Copy Path"));
            await ClickAsync(Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(copyPath)), copyPath);
            await UiTestHost.WaitForAsync(() => Row(firstItem)?.ContextMenu is null);
            Assert.Equal(firstPath, await shell.Window.Clipboard!.TryGetTextAsync());
            Assert.Equal(secondPath, shell.ViewModel.SelectedDocument?.SourcePath);

            await ClickAsync(shell.Window, alphaLabel, MouseButton.Right);
            await UiTestHost.WaitForAsync(() => Row(firstItem)?.ContextMenu?.IsOpen == true);
            var copyRelative = Assert.Single(Row(firstItem)!.ContextMenu!.Items.OfType<MenuItem>(),
                menuItem => Equals(menuItem.Header, "Copy Relative Path"));
            await ClickAsync(Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(copyRelative)), copyRelative);
            await UiTestHost.WaitForAsync(() => Row(firstItem)?.ContextMenu is null);
            Assert.Equal(Path.Combine("scripts", "alpha.ps1"), await shell.Window.Clipboard!.TryGetTextAsync());
            Assert.Equal(secondPath, shell.ViewModel.SelectedDocument?.SourcePath);
            Assert.Null(shell.ViewModel.GetRelativeExplorerPath(new FileExplorerItemViewModel("alpha.ps1",
                Path.Combine(root.FullName + "-sibling", "alpha.ps1"), false, false)));

            await ClickAsync(shell.Window, alphaLabel, MouseButton.Right);
            await UiTestHost.WaitForAsync(() => Row(firstItem)?.ContextMenu?.IsOpen == true);
            var open = Assert.IsType<MenuItem>(Row(firstItem)!.ContextMenu!.Items[0]);
            Assert.Equal("Open", open.Header);
            var popup = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(open));
            await ClickAsync(popup, open);
            await UiTestHost.WaitForAsync(() => shell.ViewModel.SelectedDocument?.SourcePath == firstPath);
            Assert.Equal(3, shell.ViewModel.Documents.Count);

            await Dispatcher.UIThread.InvokeAsync(() => shell.ViewModel.CloseSelectedDocumentCommand.Execute(null));
            File.Delete(firstPath);
            await ClickAsync(shell.Window, alphaLabel);
            await UiTestHost.WaitForAsync(() => shell.ViewModel.StatusText.StartsWith("Could not open alpha.ps1", StringComparison.Ordinal));
            Assert.Equal(2, shell.ViewModel.Documents.Count);

            TreeViewItem? Row(FileExplorerItemViewModel item) => tree.GetVisualDescendants().OfType<TreeViewItem>()
                .FirstOrDefault(row => ReferenceEquals(row.DataContext, item));

            Task PressAsync(Key key, PhysicalKey physicalKey) => Dispatcher.UIThread.InvokeAsync(() =>
                shell.Window.KeyPress(key, RawInputModifiers.None, physicalKey, null)).GetTask();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task ExplorerFileGlyphsDistinguishKindsWithoutWideningNestedRows()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var root = Directory.CreateTempSubdirectory("psa-explorer-kinds-");
        try
        {
            var examples = root.CreateSubdirectory("Inventory");
            (string FileName, string? GlyphClass)[] cases =
            [
                ("Inventory.PS1", "script"), ("Inventory.psm1", "module"),
                ("Inventory.psd1", "powershell-data"), ("fleet.json", "structured"),
                ("README.md", "documentation"), ("seeds.bin", null),
            ];
            foreach (var item in cases)
            {
                await File.WriteAllTextAsync(Path.Combine(examples.FullName, item.FileName), "# Explorer fixture",
                    TestContext.Current.CancellationToken);
            }

            await shell.ViewModel.OpenFolderAsync(root.FullName);
            var sidebar = UiTestHost.FindRequiredDescendant<WorkbenchSidebarView>(shell.Window, "WorkbenchSidebar");
            var tree = UiTestHost.FindRequiredDescendant<TreeView>(sidebar, "SidebarExplorerTree");
            shell.Window.SetSidebarPaneWidth(180);
            var folder = Assert.Single(shell.ViewModel.FileExplorerItems);
            await UiTestHost.WaitForAsync(() => sidebar.Bounds.Width == 180 && Icon(folder)?.Bounds.Width == 12);
            var closed = Assert.IsAssignableFrom<PathIcon>(Icon(folder));
            var closedData = closed.Data;
            Assert.NotNull(closedData);
            Assert.Contains("folder", closed.Classes);
            await ClickAsync(shell.Window, Assert.Single(VisibleChevrons(tree)));
            await UiTestHost.WaitForAsync(() => folder.Children.Count == cases.Length &&
                folder.Children.All(item => Icon(item)?.Bounds.Width == 12));
            Assert.NotSame(closedData, Icon(folder)!.Data);

            var geometries = new List<Avalonia.Media.Geometry>();
            foreach (var (fileName, glyphClass) in cases)
            {
                var item = Assert.Single(folder.Children, item => item.Name == fileName);
                var icon = Icon(item)!;
                if (glyphClass is not null)
                {
                    Assert.Contains(glyphClass, icon.Classes);
                }
                else
                {
                    Assert.Equal("explorer-item-icon", Assert.Single(icon.Classes));
                }
                var label = Row(item)!.GetVisualDescendants().OfType<TextBlock>()
                    .Single(block => block.Classes.Contains("explorer-item-name"));
                Assert.True(RightEdge(icon, tree) < label.TranslatePoint(default, tree)!.Value.X);
                Assert.False(Assert.Single(label.TextLayout.TextLines).HasCollapsed);
                Assert.InRange(RightEdge(label, tree), 0, tree.Bounds.Width + 1);
                geometries.Add(Assert.IsAssignableFrom<Avalonia.Media.Geometry>(icon.Data));
            }
            Assert.Equal(cases.Length, geometries.Distinct().Count());
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "explorer-file-kinds-180.png", shell.ContentRoot)));

            TreeViewItem? Row(FileExplorerItemViewModel item) => tree.GetVisualDescendants().OfType<TreeViewItem>()
                .FirstOrDefault(row => ReferenceEquals(row.DataContext, item) && row.IsEffectivelyVisible);
            PathIcon? Icon(FileExplorerItemViewModel item) => Row(item) is { } row
                ? row.GetVisualDescendants().OfType<PathIcon>().SingleOrDefault(icon =>
                    icon.Classes.Contains("explorer-item-icon") && icon.IsEffectivelyVisible &&
                    ReferenceEquals(icon.FindAncestorOfType<TreeViewItem>(), row))
                : null;
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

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
            Assert.Equal(workspace.Name, pathLabel.Text);
            Assert.Equal(workspace.FullName, Avalonia.Automation.AutomationProperties.GetHelpText(pathLabel));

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

    [AvaloniaFact]
    public async Task DeepExplorerRowsStayUsableAtMinimumPaneWidth()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var root = Directory.CreateTempSubdirectory("psa-explorer-deep");

        try
        {
            const int depth = 18;
            var folder = root;
            for (var level = 0; level < depth; level++)
            {
                folder = folder.CreateSubdirectory($"d{level}");
            }

            var filePath = Path.Combine(folder.FullName, "deep.ps1");
            await File.WriteAllTextAsync(filePath, "'deep explorer'");
            await shell.ViewModel.OpenFolderAsync(root.FullName);
            var sidebar = UiTestHost.FindRequiredDescendant<WorkbenchSidebarView>(shell.Window, "WorkbenchSidebar");
            var tree = UiTestHost.FindRequiredDescendant<TreeView>(sidebar, "SidebarExplorerTree");
            var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(tree);
            await ResizeAsync(420);

            var item = Assert.Single(shell.ViewModel.FileExplorerItems);
            for (var level = 1; level < depth; level++)
            {
                await ClickAsync(shell.Window, await ChevronAsync(item));
                await UiTestHost.WaitForAsync(() => item.LoadState == FileExplorerLoadState.Loaded);
                item = Assert.Single(item.Children);
            }

            var deepestChevron = await ChevronAsync(item);
            var wideChevronX = deepestChevron.TranslatePoint(default, viewport)!.Value.X;
            await ResizeAsync(180);
            AssertFitsViewport(deepestChevron);
            Assert.True(deepestChevron.TranslatePoint(default, viewport)!.Value.X < wideChevronX);
            await ClickAsync(shell.Window, deepestChevron);
            await UiTestHost.WaitForAsync(() => item.IsExpanded && item.LoadState == FileExplorerLoadState.Loaded);

            var file = Assert.Single(item.Children);
            await UiTestHost.WaitForAsync(() => Label(file)?.Bounds.Width > 0);
            var label = Label(file)!;
            AssertFitsViewport(label);
            Assert.False(Assert.Single(label.TextLayout.TextLines).HasCollapsed);
            await ClickAsync(shell.Window, label);
            await UiTestHost.WaitForAsync(() => shell.ViewModel.SelectedDocument?.SourcePath == filePath);
            await Dispatcher.UIThread.InvokeAsync(() => shell.ViewModel.SelectedDocument!.Text = "'unsaved'");

            var marker = Row(file)!.GetVisualDescendants().OfType<TextBlock>()
                .Single(block => block.Classes.Contains("explorer-dirty-marker"));
            await UiTestHost.WaitForAsync(() => marker.IsEffectivelyVisible && marker.Bounds.Width > 0);
            AssertFitsViewport(marker);
            Assert.Same(file, tree.SelectedItem);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "explorer-deep-narrow.png", shell.ContentRoot)));

            async Task ResizeAsync(double width)
            {
                await Dispatcher.UIThread.InvokeAsync(() => shell.Window.SetSidebarPaneWidth(width));
                await UiTestHost.WaitForAsync(() => sidebar.Bounds.Width == width);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            }

            TreeViewItem? Row(FileExplorerItemViewModel entry) => tree.GetVisualDescendants().OfType<TreeViewItem>()
                .FirstOrDefault(row => ReferenceEquals(row.DataContext, entry));

            TextBlock? Label(FileExplorerItemViewModel entry) => Row(entry)?.GetVisualDescendants().OfType<TextBlock>()
                .SingleOrDefault(block => block.Classes.Contains("explorer-item-name"));

            async Task<ToggleButton> ChevronAsync(FileExplorerItemViewModel entry)
            {
                ToggleButton? chevron = null;
                await UiTestHost.WaitForAsync(() => Row(entry) is { } row &&
                    (chevron = VisibleChevrons(row).SingleOrDefault())?.Bounds.Width > 0);
                return chevron!;
            }

            void AssertFitsViewport(Control control)
            {
                Assert.True(control.IsEffectivelyVisible);
                Assert.True(control.Bounds.Width > 0);
                Assert.InRange(control.TranslatePoint(default, viewport)!.Value.X, 0, viewport.Bounds.Width);
                Assert.InRange(RightEdge(control, viewport), 0, viewport.Bounds.Width + 0.5);
            }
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

    private static async Task ClickAsync(TopLevel window, Control control, MouseButton button = MouseButton.Left)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var center = new Point(control.Bounds.Width / 2, control.Bounds.Height / 2);
            var point = control.TranslatePoint(center, window)!.Value;
            window.MouseDown(point, button);
            window.MouseUp(point, button);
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
