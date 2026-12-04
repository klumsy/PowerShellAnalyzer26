using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed partial class ExplorerWorkspaceUiTests
{
    [AvaloniaFact]
    public async Task KeyboardMenuStaysNextToTheFolderHeaderAfterExpansion()
    {
        using var paths = new WorkspacePaths();
        var folder = paths.Root.CreateSubdirectory("scripts");
        for (var index = 0; index < 10; index++)
        {
            File.WriteAllText(Path.Combine(folder.FullName, $"file-{index:D2}.ps1"), "'on disk'");
        }

        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.SetSidebarPaneWidth(180);
        var document = Assert.Single(vm.Documents);
        document.Text = "# untouched draft";
        await vm.OpenFolderAsync(paths.Root.FullName);
        var folderItem = Assert.Single(vm.FileExplorerItems);
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
        Grid? header = null;
        TreeViewItem? folderRow = null;
        await UiTestHost.WaitForAsync(() => (folderRow = tree.GetRealizedContainers().OfType<TreeViewItem>()
            .SingleOrDefault(row => ReferenceEquals(row.DataContext, folderItem))) is not null &&
            (header = folderRow.GetVisualDescendants().OfType<Grid>().FirstOrDefault(grid =>
                grid.Name == "PART_Header" && ReferenceEquals(grid.TemplatedParent, folderRow))) is { Bounds.Height: > 0 });
        var measuredHeader = Assert.IsType<Grid>(header);
        Assert.True(folderRow!.Focus(NavigationMethod.Directional));

        var collapsed = await OpenMenuAsync();
        var relativeY = MenuOffset(collapsed);
        Press(TopLevel.GetTopLevel(collapsed)!, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !collapsed.IsOpen && folderRow.IsFocused);

        Press(window, Key.Right, PhysicalKey.ArrowRight);
        await UiTestHost.WaitForAsync(() => folderItem.ChildrenLoaded && folderRow.Bounds.Height > 150);
        Assert.True(folderRow.IsFocused);
        var expanded = await OpenMenuAsync();
        Assert.InRange(MenuOffset(expanded), relativeY - 2, relativeY + 2);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-folder-keyboard-menu-700.png", shell.ContentRoot)));

        var menuHost = TopLevel.GetTopLevel(expanded)!;
        var enabled = expanded.Items.OfType<MenuItem>().Where(item => item.IsEffectivelyEnabled).ToArray();
        var copy = Assert.Single(enabled, item => Equals(item.Header, "Copy Relative Path"));
        Press(menuHost, Key.Home, PhysicalKey.Home);
        for (var index = 0; index < Array.IndexOf(enabled, copy); index++)
        {
            Press(menuHost, Key.Down, PhysicalKey.ArrowDown);
        }
        Assert.True(copy.IsFocused);
        Press(menuHost, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !expanded.IsOpen && folderRow.IsFocused);
        Assert.Equal("scripts", await window.Clipboard!.TryGetTextAsync());
        Assert.Same(document, Assert.Single(vm.Documents));
        Assert.Equal("# untouched draft", document.Text);

        async Task<ContextMenu> OpenMenuAsync()
        {
            Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
            await UiTestHost.WaitForAsync(() => folderRow.ContextMenu is { IsOpen: true, Bounds.Height: > 0 });
            return folderRow.ContextMenu!;
        }

        int MenuOffset(ContextMenu menu) =>
            menu.PointToScreen(default).Y - measuredHeader.PointToScreen(new Point(0, measuredHeader.Bounds.Height)).Y;

        static void Press(TopLevel root, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            root.KeyPress(key, modifiers, physical, null);
            root.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaFact]
    public async Task KeyboardCopiesExactExplorerPathsWithoutOpeningAndRetiredRowsCannotCopyOrOpen()
    {
        using var paths = new WorkspacePaths();
        using var otherPaths = new WorkspacePaths();
        var folder = paths.Root.CreateSubdirectory("scripts");
        var file = Path.Combine(folder.FullName, "Z [east]'s draft.ps1");
        File.WriteAllText(file, "'on disk'");
        File.WriteAllText(Path.Combine(otherPaths.Root.FullName, "other.ps1"), "");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var clipboard = window.Clipboard!;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.SetSidebarPaneWidth(180);
        var document = Assert.Single(vm.Documents);
        document.Text = "# untouched draft";
        await vm.OpenFolderAsync(paths.Root.FullName);
        var directory = Assert.Single(vm.FileExplorerItems);
        await vm.ActivateFileExplorerItemAsync(directory);
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
        TreeViewItem? row = null;
        await UiTestHost.WaitForAsync(() => (row = tree.GetVisualDescendants().OfType<TreeViewItem>()
            .SingleOrDefault(candidate => candidate.DataContext is FileExplorerItemViewModel item && item.FullPath == file &&
                candidate.IsEffectivelyVisible && candidate.Bounds.Height > 0)) is not null);
        Assert.True(row!.Focus(NavigationMethod.Directional));
        var selection = vm.SelectedFileExplorerItem;

        foreach (var modifier in new[] { RawInputModifiers.Control, RawInputModifiers.Meta })
        {
            await clipboard.SetTextAsync("before");
            Press(window, Key.C, PhysicalKey.C, modifier | RawInputModifiers.Shift);
            Assert.Equal(file, await clipboard.TryGetTextAsync());
            Assert.Same(row, window.FocusManager!.GetFocusedElement());
            Assert.Same(selection, vm.SelectedFileExplorerItem);
        }

        var menu = await OpenMenuAsync(Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        var relative = FindAction(menu, "Copy Relative Path");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-keyboard-copy-700.png", shell.ContentRoot)));
        var menuHost = TopLevel.GetTopLevel(relative)!;
        var point = relative.TranslatePoint(new Point(relative.Bounds.Width / 2, relative.Bounds.Height / 2), menuHost)!.Value;
        menuHost.MouseDown(point, MouseButton.Left);
        menuHost.MouseUp(point, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => !menu.IsOpen);
        Assert.Equal(Path.Combine("scripts", Path.GetFileName(file)), await clipboard.TryGetTextAsync());
        Assert.Same(selection, vm.SelectedFileExplorerItem);
        Assert.Same(document, Assert.Single(vm.Documents));

        menu = await OpenMenuAsync(Key.Apps, PhysicalKey.ContextMenu, RawInputModifiers.None);
        var staleCopy = FindAction(menu, "Copy Path");
        var staleRelative = FindAction(menu, "Copy Relative Path");
        var staleOpen = FindAction(menu, "Open");
        await vm.OpenFolderAsync(otherPaths.Root.FullName);
        await clipboard.SetTextAsync("unmodified");
        foreach (var action in new[] { staleCopy, staleRelative, staleOpen })
        {
            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        Assert.Equal("unmodified", await clipboard.TryGetTextAsync());
        Assert.Same(document, Assert.Single(vm.Documents));
        Assert.Same(document, vm.SelectedDocument);
        Assert.Equal("# untouched draft", document.Text);
        Assert.True(document.IsDirty);

        async Task<ContextMenu> OpenMenuAsync(Key key, PhysicalKey physicalKey, RawInputModifiers modifiers)
        {
            Assert.True(row.Focus(NavigationMethod.Directional));
            window.KeyPress(key, modifiers, physicalKey, null);
            Assert.False(row.ContextMenu?.IsOpen ?? false);
            window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
            await UiTestHost.WaitForAsync(() => row.ContextMenu is { IsOpen: true } menu &&
                FindAction(menu, "Copy Relative Path").Bounds.Width > 0);
            return row.ContextMenu!;
        }

        static MenuItem FindAction(ContextMenu menu, string name) =>
            Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, name));

        static void Press(Window host, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers)
        {
            host.KeyPress(key, modifiers, physicalKey, null);
            host.KeyRelease(key, modifiers, physicalKey, null);
        }
    }

    [AvaloniaFact]
    public async Task ExplorerCopyTargetDoesNotFollowAReplacementRowWithTheSamePath()
    {
        using var paths = new WorkspacePaths();
        var folder = paths.Root.CreateSubdirectory("scripts");
        var file = Path.Combine(folder.FullName, "station.ps1");
        File.WriteAllText(file, "'first'");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(paths.Root.FullName);
        var directory = Assert.Single(vm.FileExplorerItems);
        await vm.ActivateFileExplorerItemAsync(directory);
        await UiTestHost.WaitForAsync(() => directory.ChildrenLoaded);
        var original = Assert.Single(directory.Children);
        var target = vm.CaptureExplorerRow(original);
        Assert.NotNull(target);
        Assert.True(target.Value.IsCurrent());

        directory.IsExpanded = false;
        Assert.False(target.Value.IsCurrent());
        directory.IsExpanded = true;
        File.Delete(file);
        await vm.RefreshFileExplorerCommand.ExecuteAsync(null);
        Assert.Empty(directory.Children);
        Assert.False(target.Value.IsCurrent());

        File.WriteAllText(file, "'replacement'");
        await vm.RefreshFileExplorerCommand.ExecuteAsync(null);
        if (!directory.IsExpanded)
        {
            await vm.ActivateFileExplorerItemAsync(directory);
        }
        await UiTestHost.WaitForAsync(() => directory.ChildrenLoaded);
        var replacement = Assert.Single(directory.Children);
        Assert.NotSame(original, replacement);
        Assert.False(target.Value.IsCurrent());
        var newTarget = vm.CaptureExplorerRow(replacement);
        Assert.NotNull(newTarget);
        Assert.True(newTarget.Value.IsCurrent());
        Assert.Equal(target.Value.RelativePath, newTarget.Value.RelativePath);
    }

    [AvaloniaFact]
    public async Task ShortcutRevealsAnOffscreenFileWithoutMovingEditorFocus()
    {
        using var paths = new WorkspacePaths();
        var scripts = paths.Root.CreateSubdirectory("scripts");
        var nested = scripts.CreateSubdirectory("nested");
        File.WriteAllText(Path.Combine(paths.Root.CreateSubdirectory("unrelated").FullName, "other.ps1"), "");
        File.WriteAllText(Path.Combine(scripts.CreateSubdirectory("sibling").FullName, "other.ps1"), "");
        for (var index = 0; index < 64; index++)
        {
            File.WriteAllText(Path.Combine(nested.FullName, $"file-{index:D2}.ps1"), "");
        }
        var targetPath = Path.Combine(nested.FullName, "zz-target.ps1");
        File.WriteAllText(targetPath, "'original'");
        var files = new GatedFileService(scripts.FullName);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(files));
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        await UiTestHost.WaitForAsync(() => vm.SelectedRunspace?.ProviderItems.Count > 0);
        await vm.OpenFolderAsync(paths.Root.FullName, token);
        await vm.OpenDocumentFromPathAsync(targetPath, token);
        var document = vm.SelectedDocument!;
        document.Text = "'unsaved'";
        var editor = UiTestHost.FindRequiredDescendant<DocumentAreaView>(shell.Window, "DocumentArea");
        await UiTestHost.WaitForAsync(editor.FocusActiveEditor);
        var focused = shell.Window.FocusManager!.GetFocusedElement();
        Assert.NotNull(focused);
        var scriptsItem = vm.FileExplorerItems.Single(item => item.Name == "scripts");
        Assert.Equal(FileExplorerLoadState.NotLoaded, scriptsItem.LoadState);
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(shell.Window, "SidebarExplorerTree");

        // Start a normal disclosure first. Reveal must await it rather than starting another listing.
        await vm.ActivateFileExplorerItemAsync(scriptsItem);
        vm.IsFileExplorerVisible = false;
        Task? reveal = null;
        try
        {
            await files.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            reveal = PressReveal(shell);
            Assert.False(reveal.IsCompleted);
            Assert.False(vm.IsFileExplorerVisible);
            Assert.Null(vm.SelectedFileExplorerItem);
        }
        finally
        {
            files.Release.TrySetResult();
            if (reveal is not null)
            {
                await reveal.WaitAsync(TimeSpan.FromSeconds(5), token);
            }
        }

        var target = Assert.IsType<FileExplorerItemViewModel>(vm.SelectedFileExplorerItem);
        Assert.Equal(targetPath, target.FullPath);
        Assert.True(target.IsDirty);
        Assert.Same(target, tree.SelectedItem);
        Assert.Equal("Revealed zz-target.ps1 in Explorer.", vm.StatusText);
        Assert.True(vm.IsFileExplorerVisible);
        Assert.True(scriptsItem.IsExpanded);
        Assert.True(scriptsItem.Children.Single(item => item.Name == "nested").IsExpanded);
        AssertUnloaded(vm.FileExplorerItems.Single(item => item.Name == "unrelated"));
        AssertUnloaded(scriptsItem.Children.Single(item => item.Name == "sibling"));
        Assert.Equal(new[] { paths.Root.FullName, scripts.FullName, nested.FullName }, files.EntryRequests);

        var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(tree);
        var scrollViewer = UiTestHost.FindRequiredDescendant<ScrollViewer>(tree);
        await UiTestHost.WaitForAsync(TargetIsInViewport);
        Assert.True(scrollViewer.Offset.Y > 0);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "explorer-reveal-active-file.png", shell.ContentRoot)));

        scrollViewer.Offset = default;
        await UiTestHost.WaitForAsync(() => !TargetIsInViewport());
        await PressReveal(shell, RawInputModifiers.Meta);
        await UiTestHost.WaitForAsync(TargetIsInViewport);
        Assert.Equal(new[] { paths.Root.FullName, scripts.FullName, nested.FullName }, files.EntryRequests);
        Assert.Same(document, vm.SelectedDocument);
        Assert.Equal("'unsaved'", document.Text);
        Assert.Equal(2, vm.Documents.Count);
        Assert.Same(focused, shell.Window.FocusManager.GetFocusedElement());
        Assert.True(editor.ActiveEditorHasFocus());

        var queuedScrollIsCurrent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.FileExplorerRevealRequested += SupersedeQueuedScroll;
        try
        {
            await PressReveal(shell);
            Assert.False(await queuedScrollIsCurrent.Task.WaitAsync(TimeSpan.FromSeconds(5), token));
            Assert.Same(target, tree.SelectedItem);
            Assert.Same(focused, shell.Window.FocusManager.GetFocusedElement());
            Assert.Equal("'unsaved'", document.Text);
        }
        finally
        {
            vm.FileExplorerRevealRequested -= SupersedeQueuedScroll;
        }

        void SupersedeQueuedScroll(FileExplorerItemViewModel item, Func<bool> isCurrent)
        {
            Assert.Same(target, item);
            Assert.True(isCurrent());
            // Even returning to the same item before Loaded must not revive the earlier scroll.
            tree.SelectedItem = scriptsItem;
            Assert.Same(scriptsItem, vm.SelectedFileExplorerItem);
            tree.SelectedItem = target;
            Assert.Same(target, vm.SelectedFileExplorerItem);
            Dispatcher.UIThread.Post(() => queuedScrollIsCurrent.TrySetResult(isCurrent()), DispatcherPriority.Loaded);
        }

        bool TargetIsInViewport()
        {
            var row = tree.GetVisualDescendants().OfType<TreeViewItem>().SingleOrDefault(item =>
                ReferenceEquals(item.DataContext, target) && item.IsEffectivelyVisible);
            return row is { IsSelected: true, Bounds.Height: > 0 } &&
                row.TranslatePoint(default, viewport) is { Y: >= -1 } top &&
                top.Y + row.Bounds.Height <= viewport.Bounds.Height + 1;
        }

        static void AssertUnloaded(FileExplorerItemViewModel item)
        {
            Assert.False(item.IsExpanded);
            Assert.Equal(FileExplorerLoadState.NotLoaded, item.LoadState);
            Assert.True(Assert.Single(item.Children).IsPlaceholder);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateRevealLeavesTheNewDocumentOrWorkspaceAlone(bool switchWorkspace)
    {
        using var paths = new WorkspacePaths();
        var workspace = paths.Root.CreateSubdirectory("workspace");
        var replacement = paths.Root.CreateSubdirectory("replacement");
        var scripts = workspace.CreateSubdirectory("scripts");
        var nested = scripts.CreateSubdirectory("nested");
        var originalPath = Path.Combine(nested.FullName, "original.ps1");
        var nextPath = Path.Combine((switchWorkspace ? replacement : workspace).FullName, "next.ps1");
        File.WriteAllText(originalPath, "'original'");
        File.WriteAllText(nextPath, "'next'");
        var files = new GatedFileService(scripts.FullName);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(files));
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        await UiTestHost.WaitForAsync(() => vm.SelectedRunspace?.ProviderItems.Count > 0);
        await vm.OpenFolderAsync(workspace.FullName, token);
        await vm.OpenDocumentFromPathAsync(originalPath, token);
        var editor = UiTestHost.FindRequiredDescendant<DocumentAreaView>(shell.Window, "DocumentArea");
        await UiTestHost.WaitForAsync(editor.FocusActiveEditor);
        var scriptsItem = vm.FileExplorerItems.Single(item => item.IsDirectory);
        vm.IsFileExplorerVisible = false;
        var stale = PressReveal(shell);
        try
        {
            await files.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            if (switchWorkspace)
            {
                await vm.OpenFolderAsync(replacement.FullName, token);
            }
            else
            {
                await vm.OpenDocumentFromPathAsync(nextPath, token);
            }

            vm.SelectedFileExplorerItem = Assert.Single(vm.FileExplorerItems, item => item.FullPath == nextPath);
            var status = vm.StatusText;
            var document = vm.SelectedDocument;
            files.Release.TrySetResult();
            await stale.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Equal(status, vm.StatusText);
            Assert.Equal(nextPath, vm.SelectedFileExplorerItem?.FullPath);
            Assert.Same(document, vm.SelectedDocument);
            Assert.Equal(switchWorkspace, vm.IsFileExplorerVisible);
            Assert.False(scriptsItem.IsExpanded);
            Assert.DoesNotContain(nested.FullName, files.EntryRequests);
        }
        finally
        {
            files.Release.TrySetResult();
            await stale.WaitAsync(TimeSpan.FromSeconds(5), token);
        }
    }

    [AvaloniaFact]
    public async Task LateRevealLeavesNewerTreeSelectionAloneAt180Dip()
    {
        using var paths = new WorkspacePaths();
        var scripts = paths.Root.CreateSubdirectory("scripts");
        var nested = scripts.CreateSubdirectory("nested");
        var tests = paths.Root.CreateSubdirectory("tests");
        var targetPath = Path.Combine(nested.FullName, "target.ps1");
        var firstPath = Path.Combine(tests.FullName, "alpha.ps1");
        var nextPath = Path.Combine(tests.FullName, "beta.ps1");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(targetPath, "'on disk'", token);
        await File.WriteAllTextAsync(firstPath, "", token);
        await File.WriteAllTextAsync(nextPath, "", token);
        var files = new GatedFileService(scripts.FullName);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(files));
        var window = shell.Window;
        var vm = shell.ViewModel;
        window.Width = 800;
        window.SetSidebarPaneWidth(180);
        await vm.OpenFolderAsync(paths.Root.FullName, token);
        await vm.OpenDocumentFromPathAsync(targetPath, token);
        var document = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
        document.Text = "'unsaved'";
        var sidebar = UiTestHost.FindRequiredDescendant<WorkbenchSidebarView>(window, "WorkbenchSidebar");
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(sidebar, "SidebarExplorerTree");
        var editor = UiTestHost.FindRequiredDescendant<DocumentAreaView>(window, "DocumentArea");
        var testsItem = Assert.Single(vm.FileExplorerItems, item => item.FullPath == tests.FullName);
        var scriptsItem = Assert.Single(vm.FileExplorerItems, item => item.FullPath == scripts.FullName);
        await vm.ActivateFileExplorerItemAsync(testsItem);
        await UiTestHost.WaitForAsync(() => sidebar.Bounds.Width == 180 && Row(firstPath) is not null && Row(nextPath) is not null);
        tree.SelectedItem = Row(firstPath)!.DataContext;
        await UiTestHost.WaitForAsync(() => vm.SelectedFileExplorerItem?.FullPath == firstPath);
        await UiTestHost.WaitForAsync(editor.FocusActiveEditor);
        Assert.Equal(FileExplorerLoadState.NotLoaded, scriptsItem.LoadState);
        var postedScroll = false;
        vm.FileExplorerRevealRequested += (_, _) => postedScroll = true;

        var reveal = PressReveal(shell);
        try
        {
            await files.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.False(reveal.IsCompleted);
            Assert.True(Row(firstPath)!.Focus(NavigationMethod.Directional));
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            window.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            await UiTestHost.WaitForAsync(() => Row(nextPath) is { IsSelected: true } && vm.SelectedFileExplorerItem?.FullPath == nextPath);
            var selection = vm.SelectedFileExplorerItem;
            var focus = window.FocusManager!.GetFocusedElement();
            var status = vm.StatusText;

            files.Release.TrySetResult();
            await reveal.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Same(selection, tree.SelectedItem);
            Assert.Same(selection, vm.SelectedFileExplorerItem);
            Assert.Same(focus, window.FocusManager.GetFocusedElement());
            Assert.Same(document, vm.SelectedDocument);
            Assert.True(document.IsDirty);
            Assert.Equal("'unsaved'", document.Text);
            Assert.Equal(status, vm.StatusText);
            Assert.False(postedScroll);
            Assert.False(scriptsItem.IsExpanded);
            Assert.DoesNotContain(nested.FullName, files.EntryRequests);
        }
        finally
        {
            files.Release.TrySetResult();
            await reveal.WaitAsync(TimeSpan.FromSeconds(5), token);
        }

        TreeViewItem? Row(string path) => tree.GetVisualDescendants().OfType<TreeViewItem>()
            .FirstOrDefault(row => row.DataContext is FileExplorerItemViewModel item && item.FullPath == path &&
                row.IsEffectivelyVisible && row.Bounds.Height > 0);
    }

    [AvaloniaFact]
    public async Task FileMenuExplainsWhyUntitledAndOutsideFilesCannotBeRevealed()
    {
        using var paths = new WorkspacePaths();
        var workspace = paths.Root.CreateSubdirectory("workspace");
        var outside = paths.Root.CreateSubdirectory("workspace-other");
        var outsidePath = Path.Combine(outside.FullName, "outside.ps1");
        File.WriteAllText(outsidePath, "'outside'");
        File.WriteAllText(Path.Combine(workspace.FullName, "inside.ps1"), "'inside'");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        await UiTestHost.WaitForAsync(() => vm.SelectedRunspace?.ProviderItems.Count > 0);
        await vm.OpenFolderAsync(workspace.FullName);
        var selection = Assert.Single(vm.FileExplorerItems);
        vm.SelectedFileExplorerItem = selection;
        vm.IsFileExplorerVisible = false;

        await ClickRevealMenuItemAsync();
        Assert.Contains("Save the untitled document", vm.StatusText, StringComparison.Ordinal);
        await vm.OpenDocumentFromPathAsync(outsidePath);
        await ClickRevealMenuItemAsync();
        Assert.Contains("outside the current workspace", vm.StatusText, StringComparison.Ordinal);
        Assert.False(vm.IsFileExplorerVisible);
        Assert.Equal(workspace.FullName, vm.WorkspaceFolderPath);
        Assert.Same(selection, vm.SelectedFileExplorerItem);
        Assert.Equal(outsidePath, vm.SelectedDocument?.SourcePath);

        async Task ClickRevealMenuItemAsync()
        {
            var menu = shell.Window.FindControl<MenuItem>("FileMenu")!;
            var item = shell.Window.FindControl<MenuItem>("RevealActiveFileMenuItem")!;
            Click(menu);
            await UiTestHost.WaitForAsync(() => menu.IsSubMenuOpen && item.IsEffectivelyVisible && item.Bounds.Width > 0);
            Click(item);
            await vm.RevealActiveFileInExplorerCommand.ExecutionTask!;
        }

        static void Click(Control control)
        {
            var root = TopLevel.GetTopLevel(control)!;
            var position = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
            root.MouseDown(position, MouseButton.Left);
            root.MouseUp(position, MouseButton.Left);
        }
    }

    private static Task PressReveal(UiShellHandle shell, RawInputModifiers modifier = RawInputModifiers.Control)
    {
        shell.Window.KeyPress(Key.R, modifier | RawInputModifiers.Shift, PhysicalKey.R, null);
        return Assert.IsAssignableFrom<Task>(shell.ViewModel.RevealActiveFileInExplorerCommand.ExecutionTask);
    }

    [AvaloniaFact]
    public async Task LatestFolderWinsAndOpenFailureLeavesTheWorkspaceUsable()
    {
        using var paths = new WorkspacePaths();
        var previous = paths.Root.CreateSubdirectory("previous");
        var next = paths.Root.CreateSubdirectory("next");
        var files = new GatedFileService(previous.FullName);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(files));
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        vm.IsFileExplorerVisible = false;
        var olderOpen = vm.OpenFolderAsync(previous.FullName, token);
        try
        {
            await files.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            await vm.OpenFolderAsync(next.FullName, token);
            Assert.Equal(next.FullName, vm.WorkspaceFolderPath);
            Assert.True(vm.IsFileExplorerVisible);
        }
        finally
        {
            files.Release.TrySetResult();
            await olderOpen;
        }
        Assert.Equal(next.FullName, vm.WorkspaceFolderPath);

        await vm.OpenFolderAsync(Path.Combine(paths.Root.FullName, "does-not-exist"), token);
        Assert.Equal(next.FullName, vm.WorkspaceFolderPath);
        Assert.StartsWith("Could not open folder", vm.StatusText, StringComparison.Ordinal);
        Assert.Empty(vm.FileExplorerItems);
    }

    [AvaloniaFact]
    public async Task SaveAsMakesAnEmptyFolderExpandableAndAddsToAnAlreadyExpandedFolder()
    {
        using var paths = new WorkspacePaths();
        var folder = paths.Root.CreateSubdirectory("scripts");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        await vm.OpenFolderAsync(paths.Root.FullName, token);
        var item = Assert.Single(vm.FileExplorerItems);
        Assert.False(item.HasChildren);
        Assert.Empty(item.Children);
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(shell.Window, "SidebarExplorerTree");

        var first = Path.Combine(folder.FullName, "alpha.ps1");
        vm.SelectedDocument!.Text = "'first'";
        await vm.SaveSelectedDocumentAsAsync(first, token);
        Assert.True(item.HasChildren);
        Assert.Equal(first, Assert.Single(item.Children).FullPath);
        Assert.Equal("'first'", await File.ReadAllTextAsync(first, token));

        ToggleButton? Chevron() => tree.GetVisualDescendants().OfType<ToggleButton>()
            .FirstOrDefault(toggle => toggle.IsEffectivelyVisible && toggle.Bounds.Width > 0 &&
                toggle.Name == "PART_ExpandCollapseChevron");
        await UiTestHost.WaitForAsync(() => Chevron() is not null);
        var chevron = Chevron()!;
        var center = new Point(chevron.Bounds.Width / 2, chevron.Bounds.Height / 2);
        var point = chevron.TranslatePoint(center, shell.Window)!.Value;
        shell.Window.MouseDown(point, MouseButton.Left);
        shell.Window.MouseUp(point, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => item.IsExpanded && IsFileVisible("alpha.ps1"));

        vm.NewDocumentCommand.Execute(null);
        var second = Path.Combine(folder.FullName, "beta.ps1");
        vm.SelectedDocument!.Text = "'second'";
        await vm.SaveSelectedDocumentAsAsync(second, token);
        await UiTestHost.WaitForAsync(() => IsFileVisible("beta.ps1"));
        Assert.True(item.IsExpanded);
        Assert.Same(item, Assert.Single(vm.FileExplorerItems));
        Assert.Equal(new[] { first, second }, item.Children.Select(child => child.FullPath));

        bool IsFileVisible(string name) => tree.GetVisualDescendants()
            .OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text == name);
    }

    [AvaloniaFact]
    public async Task EmptyWorkspaceOffersKeyboardNewScriptAndRevealsTheNewFileAt180Dip()
    {
        using var paths = new WorkspacePaths();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = 800;
        window.Height = 700;
        window.SetSidebarPaneWidth(180);
        var sidebar = UiTestHost.FindRequiredDescendant<WorkbenchSidebarView>(window, "WorkbenchSidebar");
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(sidebar, "SidebarExplorerTree");
        var empty = sidebar.FindControl<StackPanel>("ExplorerEmptyState")!;
        var draft = Assert.Single(vm.Documents);
        draft.Text = "'keep this unsaved draft'";
        var token = TestContext.Current.CancellationToken;
        await vm.OpenFolderAsync(paths.Root.FullName, token);
        await UiTestHost.WaitForAsync(() => sidebar.Bounds.Width == 180 && empty.IsEffectivelyVisible);
        Assert.Empty(vm.FileExplorerItems);
        Assert.Same(draft, vm.SelectedDocument);

        var action = Assert.IsType<Button>(sidebar.FindControl<Button>("ExplorerNewRootScriptButton"));
        Assert.True(action.IsEffectivelyVisible);
        Assert.True(action.IsEffectivelyEnabled);
        var previous = sidebar.FindControl<Button>("ExplorerCollapseButton")!;
        Assert.True(previous.Focus(NavigationMethod.Tab));
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        await UiTestHost.WaitForAsync(() => action.IsFocused);
        var bounds = new Rect(action.TranslatePoint(default, sidebar)!.Value, action.Bounds.Size);
        Assert.True(bounds.Width >= 22 && new Rect(sidebar.Bounds.Size).Contains(bounds));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-root-new-script-empty-180.png", shell.ContentRoot)));

        var dialog = await OpenRootScriptDialogAsync(window, action);
        Assert.Equal(paths.Root.FullName, dialog.FindControl<TextBlock>("TargetFolder")!.Text);
        dialog.FindControl<TextBox>("ScriptName")!.Text = "first script";
        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible);

        var path = Path.Combine(paths.Root.FullName, "first script.ps1");
        Assert.Equal(0L, new FileInfo(path).Length);
        Assert.Equal(2, vm.Documents.Count);
        Assert.True(draft.IsDirty);
        Assert.Equal("'keep this unsaved draft'", draft.Text);
        var document = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
        Assert.Equal(path, document.SourcePath);
        Assert.False(document.IsDirty);
        Assert.Empty(document.Text);
        var item = Assert.Single(vm.FileExplorerItems);
        Assert.Equal(path, item.FullPath);
        Assert.Empty(item.Children);
        Assert.Same(item, vm.SelectedFileExplorerItem);
        await UiTestHost.WaitForAsync(() => !empty.IsEffectivelyVisible && ReferenceEquals(tree.SelectedItem, item) &&
            tree.GetVisualDescendants().OfType<TreeViewItem>().Any(row => ReferenceEquals(row.DataContext, item) &&
                row.IsSelected && row.IsEffectivelyVisible && row.Bounds.Height > 0));
        Assert.True(action.IsEffectivelyVisible);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-root-new-script-revealed-180.png", shell.ContentRoot)));
    }

    [AvaloniaFact]
    public async Task RootNewScriptRejectsRetiredWorkspaceLinkedRootAndExistingFiles()
    {
        using var paths = new WorkspacePaths();
        using var other = new WorkspacePaths();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var token = TestContext.Current.CancellationToken;
        var vm = shell.ViewModel;
        var sidebar = UiTestHost.FindRequiredDescendant<WorkbenchSidebarView>(shell.Window, "WorkbenchSidebar");
        var action = Assert.IsType<Button>(sidebar.FindControl<Button>("ExplorerNewRootScriptButton"));
        Assert.False(action.IsEffectivelyVisible);
        await vm.OpenFolderAsync(paths.Root.FullName, token);
        await UiTestHost.WaitForAsync(() => action.IsEffectivelyVisible && action.Bounds.Width > 0);
        Assert.True(action.Focus(NavigationMethod.Tab));
        var stale = await OpenRootScriptDialogAsync(shell.Window, action);
        await vm.OpenFolderAsync(other.Root.FullName, token);
        await vm.OpenFolderAsync(paths.Root.FullName, token);
        await RejectAsync(stale, "must-not-create", "folder changed");
        Assert.Empty(paths.Root.EnumerateFileSystemInfos());
        Assert.Empty(other.Root.EnumerateFileSystemInfos());

        Assert.True(action.Focus(NavigationMethod.Tab));
        var conflict = await OpenRootScriptDialogAsync(shell.Window, action);
        var existing = Path.Combine(paths.Root.FullName, "existing.ps1");
        await File.WriteAllTextAsync(existing, "do not overwrite", token);
        await RejectAsync(conflict, "existing", "Could not create");
        Assert.Equal("do not overwrite", await File.ReadAllTextAsync(existing, token));
        Assert.Single(vm.Documents);

        if (!OperatingSystem.IsWindows())
        {
            var link = Path.Combine(paths.Root.FullName, "linked-root");
            Directory.CreateSymbolicLink(link, other.Root.FullName);
            await vm.OpenFolderAsync(link, token);
            Assert.True(action.Focus(NavigationMethod.Tab));
            var linked = await OpenRootScriptDialogAsync(shell.Window, action);
            await RejectAsync(linked, "must-not-escape", "unlinked workspace folder");
            Assert.Empty(other.Root.EnumerateFileSystemInfos());
        }

        static async Task RejectAsync(ExplorerNewScriptWindow dialog, string name, string message)
        {
            dialog.FindControl<TextBox>("ScriptName")!.Text = name;
            dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            var error = dialog.FindControl<TextBlock>("CreateError")!;
            await UiTestHost.WaitForAsync(() => error.IsEffectivelyVisible && error.Text?.Contains(message, StringComparison.Ordinal) == true);
            dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible);
        }
    }

    private static async Task<ExplorerNewScriptWindow> OpenRootScriptDialogAsync(Window window, Button action)
    {
        Assert.True(action.IsFocused);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<ExplorerNewScriptWindow>()
            .Any(dialog => dialog.FindControl<TextBox>("ScriptName")?.IsFocused == true));
        return Assert.Single(window.OwnedWindows.OfType<ExplorerNewScriptWindow>());
    }

    [AvaloniaFact]
    public async Task NewScriptFolderMenuAtMinimumWidthCancelsRejectsConflictsAndCreatesCleanTab()
    {
        using var paths = new WorkspacePaths();
        var scripts = paths.Root.CreateSubdirectory("scripts");
        var other = paths.Root.CreateSubdirectory("other");
        using var outside = new WorkspacePaths();
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(Path.Combine(paths.Root.FullName, "linked"), outside.Root.FullName);
        }
        var collision = Path.Combine(other.FullName, "existing.ps1");
        var openPath = Path.Combine(other.FullName, "open.ps1");
        File.WriteAllText(collision, "do not overwrite");
        File.WriteAllText(openPath, "draft baseline");
        var files = new GatedFileService();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(files));
        var vm = shell.ViewModel;
        var window = shell.Window;
        var sidebar = UiTestHost.FindRequiredDescendant<WorkbenchSidebarView>(window, "WorkbenchSidebar");
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(sidebar, "SidebarExplorerTree");
        window.Width = 800;
        window.Height = 700;
        window.SetSidebarPaneWidth(180);
        var token = TestContext.Current.CancellationToken;
        await vm.OpenFolderAsync(paths.Root.FullName, token);
        await vm.OpenDocumentFromPathAsync(openPath, token);
        var draft = vm.SelectedDocument!;
        draft.Text = "unsaved draft";
        File.Delete(openPath);
        var count = vm.Documents.Count;
        var emptyFolder = vm.FileExplorerItems.Single(item => item.Name == "scripts");
        var otherFolder = vm.FileExplorerItems.Single(item => item.Name == "other");
        await UiTestHost.WaitForAsync(() => sidebar.Bounds.Width == 180);
        Assert.False(emptyFolder.HasChildren);

        var canceled = await OpenMenuAsync(emptyFolder);
        Name(canceled).Text = "canceled";
        await CancelAsync(canceled);
        Assert.Empty(scripts.EnumerateFileSystemInfos());

        var conflict = await OpenMenuAsync(otherFolder);
        await RejectAsync(conflict, "../escape", "portable filename");
        Assert.False(File.Exists(Path.Combine(paths.Root.FullName, "escape.ps1")));
        await RejectAsync(conflict, "open.ps1", "already open");
        await RejectAsync(conflict, "existing.ps1", "Could not create");
        Assert.False(File.Exists(openPath));
        Assert.Equal("do not overwrite", File.ReadAllText(collision));
        await CancelAsync(conflict);
        Assert.Same(draft, vm.SelectedDocument);
        Assert.Equal(count, vm.Documents.Count);

        if (!OperatingSystem.IsWindows())
        {
            var linked = await OpenMenuAsync(vm.FileExplorerItems.Single(item => item.Name == "linked"));
            await RejectAsync(linked, "must-not-escape", "unlinked workspace folder");
            await CancelAsync(linked);
            Assert.Empty(outside.Root.EnumerateFileSystemInfos());
        }

        var create = await OpenMenuAsync(emptyFolder);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(create, "explorer-new-script-modal.png", shell.ContentRoot)));
        var target = UiTestHost.FindRequiredDescendant<TextBlock>(create, "TargetFolder");
        var displayedFolder = string.Concat(Assert.Single(target.TextLayout.TextLines).TextRuns
            .OfType<ShapedTextRun>().Select(run => run.Text.ToString()));
        Assert.EndsWith("scripts", displayedFolder);
        Name(create).Text = "hello";
        Click(create, UiTestHost.FindRequiredDescendant<Button>(create, "CreateScriptButton"));
        await UiTestHost.WaitForAsync(() => !create.IsVisible);
        var file = Path.Combine(scripts.FullName, "hello.ps1");
        Assert.Equal(string.Empty, await File.ReadAllTextAsync(file, token));
        Assert.Equal(file, vm.SelectedDocument!.SourcePath);
        Assert.False(vm.SelectedDocument.IsDirty);
        Assert.Equal(count + 1, vm.Documents.Count);
        Assert.True(draft.IsDirty);
        Assert.Equal("unsaved draft", draft.Text);
        Assert.True(emptyFolder.HasChildren);
        Assert.True(emptyFolder.IsExpanded);
        var createdItem = Assert.Single(emptyFolder.Children);
        Assert.Equal(file, createdItem.FullPath);
        Assert.Same(createdItem, vm.SelectedFileExplorerItem);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(tree.SelectedItem, createdItem) &&
            tree.GetVisualDescendants().OfType<TreeViewItem>().Any(row => ReferenceEquals(row.DataContext, createdItem) &&
                row.IsSelected && row.IsEffectivelyVisible && row.Bounds.Height > 0));
        Assert.DoesNotContain(scripts.FullName, files.EntryRequests);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-new-script-revealed-180.png", shell.ContentRoot)));

        var stale = await OpenMenuAsync(emptyFolder);
        await vm.OpenFolderAsync(outside.Root.FullName, token);
        await RejectAsync(stale, "must-not-create", "folder changed");
        await CancelAsync(stale);
        Assert.False(File.Exists(Path.Combine(scripts.FullName, "must-not-create.ps1")));

        async Task<ExplorerNewScriptWindow> OpenMenuAsync(FileExplorerItemViewModel folder)
        {
            TreeViewItem? Row() => tree.GetVisualDescendants().OfType<TreeViewItem>()
                .FirstOrDefault(row => ReferenceEquals(row.DataContext, folder) && row.IsEffectivelyVisible && row.Bounds.Width > 0);
            await UiTestHost.WaitForAsync(() => Row() is not null);
            var row = Row()!;
            var label = row.GetVisualDescendants().OfType<TextBlock>()
                .First(text => text.Classes.Contains("explorer-item-name"));
            Click(window, label, MouseButton.Right);
            MenuItem? Action() => row.ContextMenu?.Items.OfType<MenuItem>()
                .FirstOrDefault(option => Equals(option.Header, "New Script…") && option.Bounds.Width > 0);
            await UiTestHost.WaitForAsync(() => row.ContextMenu?.IsOpen == true && Action() is not null);
            var action = Action()!;
            Click(TopLevel.GetTopLevel(action)!, action);
            var dialog = Assert.Single(window.OwnedWindows.OfType<ExplorerNewScriptWindow>());
            await UiTestHost.WaitForAsync(() => Name(dialog).IsFocused && Name(dialog).Bounds.Width > 0);
            return dialog;
        }

        static TextBox Name(ExplorerNewScriptWindow dialog) => UiTestHost.FindRequiredDescendant<TextBox>(dialog, "ScriptName");

        static async Task CancelAsync(ExplorerNewScriptWindow dialog)
        {
            dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible);
        }

        static async Task RejectAsync(ExplorerNewScriptWindow dialog, string name, string message)
        {
            var input = Name(dialog);
            Assert.True(input.IsFocused);
            input.Text = name;
            var error = UiTestHost.FindRequiredDescendant<TextBlock>(dialog, "CreateError");
            // Editing hides the previous error and can move the buttons before the next layout pass.
            dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await UiTestHost.WaitForAsync(() => input.IsFocused && error.IsVisible &&
                error.Text?.Contains(message, StringComparison.Ordinal) == true);
        }

        static void Click(TopLevel host, Control control, MouseButton button = MouseButton.Left)
        {
            var center = new Point(control.Bounds.Width / 2, control.Bounds.Height / 2);
            var point = control.TranslatePoint(center, host)!.Value;
            host.MouseDown(point, button);
            host.MouseUp(point, button);
        }
    }

    [AvaloniaFact]
    public async Task NewFolderFromRootAndKeyboardRowMenuRevealsTheFolderWithoutOpeningATab()
    {
        using var paths = new WorkspacePaths();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        window.Width = 800;
        window.Height = 700;
        window.SetSidebarPaneWidth(180);
        var sidebar = UiTestHost.FindRequiredDescendant<WorkbenchSidebarView>(window, "WorkbenchSidebar");
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(sidebar, "SidebarExplorerTree");
        var action = sidebar.FindControl<Button>("ExplorerNewRootFolderButton")!;
        var newScript = sidebar.FindControl<Button>("ExplorerNewRootScriptButton")!;
        var draft = Assert.Single(vm.Documents);
        draft.Text = "'keep this draft'";
        await vm.OpenFolderAsync(paths.Root.FullName, TestContext.Current.CancellationToken);
        await UiTestHost.WaitForAsync(() => sidebar.Bounds.Width == 180 && action.IsEffectivelyVisible && action.Bounds.Width > 0);
        Assert.Empty(vm.FileExplorerItems);
        Assert.True(newScript.Focus(NavigationMethod.Tab));
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => action.IsFocused);
        var bounds = new Rect(action.TranslatePoint(default, sidebar)!.Value, action.Bounds.Size);
        Assert.True(bounds.Width >= 22 && new Rect(sidebar.Bounds.Size).Contains(bounds));

        var dialog = await OpenRootScriptDialogAsync(window, action);
        Assert.Equal("New Folder", dialog.Title);
        Assert.Equal(paths.Root.FullName, dialog.FindControl<TextBlock>("TargetFolder")!.Text);
        var name = dialog.FindControl<TextBox>("ScriptName")!;
        name.Text = "../escape";
        Press(dialog, Key.Enter, PhysicalKey.Enter);
        var error = dialog.FindControl<TextBlock>("CreateError")!;
        await UiTestHost.WaitForAsync(() => name.IsFocused && error.IsVisible && error.Text!.Contains("portable folder name"));
        Assert.Empty(paths.Root.EnumerateFileSystemInfos());
        name.Text = "Examples";
        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible);
        var parent = Assert.Single(vm.FileExplorerItems);
        Assert.True(Directory.Exists(parent.FullPath));
        Assert.Equal("Examples", parent.Name);
        Assert.False(parent.HasChildren);
        Assert.Same(parent, vm.SelectedFileExplorerItem);

        TreeViewItem? row = null;
        await UiTestHost.WaitForAsync(() => (row = FindRow(parent)) is { Bounds.Height: > 0 });
        Assert.True(row!.Focus(NavigationMethod.Directional));
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => row.ContextMenu is { IsOpen: true, Bounds.Height: > 0 });
        var menu = row.ContextMenu!;
        var menuHost = TopLevel.GetTopLevel(menu)!;
        var enabled = menu.Items.OfType<MenuItem>().Where(item => item.IsEffectivelyEnabled).ToArray();
        var newFolder = Assert.Single(enabled, item => Equals(item.Header, "New Folder…"));
        Press(menuHost, Key.Home, PhysicalKey.Home);
        for (var i = 0; i < Array.IndexOf(enabled, newFolder); i++)
        {
            Press(menuHost, Key.Down, PhysicalKey.ArrowDown);
        }
        Assert.True(newFolder.IsFocused);
        menuHost.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<ExplorerNewScriptWindow>()
            .Any(candidate => candidate.FindControl<TextBox>("ScriptName")?.IsFocused == true));
        var nested = Assert.Single(window.OwnedWindows.OfType<ExplorerNewScriptWindow>());
        Assert.Equal(parent.FullPath, nested.FindControl<TextBlock>("TargetFolder")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(nested, "explorer-new-folder-modal.png", shell.ContentRoot)));
        nested.FindControl<TextBox>("ScriptName")!.Text = "Reports";
        nested.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => !nested.IsVisible);

        var child = Assert.Single(parent.Children);
        Assert.Equal(Path.Combine(parent.FullPath, "Reports"), child.FullPath);
        Assert.True(Directory.Exists(child.FullPath));
        Assert.True(parent.HasChildren);
        Assert.True(parent.IsExpanded);
        Assert.Same(child, vm.SelectedFileExplorerItem);
        Assert.Same(draft, Assert.Single(vm.Documents));
        Assert.Same(draft, vm.SelectedDocument);
        Assert.True(draft.IsDirty);
        Assert.Equal("'keep this draft'", draft.Text);
        await UiTestHost.WaitForAsync(() => FindRow(child) is { IsSelected: true, Bounds.Height: > 0 });
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-new-folder-revealed-180.png", shell.ContentRoot)));

        var retired = Assert.IsType<Func<string?, Task<string?>>>(vm.CaptureNewExplorerEntry(child, isDirectory: true));
        using var other = new WorkspacePaths();
        await vm.OpenFolderAsync(other.Root.FullName, TestContext.Current.CancellationToken);
        Assert.Contains("folder changed", await retired("stale"));
        Assert.Empty(other.Root.EnumerateFileSystemInfos());
        Assert.Empty(Directory.EnumerateFileSystemEntries(child.FullPath));

        TreeViewItem? FindRow(FileExplorerItemViewModel item) => tree.GetVisualDescendants().OfType<TreeViewItem>()
            .FirstOrDefault(candidate => ReferenceEquals(candidate.DataContext, item) && candidate.IsEffectivelyVisible);

        static void Press(TopLevel host, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            host.KeyPress(key, modifiers, physical, null);
            host.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewFolderMergesAnOldListingAndRespectsLaterSelection(bool changeSelection)
    {
        using var paths = new WorkspacePaths();
        var parent = paths.Root.CreateSubdirectory("scripts");
        parent.CreateSubdirectory("z");
        File.WriteAllText(Path.Combine(parent.FullName, "old.ps1"), "on disk");
        var other = paths.Root.CreateSubdirectory("other");
        var files = new GatedFileService(parent.FullName, snapshotBeforeRelease: true);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(files));
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        await vm.OpenFolderAsync(paths.Root.FullName, token);
        var parentItem = vm.FileExplorerItems.Single(item => item.FullPath == parent.FullName);
        var otherItem = vm.FileExplorerItems.Single(item => item.FullPath == other.FullName);
        vm.SelectedFileExplorerItem = parentItem;
        parentItem.IsExpanded = true;
        var create = Assert.IsType<Func<string?, Task<string?>>>(vm.CaptureNewExplorerEntry(parentItem, isDirectory: true));
        try
        {
            await files.Started.Task.WaitAsync(token);
            var pending = create("a");
            await UiTestHost.WaitForAsync(() => Directory.Exists(Path.Combine(parent.FullName, "a")));
            Assert.False(pending.IsCompleted);
            if (changeSelection)
            {
                vm.SelectedFileExplorerItem = otherItem;
            }
            files.Release.SetResult();
            Assert.Null(await pending);
            Assert.Equal(new[] { "a", "z", "old.ps1" }, parentItem.Children.Select(item => item.Name).ToArray());
            Assert.Same(changeSelection ? otherItem : parentItem.Children[0], vm.SelectedFileExplorerItem);
            Assert.Single(files.EntryRequests, path => path == parent.FullName);
        }
        finally
        {
            files.Release.TrySetResult();
        }
    }

    private sealed class WorkspacePaths : IDisposable
    {
        public DirectoryInfo Root { get; } = Directory.CreateTempSubdirectory("psa-workspace-ui-");
        public void Dispose() => Root.Delete(recursive: true);
    }

    private sealed class GatedFileService(string? delayedPath = null, bool snapshotBeforeRelease = false) : IWorkspaceFileService
    {
        private readonly WorkspaceFileService _inner = new();
        public ConcurrentQueue<string> EntryRequests { get; } = new();
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string directoryPath, CancellationToken cancellationToken = default)
        {
            EntryRequests.Enqueue(directoryPath);
            if (directoryPath == delayedPath)
            {
                var snapshot = snapshotBeforeRelease ? await _inner.GetEntriesAsync(directoryPath, cancellationToken) : null;
                Started.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
                if (snapshot is not null)
                {
                    return snapshot;
                }
            }
            return await _inner.GetEntriesAsync(directoryPath, cancellationToken);
        }

        public Task<string> ReadAllTextAsync(string filePath, CancellationToken cancellationToken = default) =>
            _inner.ReadAllTextAsync(filePath, cancellationToken);

        public Task WriteAllTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            _inner.WriteAllTextAsync(filePath, content, cancellationToken);

        public Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string filePath, string expectedText, string content,
            CancellationToken cancellationToken = default) => _inner.WriteExistingTextIfUnchangedAsync(filePath, expectedText, content, cancellationToken);

        public Task CreateNewTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            _inner.CreateNewTextAsync(filePath, content, cancellationToken);

        public Task CreateNewDirectoryAsync(string workspaceRoot, IReadOnlyList<string> parentSegments, string name,
            CancellationToken cancellationToken = default) =>
            _inner.CreateNewDirectoryAsync(workspaceRoot, parentSegments, name, cancellationToken);
    }
}
