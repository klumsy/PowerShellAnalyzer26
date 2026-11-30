using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerFocusUiTests
{
    [AvaloniaFact]
    public async Task ExplorerShortcutAndRestoreRailRecallNestedSelectionAt180Dip()
    {
        var root = Directory.CreateTempSubdirectory("psa-explorer-focus-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            var scripts = root.CreateSubdirectory("scripts");
            var nested = scripts.CreateSubdirectory("nested");
            var unused = root.CreateSubdirectory("unused");
            await File.WriteAllTextAsync(Path.Combine(unused.FullName, "unused.ps1"), "", token);
            for (var i = 0; i < 48; i++)
            {
                await File.WriteAllTextAsync(Path.Combine(nested.FullName, $"item-{i:D2}.ps1"), "", token);
            }
            var target = Path.Combine(nested.FullName, "zz-target.ps1");
            var active = Path.Combine(root.FullName, "active.ps1");
            await File.WriteAllTextAsync(target, "'target'", token);
            await File.WriteAllTextAsync(active, "'active'", token);

            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var window = shell.Window;
            var vm = shell.ViewModel;
            window.Width = 800;
            window.Height = 700;
            window.SetSidebarPaneWidth(180);
            await vm.OpenFolderAsync(root.FullName, token);
            await vm.OpenDocumentFromPathAsync(target, token);
            var recalledDocument = vm.SelectedDocument!;
            recalledDocument.Text = "'target draft'";
            await vm.RevealActiveFileInExplorerCommand.ExecuteAsync(null);
            var selected = Assert.IsType<FileExplorerItemViewModel>(vm.SelectedFileExplorerItem);
            await vm.OpenDocumentFromPathAsync(active, token);
            var draft = vm.SelectedDocument!;
            draft.Text = "'active draft'";
            var documents = vm.Documents.ToArray();
            var sidebar = UiTestHost.FindRequiredDescendant<WorkbenchSidebarView>(window, "WorkbenchSidebar");
            var tree = UiTestHost.FindRequiredDescendant<TreeView>(sidebar, "SidebarExplorerTree");
            var scroll = UiTestHost.FindRequiredDescendant<ScrollViewer>(tree);
            var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(tree);
            var editor = UiTestHost.FindRequiredDescendant<DocumentAreaView>(window, "DocumentArea");
            await UiTestHost.WaitForAsync(() => sidebar.Bounds.Width == 180 && SelectedIsInViewport());

            scroll.Offset = default;
            await UiTestHost.WaitForAsync(() => !SelectedIsInViewport());
            vm.IsFileExplorerVisible = false;
            await UiTestHost.WaitForAsync(editor.FocusActiveEditor);
            Press(window, Key.E, PhysicalKey.E, RawInputModifiers.Control | RawInputModifiers.Shift);
            await AssertRecalledAsync();

            Click(window, UiTestHost.FindRequiredDescendant<Button>(sidebar, "ExplorerCollapseButton"));
            await UiTestHost.WaitForAsync(() => !sidebar.IsEffectivelyVisible);
            var rail = UiTestHost.FindRequiredDescendant<Border>(window, "ExplorerRestoreRail");
            var show = UiTestHost.FindRequiredDescendant<Button>(rail);
            await UiTestHost.WaitForAsync(() => show.IsEffectivelyVisible && show.Bounds.Width > 0);
            Click(window, show);
            await AssertRecalledAsync();
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-focus-recalled-180.png", shell.ContentRoot)));

            Assert.True(editor.FocusActiveEditor());
            var menu = window.FindControl<MenuItem>("FileMenu")!;
            Click(window, menu);
            var focusExplorer = window.FindControl<MenuItem>("FocusExplorerMenuItem")!;
            await UiTestHost.WaitForAsync(() => menu.IsSubMenuOpen && focusExplorer.IsEffectivelyVisible && focusExplorer.Bounds.Height > 0);
            Assert.Equal("Focus Explorer", focusExplorer.Header);
            Click(TopLevel.GetTopLevel(focusExplorer)!, focusExplorer);
            await AssertRecalledAsync();

            // Enter now acts on the recalled tree row, not the other active document.
            Press(window, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(vm.SelectedDocument, recalledDocument));
            Assert.Equal("'target draft'", recalledDocument.Text);
            Assert.Equal(documents, vm.Documents);

            // A retained logical selection inside a collapsed branch recalls its visible ancestor.
            var nestedItem = Assert.Single(vm.FileExplorerItems.Single(item => item.FullPath == scripts.FullName).Children);
            nestedItem.IsExpanded = false;
            vm.SelectedFileExplorerItem = selected;
            Assert.True(editor.FocusActiveEditor());
            Press(window, Key.E, PhysicalKey.E, RawInputModifiers.Control | RawInputModifiers.Shift);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(tree.SelectedItem, nestedItem) &&
                tree.IsKeyboardFocusWithin);
            Assert.False(nestedItem.IsExpanded);
            Assert.Same(recalledDocument, vm.SelectedDocument);
            Assert.Equal(FileExplorerLoadState.NotLoaded, vm.FileExplorerItems.Single(item => item.FullPath == unused.FullName).LoadState);

            async Task AssertRecalledAsync()
            {
                await UiTestHost.WaitForAsync(() => sidebar.IsEffectivelyVisible && SelectedIsInViewport() &&
                    Row()?.IsKeyboardFocusWithin == true);
                Assert.Same(selected, vm.SelectedFileExplorerItem);
                Assert.Same(selected, tree.SelectedItem);
                Assert.Same(draft, vm.SelectedDocument);
                Assert.Equal("'active draft'", draft.Text);
                Assert.Equal(documents, vm.Documents);
                Assert.Equal(180, sidebar.Bounds.Width);
            }

            TreeViewItem? Row() => tree.GetVisualDescendants().OfType<TreeViewItem>()
                .FirstOrDefault(row => ReferenceEquals(row.DataContext, selected) && row.IsEffectivelyVisible);

            bool SelectedIsInViewport() => Row() is { IsSelected: true, Bounds.Height: > 0 } row &&
                row.TranslatePoint(default, viewport) is { Y: >= -1 } top &&
                top.Y + row.Bounds.Height <= viewport.Bounds.Height + 1;
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task ExplorerShortcutFocusesThePrimaryActionWhenThereAreNoRows()
    {
        var root = Directory.CreateTempSubdirectory("psa-empty-explorer-focus-");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var window = shell.Window;
            var vm = shell.ViewModel;
            window.Width = 800;
            window.SetSidebarPaneWidth(180);
            var editor = UiTestHost.FindRequiredDescendant<DocumentAreaView>(window, "DocumentArea");
            await UiTestHost.WaitForAsync(editor.FocusActiveEditor);
            Press(window, Key.E, PhysicalKey.E, RawInputModifiers.Meta | RawInputModifiers.Shift);
            var open = UiTestHost.FindRequiredDescendant<Button>(window, "ExplorerOpenFolderButton");
            await UiTestHost.WaitForAsync(() => open.IsFocused);
            Assert.Equal("Open folder", AutomationProperties.GetName(open));

            await vm.OpenFolderAsync(root.FullName, TestContext.Current.CancellationToken);
            await UiTestHost.WaitForAsync(editor.FocusActiveEditor);
            Press(window, Key.E, PhysicalKey.E, RawInputModifiers.Control | RawInputModifiers.Shift);
            var create = UiTestHost.FindRequiredDescendant<Button>(window, "ExplorerNewRootScriptButton");
            await UiTestHost.WaitForAsync(() => create.IsFocused);
            Assert.Empty(vm.FileExplorerItems);
            Assert.Empty(root.EnumerateFileSystemInfos());
            Assert.Single(vm.Documents);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static void Click(TopLevel host, Control control)
    {
        var center = new Point(control.Bounds.Width / 2, control.Bounds.Height / 2);
        var point = control.TranslatePoint(center, host)!.Value;
        host.MouseDown(point, MouseButton.Left);
        host.MouseUp(point, MouseButton.Left);
    }

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
