using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;

namespace PowerShellAnalyzer.Tests;

public sealed partial class ExplorerWorkspaceUiTests
{
    [AvaloniaFact]
    public async Task FollowActiveFileMenuRevealsTheSelectedTabWithoutStealingFocusAt180Dip()
    {
        using var paths = new WorkspacePaths();
        var token = TestContext.Current.CancellationToken;
        var nested = paths.Root.CreateSubdirectory("scripts").CreateSubdirectory("stations");
        var unrelated = paths.Root.CreateSubdirectory("unrelated");
        File.WriteAllText(Path.Combine(unrelated.FullName, "hidden.ps1"), "");
        for (var i = 0; i < 35; i++)
        {
            File.WriteAllText(Path.Combine(nested.FullName, $"calibration-{i:D2}.ps1"), "");
        }
        var report = Path.Combine(nested.FullName, "survey.ps1");
        var rootFile = Path.Combine(paths.Root.FullName, "README.ps1");
        File.WriteAllText(report, "'saved report'");
        File.WriteAllText(rootFile, "'readme'");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = 920;
        window.Height = 620;
        window.SetSidebarPaneWidth(180);
        await vm.OpenFolderAsync(paths.Root.FullName, token);
        await vm.OpenDocumentFromPathAsync(report, token);
        var reportTab = vm.SelectedDocument!;
        reportTab.Text = "#region @1 Station report\n[pscustomobject]@{ Station = 'Harbor'; Samples = 42 }\n#endregion";
        await vm.OpenDocumentFromPathAsync(rootFile, token);
        var rootTab = vm.SelectedDocument;
        var scripts = vm.FileExplorerItems.Single(item => item.Name == "scripts");
        Assert.False(vm.FollowActiveFileInExplorer);
        Assert.False(scripts.IsExpanded);

        var menu = window.FindControl<MenuItem>("FileMenu")!;
        ClickControl(menu);
        var follow = window.FindControl<MenuItem>("FollowActiveFileMenuItem")!;
        await UiTestHost.WaitForAsync(() => menu.IsSubMenuOpen && follow.IsEffectivelyVisible && follow.Bounds.Height > 0);
        ClickControl(follow);
        await UiTestHost.WaitForAsync(() => vm.FollowActiveFileInExplorer && vm.SelectedFileExplorerItem?.FullPath == rootFile);
        Assert.True(follow.IsChecked);

        vm.StatusText = "Ready";
        var area = UiTestHost.FindRequiredDescendant<DocumentAreaView>(window, "DocumentArea");
        var tabs = UiTestHost.FindRequiredDescendant<TabControl>(area, "DocumentTabs");
        var reportHeader = Assert.Single(tabs.GetVisualDescendants().OfType<TabItem>(),
            tab => ReferenceEquals(tab.DataContext, reportTab));
        ClickControl(reportHeader);
        Assert.Same(reportTab, vm.SelectedDocument);
        Assert.True(area.FocusActiveEditor());
        var focus = window.FocusManager!.GetFocusedElement();
        var sidebar = UiTestHost.FindRequiredDescendant<WorkbenchSidebarView>(window, "WorkbenchSidebar");
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(sidebar, "SidebarExplorerTree");
        var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(tree);
        await UiTestHost.WaitForAsync(() => sidebar.Bounds.Width == 180 && VisibleSelectionIsInViewport());
        Assert.Same(focus, window.FocusManager.GetFocusedElement());
        Assert.Same(reportTab, vm.SelectedDocument);
        Assert.True(reportTab.IsDirty);
        Assert.Contains("Samples = 42", reportTab.Text, StringComparison.Ordinal);
        Assert.True(vm.SelectedFileExplorerItem!.IsDirty);
        Assert.True(scripts.IsExpanded);
        Assert.True(Assert.Single(scripts.Children).IsExpanded);
        Assert.Equal(FileExplorerLoadState.NotLoaded, vm.FileExplorerItems.Single(item => item.Name == unrelated.Name).LoadState);
        Assert.Equal("Ready", vm.StatusText);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-follow-active-180.png", shell.ContentRoot)));

        vm.IsFileExplorerVisible = false;
        vm.SelectedDocument = rootTab;
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.False(vm.IsFileExplorerVisible);
        Assert.Equal(report, vm.SelectedFileExplorerItem?.FullPath);

        bool VisibleSelectionIsInViewport() => tree.GetVisualDescendants().OfType<TreeViewItem>().Any(row =>
            row.IsSelected && row.IsEffectivelyVisible && row.Bounds.Height > 0 &&
            row.DataContext is FileExplorerItemViewModel file && file.FullPath == report &&
            row.TranslatePoint(default, viewport) is { Y: >= -1 } top && top.Y + row.Bounds.Height <= viewport.Bounds.Height + 1);
    }

