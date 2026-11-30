using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerPagingUiTests
{
    [AvaloniaFact]
    public async Task PageKeysMoveTheFocusedRowThroughTheVisibleTreeWithoutActivatingIt()
    {
        var root = Directory.CreateTempSubdirectory("psa-explorer-paging-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            var deployments = root.CreateSubdirectory("deployments");
            var archive = deployments.CreateSubdirectory("archive");
            await File.WriteAllTextAsync(Path.Combine(archive.FullName, "hidden.ps1"), "'hidden'", token);
            for (var index = 0; index < 58; index++)
            {
                await File.WriteAllTextAsync(Path.Combine(deployments.FullName, $"station-{index:D2}.ps1"), $"'station {index}'", token);
            }
            var notes = root.CreateSubdirectory("notes");
            await File.WriteAllTextAsync(Path.Combine(notes.FullName, "hidden.ps1"), "'hidden notes'", token);
            var tailPath = Path.Combine(root.FullName, "release.ps1");
            await File.WriteAllTextAsync(tailPath, "'release'", token);

            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var window = shell.Window;
            window.Width = 800;
            window.Height = 580;
            window.SetSidebarPaneWidth(180);
            var vm = shell.ViewModel;
            await vm.OpenFolderAsync(root.FullName, token);
            var original = Assert.Single(vm.Documents);
            var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
            var sidebar = UiTestHost.FindRequiredDescendant<WorkbenchSidebarView>(window, "WorkbenchSidebar");
            var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(tree);
            sidebar.FocusExplorer(vm);
            await UiTestHost.WaitForAsync(() => vm.SelectedFileExplorerItem?.Name == "deployments" && tree.IsKeyboardFocusWithin);
            Press(Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => vm.FileExplorerItems[0] is { IsExpanded: true, LoadState: FileExplorerLoadState.Loaded } &&
                Header("station-57.ps1") is { Bounds.Height: > 0 });

            var selectedFolder = vm.SelectedFileExplorerItem;
            Press(Key.PageDown, PhysicalKey.PageDown);
            var first = vm.SelectedFileExplorerItem;
            Assert.NotSame(selectedFolder, first);
            var firstIndex = StationIndex(first);
            Assert.InRange(firstIndex, 12, 30);
            await UiTestHost.WaitForAsync(() => SelectedHeaderIsVisible(first!.Name));

            Press(Key.PageDown, PhysicalKey.PageDown);
            var second = vm.SelectedFileExplorerItem;
            Assert.InRange(StationIndex(second) - firstIndex, 14, 27);
            await UiTestHost.WaitForAsync(() => SelectedHeaderIsVisible(second!.Name));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-page-navigation-180.png", shell.ContentRoot)));
            Press(Key.PageUp, PhysicalKey.PageUp);
            Assert.Same(first, vm.SelectedFileExplorerItem);
            await UiTestHost.WaitForAsync(() => SelectedHeaderIsVisible(first!.Name));

            for (var index = 0; index < 4; index++)
            {
                Press(Key.PageDown, PhysicalKey.PageDown);
            }
            Assert.Equal(tailPath, vm.SelectedFileExplorerItem?.FullPath);
            await UiTestHost.WaitForAsync(() => SelectedHeaderIsVisible("release.ps1"));
            for (var index = 0; index < 4; index++)
            {
                Press(Key.PageUp, PhysicalKey.PageUp);
            }
            Assert.Same(selectedFolder, vm.SelectedFileExplorerItem);
            await UiTestHost.WaitForAsync(() => SelectedHeaderIsVisible("deployments"));

            var shortViewportHeight = viewport.Bounds.Height;
            window.Height = 760;
            await UiTestHost.WaitForAsync(() => viewport.Bounds.Height >= shortViewportHeight + 150);
            Press(Key.PageDown, PhysicalKey.PageDown);
            var tallerPage = vm.SelectedFileExplorerItem;
            Assert.InRange(StationIndex(tallerPage) - firstIndex, 5, 12);
            await UiTestHost.WaitForAsync(() => SelectedHeaderIsVisible(tallerPage!.Name));
            Assert.Equal(FileExplorerLoadState.NotLoaded, vm.FileExplorerItems[0].Children[0].LoadState);
            Assert.Equal(FileExplorerLoadState.NotLoaded, vm.FileExplorerItems[1].LoadState);
            Assert.Same(original, Assert.Single(vm.Documents));
            Assert.Same(original, vm.SelectedDocument);

            Grid? Header(string name) => tree.GetVisualDescendants().OfType<Grid>().FirstOrDefault(grid =>
                grid is { Name: "PART_Header", TemplatedParent: TreeViewItem { DataContext: FileExplorerItemViewModel item } } &&
                item.Name == name);

            bool SelectedHeaderIsVisible(string name) => Header(name) is
                { TemplatedParent: TreeViewItem { IsSelected: true, IsKeyboardFocusWithin: true } } header &&
                header.TranslatePoint(default, viewport) is { Y: >= -1 } point &&
                point.Y + header.Bounds.Height <= viewport.Bounds.Height + 1;

            void Press(Key key, PhysicalKey physical)
            {
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static int StationIndex(FileExplorerItemViewModel? item)
    {
        var name = Assert.IsType<FileExplorerItemViewModel>(item).Name;
        Assert.StartsWith("station-", name, StringComparison.Ordinal);
        return int.Parse(name.AsSpan(8, 2), System.Globalization.CultureInfo.InvariantCulture);
    }
}