    [AvaloniaFact]
    public async Task FollowSelectsANewlySavedFileAndLeavesUntitledOrOutsideTabsAlone()
    {
        using var paths = new WorkspacePaths();
        var token = TestContext.Current.CancellationToken;
        var root = paths.Root.CreateSubdirectory("workspace");
        var nested = root.CreateSubdirectory("empty");
        var outside = Path.Combine(paths.Root.FullName, "outside.ps1");
        var saved = Path.Combine(nested.FullName, "report.ps1");
        File.WriteAllText(outside, "'external'");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(root.FullName, token);
        vm.FollowActiveFileInExplorer = true;
        var draft = vm.SelectedDocument!;
        draft.Text = "'new report'";
        Assert.Null(vm.SelectedFileExplorerItem);
        await vm.SaveSelectedDocumentAsAsync(saved, token);
        await UiTestHost.WaitForAsync(() => vm.SelectedFileExplorerItem?.FullPath == saved);
        var row = vm.SelectedFileExplorerItem;
        Assert.Same(draft, vm.SelectedDocument);
        Assert.Equal(saved, draft.SourcePath);
        Assert.True(Assert.Single(vm.FileExplorerItems).IsExpanded);
        await vm.OpenDocumentFromPathAsync(outside, token);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Same(row, vm.SelectedFileExplorerItem);
        Assert.Equal(outside, vm.SelectedDocument?.SourcePath);

        await vm.OpenFolderAsync(paths.Root.FullName, token);
        await UiTestHost.WaitForAsync(() => vm.SelectedFileExplorerItem?.FullPath == outside);
        Assert.Equal(outside, vm.SelectedDocument?.SourcePath);
        Assert.False(vm.FileExplorerItems.Single(item => item.FullPath == root.FullName).IsExpanded);
    }

    [AvaloniaTheory]
    [InlineData("selection")]
    [InlineData("collapse all")]
    [InlineData("hidden round trip")]
    [InlineData("turned off")]
    [InlineData("another tab")]
    [InlineData("new workspace")]
    public async Task LateFollowCannotRestoreTheOldTargetOrOpenItsFolders(string transition)
    {
        using var paths = new WorkspacePaths();
        var token = TestContext.Current.CancellationToken;
        var parent = paths.Root.CreateSubdirectory("scripts");
        var nested = parent.CreateSubdirectory("stations");
        var otherWorkspace = paths.Root.CreateSubdirectory("other-workspace");
        var report = Path.Combine(nested.FullName, "target.ps1");
        var rootFile = Path.Combine(paths.Root.FullName, "peer.ps1");
        File.WriteAllText(report, "'target'");
        File.WriteAllText(rootFile, "'peer'");
        var files = new GatedFileService(parent.FullName);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(files));
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(paths.Root.FullName, token);
        await vm.OpenDocumentFromPathAsync(rootFile, token);
        var peer = vm.SelectedDocument;
        await vm.OpenDocumentFromPathAsync(report, token);
        var folder = vm.FileExplorerItems.Single(item => item.FullPath == parent.FullName);
        var peerRow = vm.FileExplorerItems.Single(item => item.FullPath == rootFile);
        var postedOldScroll = false;
        vm.FileExplorerRevealRequested += (item, _) => postedOldScroll |= item.FullPath == report;
        vm.FollowActiveFileInExplorer = true;

        try
        {
            await files.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            var listing = Assert.IsAssignableFrom<Task>(folder.ChildrenLoadTask);
            Assert.False(folder.IsExpanded);
            switch (transition)
            {
                case "selection":
                    vm.SelectedFileExplorerItem = peerRow;
                    break;
                case "collapse all":
                    var collapse = UiTestHost.FindRequiredDescendant<Button>(shell.Window, "ExplorerCollapseAllFoldersButton");
                    await UiTestHost.WaitForAsync(() => collapse.IsEffectivelyVisible && collapse.IsEnabled && collapse.Bounds.Height > 0);
                    ClickControl(collapse);
                    break;
                case "hidden round trip":
                    vm.IsFileExplorerVisible = false;
                    vm.IsFileExplorerVisible = true;
                    break;
                case "turned off":
                    vm.FollowActiveFileInExplorer = false;
                    break;
                case "another tab":
                    vm.SelectedDocument = peer;
                    await UiTestHost.WaitForAsync(() => ReferenceEquals(vm.SelectedFileExplorerItem, peerRow));
                    break;
                case "new workspace":
                    await vm.OpenFolderAsync(otherWorkspace.FullName, token);
                    Assert.Equal(otherWorkspace.FullName, vm.WorkspaceFolderPath);
                    Assert.Empty(vm.FileExplorerItems);
                    break;
            }
            var expected = vm.SelectedFileExplorerItem;
            var document = vm.SelectedDocument;
            files.Release.TrySetResult();
            await listing.WaitAsync(TimeSpan.FromSeconds(5), token);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Same(expected, vm.SelectedFileExplorerItem);
            Assert.Same(document, vm.SelectedDocument);
            Assert.False(folder.IsExpanded);
            Assert.False(postedOldScroll);
            Assert.DoesNotContain(nested.FullName, files.EntryRequests);
        }
        finally
        {
            files.Release.TrySetResult();
        }
    }

    private static void ClickControl(Control control)
    {
        var host = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), host)!.Value;
        host.MouseDown(point, MouseButton.Left);
        host.MouseUp(point, MouseButton.Left);
    }
}
