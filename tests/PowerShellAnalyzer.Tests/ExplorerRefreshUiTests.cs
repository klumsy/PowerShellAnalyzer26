using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerRefreshUiTests
{
    [AvaloniaFact]
    public async Task AutoRefreshUsesNativeChangesWithoutMovingTheEditorOrReadingUnopenedBranches()
    {
        using var paths = new WorkspacePaths();
        var root = paths.Root;
        var scripts = root.CreateSubdirectory("scripts");
        var unopened = root.CreateSubdirectory("unopened");
        var keptPath = Write(scripts, "keep.ps1");
        var oldPath = Write(scripts, "old-name.ps1");
        var removedPath = Write(root, "remove.ps1");
        Write(unopened, "not-browsed.ps1");
        var files = new ControlledListings { UseNativeWatches = true };
        await using var shell = await LaunchAsync(files);
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = 800;
        window.Height = 700;
        await vm.OpenFolderAsync(root.FullName);
        await vm.OpenDocumentFromPathAsync(keptPath);
        var document = vm.SelectedDocument!;
        document.Text = "'unsaved text stays'";
        await vm.RevealActiveFileInExplorerCommand.ExecuteAsync(null);
        var kept = Assert.IsType<FileExplorerItemViewModel>(vm.SelectedFileExplorerItem);
        var branch = Item(vm.FileExplorerItems, scripts.FullName);
        Assert.False(vm.AutoRefreshFileExplorer);
        var menu = window.FindControl<MenuItem>("FileMenu")!;
        var setting = window.FindControl<MenuItem>("AutoRefreshExplorerMenuItem")!;
        Click(window, menu);
        await UiTestHost.WaitForAsync(() => menu.IsSubMenuOpen && setting.Bounds.Height > 0);
        Click(TopLevel.GetTopLevel(setting)!, setting);
        await UiTestHost.WaitForAsync(() => vm.AutoRefreshFileExplorer && files.Watches.Count == 2);
        Assert.True(setting.IsChecked);
        Click(window, menu);
        await UiTestHost.WaitForAsync(() => menu.IsSubMenuOpen && setting.Bounds.Height > 0);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(TopLevel.GetTopLevel(setting)!,
            "explorer-auto-refresh-setting.png", shell.ContentRoot)));
        Press(TopLevel.GetTopLevel(setting)!, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !menu.IsSubMenuOpen);
        var editor = Find<DocumentAreaView>(window, "DocumentArea");
        Assert.True(editor.FocusActiveEditor());
        var focus = window.FocusManager!.GetFocusedElement();
        const string status = "Editor status retained";
        vm.StatusText = status;
        files.Requests.Clear();

        var added = Write(root, "new-entry.ps1");
        var renamed = Path.Combine(scripts.FullName, "renamed.ps1");
        File.Move(oldPath, renamed);
        File.Delete(removedPath);
        await UiTestHost.WaitForAsync(() => files.NativeWatchSignals > 0 && vm.FileExplorerItems.Any(item => item.FullPath == added) &&
            !vm.FileExplorerItems.Any(item => item.FullPath == removedPath) && branch.Children.Any(item => item.FullPath == renamed) &&
            !branch.Children.Any(item => item.FullPath == oldPath));
        Assert.Same(branch, Item(vm.FileExplorerItems, scripts.FullName));
        Assert.True(branch.IsExpanded);
        Assert.Same(kept, vm.SelectedFileExplorerItem);
        Assert.True(kept.IsDirty);
        Assert.Same(document, vm.SelectedDocument);
        Assert.Equal("'unsaved text stays'", document.Text);
        Assert.Equal(status, vm.StatusText);
        Assert.Same(focus, window.FocusManager.GetFocusedElement());
        Assert.DoesNotContain(files.Requests, read => read.Path == unopened.FullName);
        Assert.All(files.Requests, read => Assert.False(read.OnUiThread));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-auto-refresh-800.png", shell.ContentRoot)));
    }

    [AvaloniaFact]
    public async Task AutoRefreshCannotRemoveTheRowPublishedByANewerSaveAs()
    {
        using var paths = new WorkspacePaths();
        Write(paths.Root, "source.ps1");
        var files = new ControlledListings();
        await using var shell = await LaunchAsync(files);
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        await vm.OpenFolderAsync(paths.Root.FullName, token);
        var destination = Path.Combine(paths.Root.FullName, "saved-draft.ps1");
        var doc = vm.SelectedDocument!;
        doc.Text = "'saved from the editor'";
        var gate = files.PauseNext(paths.Root.FullName);
        vm.AutoRefreshFileExplorer = true;
        try
        {
            await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            await vm.SaveSelectedDocumentAsAsync(destination, token);
            var row = Item(vm.FileExplorerItems, destination);
            var replaced = false;
            vm.FileExplorerItems.CollectionChanged += (_, _) => replaced |= !vm.FileExplorerItems.Contains(row);
            var status = vm.StatusText;
            gate.Release.TrySetResult();
            await UiTestHost.WaitForAsync(() => files.Requests.Count(read => read.Path == paths.Root.FullName) >= 3);
            Assert.False(replaced);
            Assert.Same(row, Item(vm.FileExplorerItems, destination));
            Assert.Equal(status, vm.StatusText);
            Assert.Same(doc, vm.SelectedDocument);
            Assert.False(doc.IsDirty);
            Assert.Equal("'saved from the editor'", await File.ReadAllTextAsync(destination, token));
        }
        finally
        {
            gate.Release.TrySetResult();
        }
    }

    [AvaloniaFact]
    public async Task AutoRefreshRetiresDelayedListingsAndRestartsAfterShowingTheExplorer()
    {
        using var paths = new WorkspacePaths();
        using var other = new WorkspacePaths();
        var original = Write(paths.Root, "original.ps1");
        var replacement = Write(other.Root, "replacement.ps1");
        var token = TestContext.Current.CancellationToken;
        var files = new ControlledListings();
        await using var shell = await LaunchAsync(files);
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(paths.Root.FullName, token);
        var gate = files.PauseNext(paths.Root.FullName);
        vm.AutoRefreshFileExplorer = true;
        try
        {
            await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            var retired = Assert.Single(files.Watches);
            await vm.OpenFolderAsync(other.Root.FullName, token);
            await UiTestHost.WaitForAsync(() => retired.Disposed && files.Watches.Count == 2);
            Assert.True(gate.Token.IsCancellationRequested);
            gate.Release.TrySetResult();
            retired.Signal();
            var current = Assert.Single(files.Watches, watch => watch.Path == other.Root.FullName);
            Assert.Equal(replacement, Assert.Single(vm.FileExplorerItems).FullPath);
            Assert.DoesNotContain(vm.FileExplorerItems, item => item.FullPath == original);

            var hiddenGate = files.PauseNext(other.Root.FullName);
            try
            {
                var newPath = Write(other.Root, "added-while-watching.ps1");
                current.Signal();
                await hiddenGate.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
                vm.IsFileExplorerVisible = false;
                await UiTestHost.WaitForAsync(() => current.Disposed);
                Assert.True(hiddenGate.Token.IsCancellationRequested);
                hiddenGate.Release.TrySetResult();
                current.Signal();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Assert.Equal(replacement, Assert.Single(vm.FileExplorerItems).FullPath);
                vm.IsFileExplorerVisible = true;
                await UiTestHost.WaitForAsync(() => vm.FileExplorerItems.Any(item => item.FullPath == newPath));
                Assert.True(vm.AutoRefreshFileExplorer);
                Assert.Equal(3, files.Watches.Count);
                Assert.DoesNotContain(vm.FileExplorerItems, item => item.FullPath == original);
            }
            finally
            {
                hiddenGate.Release.TrySetResult();
            }
        }
        finally
        {
            gate.Release.TrySetResult();
        }
    }

    [AvaloniaFact]
    public async Task PointerRefreshUpdatesRootAndKnownBranchesWithoutMovingSelectionOrEditorFocus()
    {
        using var paths = new WorkspacePaths();
        var root = paths.Root;
        var scripts = root.CreateSubdirectory("scripts");
        var nested = scripts.CreateSubdirectory("nested");
        var cached = scripts.CreateSubdirectory("cached");
        var untouched = scripts.CreateSubdirectory("untouched");
        var empty = root.CreateSubdirectory("new-scripts");
        var keptPath = Write(nested, "keep.ps1");
        var removedPath = Write(nested, "remove.ps1");
        Write(cached, "old.ps1");
        Write(untouched, "untouched.ps1");
        var oldRoot = Write(root, "old-root.ps1");

        var files = new ControlledListings();
        await using var shell = await LaunchAsync(files);
        var window = shell.Window;
        var vm = shell.ViewModel;
        var tree = Find<TreeView>(window, "SidebarExplorerTree");
        var refresh = Find<Button>(window, "ExplorerRefreshButton");
        var collapse = Find<Button>(window, "ExplorerCollapseButton");
        var editor = Find<DocumentAreaView>(window, "DocumentArea");
        Assert.False(refresh.IsEffectivelyEnabled);

        await vm.OpenFolderAsync(root.FullName);
        await vm.OpenDocumentFromPathAsync(removedPath);
        var detachedDocument = vm.SelectedDocument!;
        detachedDocument.Text = "'unsaved after deletion'";
        await vm.OpenDocumentFromPathAsync(keptPath);
        var selectedDocument = vm.SelectedDocument!;
        selectedDocument.Text = "'unsaved but still on disk'";
        var documents = vm.Documents.ToArray();
        await vm.RevealActiveFileInExplorerCommand.ExecuteAsync(null);
        var selection = Assert.IsType<FileExplorerItemViewModel>(vm.SelectedFileExplorerItem);
        var scriptsItem = Item(vm.FileExplorerItems, scripts.FullName);
        var nestedItem = Item(scriptsItem.Children, nested.FullName);
        var cachedItem = Item(scriptsItem.Children, cached.FullName);
        var emptyItem = Item(vm.FileExplorerItems, empty.FullName);
        await vm.ActivateFileExplorerItemAsync(cachedItem);
        await UiTestHost.WaitForAsync(() => cachedItem.ChildrenLoaded && SelectedRow() is not null);
        cachedItem.IsExpanded = false;
        Assert.True(editor.FocusActiveEditor());
        var focused = window.FocusManager!.GetFocusedElement();
        var selectedRow = SelectedRow();
        Assert.True(refresh.IsEffectivelyEnabled);

        File.Delete(oldRoot);
        File.Delete(removedPath);
        var newRoot = Write(root, "new-root.ps1");
        var newNested = Write(nested, "add.ps1");
        var newCached = Write(cached, "add.ps1");
        Write(empty, "now-present.ps1");
        files.Requests.Clear();
        Click(window, refresh);
        await CurrentRefresh(vm);

        Assert.Equal("Refreshed Explorer.", vm.StatusText);
        Assert.Equal(new[] { empty.FullName, scripts.FullName, newRoot }, vm.FileExplorerItems.Select(item => item.FullPath));
        Assert.Equal(new[] { newNested, keptPath }, nestedItem.Children.Select(item => item.FullPath));
        Assert.Same(scriptsItem, Item(vm.FileExplorerItems, scripts.FullName));
        Assert.Same(nestedItem, Item(scriptsItem.Children, nested.FullName));
        Assert.True(scriptsItem.IsExpanded);
        Assert.True(nestedItem.IsExpanded);
        Assert.False(cachedItem.IsExpanded);
        Assert.Equal(newCached, cachedItem.Children[0].FullPath);
        Assert.Same(emptyItem, Item(vm.FileExplorerItems, empty.FullName));
        Assert.True(emptyItem.HasChildren);
        Assert.False(emptyItem.IsExpanded);
        Assert.True(Assert.Single(emptyItem.Children).IsPlaceholder);
        Assert.Equal(FileExplorerLoadState.NotLoaded, Item(scriptsItem.Children, untouched.FullName).LoadState);
        Assert.Equal(new[] { root.FullName, scripts.FullName, cached.FullName, nested.FullName }, files.Requests.Select(read => read.Path));
        Assert.All(files.Requests, read => Assert.False(read.OnUiThread));
        Assert.Same(selection, vm.SelectedFileExplorerItem);
        Assert.Same(selection, tree.SelectedItem);
        Assert.Same(selectedRow, SelectedRow());
        Assert.True(selection.IsDirty);
        Assert.Equal(documents, vm.Documents.ToArray());
        Assert.Same(selectedDocument, vm.SelectedDocument);
        Assert.Equal("'unsaved but still on disk'", selectedDocument.Text);
        Assert.Equal("'unsaved after deletion'", detachedDocument.Text);
        Assert.Same(focused, window.FocusManager.GetFocusedElement());
        Assert.True(editor.ActiveEditorHasFocus());

        var sidebar = Find<WorkbenchSidebarView>(window, "WorkbenchSidebar");
        var header = refresh.GetVisualAncestors().OfType<Border>().First();
        var pathLabel = Find<TextBlock>(window, "ExplorerWorkspacePath");
        var headerHeight = header.Bounds.Height;
        foreach (var width in new[] { 1440, 800 })
        {
            window.Width = width;
            if (width == 800)
            {
                window.SetSidebarPaneWidth(180);
            }
            await UiTestHost.WaitForAsync(() => window.Bounds.Width == width && (width != 800 || sidebar.Bounds.Width == 180));
            var refreshBounds = Bounds(refresh, header);
            var collapseBounds = Bounds(collapse, header);
            Assert.Equal(headerHeight, header.Bounds.Height);
            Assert.InRange(Math.Abs(refreshBounds.Top - collapseBounds.Top), 0, 0.5);
            Assert.InRange(refreshBounds.Width, 22, 28);
            Assert.InRange(refreshBounds.Height, 22, 28);
            Assert.InRange(collapseBounds.Left - refreshBounds.Right, 0, 4);
            Assert.True(collapseBounds.Right <= header.Bounds.Width);
            Assert.True(Bounds(pathLabel, header).Top >= refreshBounds.Bottom);
            Assert.Equal("Refresh Explorer", AutomationProperties.GetName(refresh));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, $"explorer-refresh-{width}.png", shell.ContentRoot)));
        }

        TreeViewItem? SelectedRow() => tree.GetVisualDescendants().OfType<TreeViewItem>()
            .SingleOrDefault(row => row.IsSelected && ReferenceEquals(row.DataContext, selection));
    }

    [AvaloniaFact]
    public async Task CollapseAllFoldersFitsAndKeepsDirtyEditorAndLoadedBranches()
    {
        using var paths = new WorkspacePaths();
        var scripts = paths.Root.CreateSubdirectory("scripts");
        var library = scripts.CreateSubdirectory("library");
        var tests = paths.Root.CreateSubdirectory("tests");
        var fixtures = tests.CreateSubdirectory("fixtures");
        var unopened = paths.Root.CreateSubdirectory("unopened");
        var keepPath = Write(library, "keep.ps1");
        var fixturePath = Write(fixtures, "fixture.ps1");
        Write(unopened, "unopened.ps1");

        var files = new ControlledListings();
        await using var shell = await LaunchAsync(files);
        var window = shell.Window;
        var vm = shell.ViewModel;
        var sidebar = Find<WorkbenchSidebarView>(window, "WorkbenchSidebar");
        var tree = Find<TreeView>(sidebar, "SidebarExplorerTree");
        var editor = Find<DocumentAreaView>(window, "DocumentArea");
        var collapseAll = Find<Button>(sidebar, "ExplorerCollapseAllFoldersButton");
        var quickOpen = Find<Button>(sidebar, "ExplorerQuickOpenButton");
        var refresh = Find<Button>(sidebar, "ExplorerRefreshButton");
        var hide = Find<Button>(sidebar, "ExplorerCollapseButton");

        await vm.OpenFolderAsync(paths.Root.FullName);
        await vm.OpenDocumentFromPathAsync(keepPath);
        var document = vm.SelectedDocument!;
        document.Text = "'unsaved Explorer draft'";
        await vm.RevealActiveFileInExplorerCommand.ExecuteAsync(null);

        var scriptsItem = Item(vm.FileExplorerItems, scripts.FullName);
        var libraryItem = Item(scriptsItem.Children, library.FullName);
        var keep = Item(libraryItem.Children, keepPath);
        var testsItem = Item(vm.FileExplorerItems, tests.FullName);
        var unopenedItem = Item(vm.FileExplorerItems, unopened.FullName);
        await vm.ActivateFileExplorerItemAsync(testsItem);
        await UiTestHost.WaitForAsync(() => testsItem.ChildrenLoaded);
        var fixturesItem = Item(testsItem.Children, fixtures.FullName);
        await vm.ActivateFileExplorerItemAsync(fixturesItem);
        await UiTestHost.WaitForAsync(() => fixturesItem.ChildrenLoaded && ReferenceEquals(tree.SelectedItem, keep));
        var fixture = Item(fixturesItem.Children, fixturePath);
        var folders = new[] { scriptsItem, libraryItem, testsItem, fixturesItem };
        Assert.All(folders, folder => Assert.True(folder.IsExpanded));
        Assert.True(keep.IsDirty);

        window.Width = 800;
        window.Height = 700;
        window.SetSidebarPaneWidth(180);
        await UiTestHost.WaitForAsync(() => sidebar.Bounds.Width == 180 && collapseAll.Bounds.Width > 0 &&
            collapseAll.IsEffectivelyEnabled);
        var header = refresh.GetVisualAncestors().OfType<Border>().First();
        var priorRight = 0d;
        foreach (var button in new[] { quickOpen, collapseAll, refresh, hide })
        {
            var bounds = Bounds(button, header);
            Assert.True(button.IsEffectivelyVisible);
            Assert.InRange(bounds.Width, 22, 28);
            Assert.InRange(bounds.Left, priorRight, header.Bounds.Width);
            Assert.InRange(bounds.Right, bounds.Left, header.Bounds.Width);
            priorRight = bounds.Right;
        }
        Assert.Equal("Collapse all folders", AutomationProperties.GetName(collapseAll));

        Assert.True(editor.FocusActiveEditor());
        var editorFocus = window.FocusManager!.GetFocusedElement();
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-collapse-all-expanded-180.png", shell.ContentRoot)));
        files.Requests.Clear();
        Click(window, collapseAll);
        await AssertCollapsedAsync();
        Assert.Same(editorFocus, window.FocusManager.GetFocusedElement());
        Assert.True(editor.ActiveEditorHasFocus());

        // Reopening uses the existing child objects and does not reopen their descendants automatically.
        await vm.ActivateFileExplorerItemAsync(testsItem);
        Assert.False(fixturesItem.IsExpanded);
        await vm.ActivateFileExplorerItemAsync(fixturesItem);
        await vm.RevealActiveFileInExplorerCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(tree.SelectedItem, keep) &&
            folders.All(folder => folder.IsExpanded));
        Assert.True(refresh.Focus());
        Press(window, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.True(collapseAll.IsFocused);
        Press(window, Key.Space, PhysicalKey.Space);
        await AssertCollapsedAsync();
        Assert.True(collapseAll.IsFocused);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-collapse-all-180.png", shell.ContentRoot)));

        async Task AssertCollapsedAsync()
        {
            await UiTestHost.WaitForAsync(() => folders.All(folder => !folder.IsExpanded) &&
                ReferenceEquals(tree.SelectedItem, scriptsItem) &&
                tree.GetVisualDescendants().OfType<TreeViewItem>().Any(row => row.IsEffectivelyVisible &&
                    row.IsSelected && ReferenceEquals(row.DataContext, scriptsItem)) &&
                tree.GetVisualDescendants().OfType<TreeViewItem>().Where(row => row.IsEffectivelyVisible)
                    .All(row => row.DataContext is FileExplorerItemViewModel item && vm.FileExplorerItems.Contains(item)));
            Assert.True(vm.IsFileExplorerVisible && tree.IsEffectivelyVisible);
            Assert.Same(scriptsItem, vm.SelectedFileExplorerItem);
            Assert.Same(keep, Item(libraryItem.Children, keepPath));
            Assert.Same(fixture, Item(fixturesItem.Children, fixturePath));
            Assert.All(folders, folder => Assert.True(folder.ChildrenLoaded));
            Assert.Equal(FileExplorerLoadState.NotLoaded, unopenedItem.LoadState);
            Assert.Empty(files.Requests);
            Assert.Same(document, vm.SelectedDocument);
            Assert.True(document.IsDirty && keep.IsDirty);
            Assert.Equal("'unsaved Explorer draft'", document.Text);
        }
    }

    [AvaloniaFact]
    public async Task KeyboardAndMenusRefreshEmptyAndPopulatedWorkspacesAndClearDeletedSelection()
    {
        using var paths = new WorkspacePaths();
        await using var shell = await LaunchAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(paths.Root.FullName);
        var refresh = Find<Button>(window, "ExplorerRefreshButton");
        var collapse = Find<Button>(window, "ExplorerCollapseButton");
        var tree = Find<TreeView>(window, "SidebarExplorerTree");
        await UiTestHost.WaitForAsync(() => refresh.IsEffectivelyEnabled && collapse.Bounds.Width > 0);
        Assert.Empty(vm.FileExplorerItems);

        var selectedPath = Write(paths.Root, "selected.ps1");
        Assert.True(collapse.Focus());
        Press(window, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.True(refresh.IsFocused);
        Press(window, Key.Enter, PhysicalKey.Enter);
        var keyboard = CurrentRefresh(vm);
        await keyboard;
        var item = Assert.Single(vm.FileExplorerItems);
        Assert.Equal(selectedPath, item.FullPath);
        Assert.True(refresh.IsFocused);
        vm.SelectedFileExplorerItem = item;
        await UiTestHost.WaitForAsync(() => tree.GetVisualDescendants().OfType<TreeViewItem>().Any(row => row.IsSelected));

        var row = tree.GetVisualDescendants().OfType<TreeViewItem>().Single(candidate => candidate.IsSelected);
        var label = row.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("explorer-item-name"));
        var contextPath = Write(paths.Root, "context.ps1");
        Click(window, label, MouseButton.Right);
        await UiTestHost.WaitForAsync(() => row.ContextMenu is { IsOpen: true } menu &&
            menu.Items.OfType<MenuItem>().Any(option => Equals(option.Header, "Refresh Explorer") && option.Bounds.Width > 0));
        var contextAction = row.ContextMenu!.Items.OfType<MenuItem>().Single(option => Equals(option.Header, "Refresh Explorer"));
        Click(TopLevel.GetTopLevel(contextAction)!, contextAction);
        await CurrentRefresh(vm, keyboard);
        Assert.Equal(contextPath, vm.FileExplorerItems[0].FullPath);
        Assert.Same(item, vm.SelectedFileExplorerItem);

        var editor = Find<DocumentAreaView>(window, "DocumentArea");
        Assert.True(editor.FocusActiveEditor());
        var selectedDocument = vm.SelectedDocument;
        File.Delete(selectedPath);
        await Shortcut(shell, RawInputModifiers.Meta);
        Assert.True(editor.ActiveEditorHasFocus());
        Assert.Same(selectedDocument, vm.SelectedDocument);
        Assert.Null(vm.SelectedFileExplorerItem);
        Assert.Null(tree.SelectedItem);

        File.Delete(contextPath);
        var fileMenu = window.FindControl<MenuItem>("FileMenu")!;
        var menuAction = window.FindControl<MenuItem>("RefreshExplorerMenuItem")!;
        var previous = CurrentRefresh(vm);
        Click(window, fileMenu);
        await UiTestHost.WaitForAsync(() => menuAction.IsEffectivelyVisible && menuAction.Bounds.Width > 0);
        Click(TopLevel.GetTopLevel(menuAction)!, menuAction);
        await CurrentRefresh(vm, previous);
        Assert.Empty(vm.FileExplorerItems);
        Assert.Equal(paths.Root.FullName, vm.WorkspaceFolderPath);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OlderRefreshCannotOverwriteNewerRefreshOrWorkspace(bool switchWorkspace)
    {
        using var paths = new WorkspacePaths();
        var older = paths.Root.CreateSubdirectory("older");
        var replacement = paths.Root.CreateSubdirectory("replacement");
        var original = Write(older, "original.ps1");
        var replacementFile = Write(replacement, "replacement.ps1");
        var files = new ControlledListings();
        await using var shell = await LaunchAsync(files);
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(older.FullName);
        var editor = Find<DocumentAreaView>(shell.Window, "DocumentArea");
        Assert.True(editor.FocusActiveEditor());
        var gate = files.PauseNext(older.FullName);
        var stale = Shortcut(shell, RawInputModifiers.Control);
        try
        {
            await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(stale.IsCompleted);
            Assert.True(editor.ActiveEditorHasFocus());
            File.Delete(original);
            var latest = Write(older, "updated.ps1");
            if (switchWorkspace)
            {
                await vm.OpenFolderAsync(replacement.FullName);
                Assert.Equal(replacement.FullName, vm.WorkspaceFolderPath);
                Assert.Equal(replacementFile, Assert.Single(vm.FileExplorerItems).FullPath);
            }
            else
            {
                await Shortcut(shell, RawInputModifiers.Meta);
                Assert.Equal(older.FullName, vm.WorkspaceFolderPath);
                Assert.Equal(latest, Assert.Single(vm.FileExplorerItems).FullPath);
            }

            var current = Assert.Single(vm.FileExplorerItems);
            vm.SelectedFileExplorerItem = current;
            var status = vm.StatusText;
            gate.Release.TrySetResult();
            await stale.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Same(current, Assert.Single(vm.FileExplorerItems));
            Assert.Same(current, vm.SelectedFileExplorerItem);
            Assert.Equal(status, vm.StatusText);
            Assert.True(editor.ActiveEditorHasFocus());
        }
        finally
        {
            gate.Release.TrySetResult();
            await stale.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
    }

    [AvaloniaFact]
    public async Task DisposingWorkspaceCancelsAnOutstandingRefreshAndIgnoresItsResult()
    {
        using var paths = new WorkspacePaths();
        Write(paths.Root, "keep.ps1");
        var files = new ControlledListings();
        await using var shell = await LaunchAsync(files);
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(paths.Root.FullName);
        var keep = Assert.Single(vm.FileExplorerItems);
        Write(paths.Root, "late.ps1");
        var gate = files.PauseNext(paths.Root.FullName);
        var refresh = vm.RefreshFileExplorerCommand.ExecuteAsync(null);
        var token = TestContext.Current.CancellationToken;
        try
        {
            await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            await vm.DisposeAsync();
            Assert.True(gate.Token.IsCancellationRequested);
        }
        finally
        {
            gate.Release.TrySetResult();
            await refresh.WaitAsync(TimeSpan.FromSeconds(5), token);
        }
        Assert.Same(keep, Assert.Single(vm.FileExplorerItems));
    }

    [AvaloniaFact]
    public async Task RefreshSupersedesPendingDisclosureAndRevealOfADeletedFile()
    {
        using var paths = new WorkspacePaths();
        var nested = paths.Root.CreateSubdirectory("nested");
        var removed = Write(nested, "removed.ps1");
        var files = new ControlledListings();
        await using var shell = await LaunchAsync(files);
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(paths.Root.FullName);
        await vm.OpenDocumentFromPathAsync(removed);
        var directory = Assert.Single(vm.FileExplorerItems);
        var gate = files.PauseNext(nested.FullName);
        await vm.ActivateFileExplorerItemAsync(directory);
        var reveal = vm.RevealActiveFileInExplorerCommand.ExecuteAsync(null);
        try
        {
            await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal(FileExplorerLoadState.Loading, directory.LoadState);
            File.Delete(removed);
            var added = Write(nested, "new.ps1");
            await vm.RefreshFileExplorerCommand.ExecuteAsync(null);
            Assert.Equal(added, Assert.Single(directory.Children).FullPath);
            Assert.True(directory.IsExpanded);

            gate.Release.TrySetResult();
            await reveal.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal(added, Assert.Single(directory.Children).FullPath);
            Assert.Equal(FileExplorerLoadState.Loaded, directory.LoadState);
            Assert.Null(vm.SelectedFileExplorerItem);
            Assert.Equal(removed, vm.SelectedDocument!.SourcePath);
            Assert.Equal("Refreshed Explorer.", vm.StatusText);
        }
        finally
        {
            gate.Release.TrySetResult();
            await reveal.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
    }

    [AvaloniaFact]
    public async Task FailedRootRefreshKeepsTreeAndCanBeRetriedAfterTheFolderReturns()
    {
        using var paths = new WorkspacePaths();
        var workspace = paths.Root.CreateSubdirectory("workspace").FullName;
        var moved = Path.Combine(paths.Root.FullName, "moved");
        Write(new DirectoryInfo(workspace), "keep.ps1");
        await using var shell = await LaunchAsync();
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(workspace);
        var item = Assert.Single(vm.FileExplorerItems);
        vm.SelectedFileExplorerItem = item;
        Directory.Move(workspace, moved);
        await vm.RefreshFileExplorerCommand.ExecuteAsync(null);
        Assert.StartsWith("Could not refresh Explorer:", vm.StatusText, StringComparison.Ordinal);
        Assert.Same(item, Assert.Single(vm.FileExplorerItems));
        Assert.Same(item, vm.SelectedFileExplorerItem);
        Directory.Move(moved, workspace);
        var added = Write(new DirectoryInfo(workspace), "new.ps1");
        await vm.RefreshFileExplorerCommand.ExecuteAsync(null);
        Assert.Equal(added, vm.FileExplorerItems[1].FullPath);
        Assert.Same(item, vm.SelectedFileExplorerItem);
    }

    [AvaloniaFact]
    public async Task RefreshKeepsUnreadableCachedRowsAndAnExpandedFolderCanBecomeEmptyAndRefill()
    {
        using var paths = new WorkspacePaths();
        var first = paths.Root.CreateSubdirectory("first");
        var second = paths.Root.CreateSubdirectory("second");
        var cachedPath = Write(first, "cached.ps1");
        var disappearing = Write(second, "disappearing.ps1");
        var files = new ControlledListings();
        await using var shell = await LaunchAsync(files);
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(paths.Root.FullName);
        var firstItem = Item(vm.FileExplorerItems, first.FullName);
        var secondItem = Item(vm.FileExplorerItems, second.FullName);
        await vm.ActivateFileExplorerItemAsync(firstItem);
        await vm.ActivateFileExplorerItemAsync(secondItem);
        await UiTestHost.WaitForAsync(() => firstItem.ChildrenLoaded && secondItem.ChildrenLoaded);
        var cached = Assert.Single(firstItem.Children);
        vm.SelectedFileExplorerItem = cached;

        File.Delete(cachedPath);
        File.Delete(disappearing);
        files.UnreadablePath = first.FullName;
        await vm.RefreshFileExplorerCommand.ExecuteAsync(null);
        Assert.Contains("one folder could not be read", vm.StatusText, StringComparison.Ordinal);
        Assert.Same(cached, Assert.Single(firstItem.Children));
        Assert.Same(cached, vm.SelectedFileExplorerItem);
        Assert.True(firstItem.IsExpanded);
        Assert.True(secondItem.IsExpanded);
        Assert.Empty(secondItem.Children);
        Assert.False(secondItem.HasChildren);

        files.UnreadablePath = null;
        var appeared = Write(second, "appeared.ps1");
        await vm.RefreshFileExplorerCommand.ExecuteAsync(null);
        Assert.Equal("Refreshed Explorer.", vm.StatusText);
        Assert.Empty(firstItem.Children);
        Assert.Null(vm.SelectedFileExplorerItem);
        Assert.True(secondItem.IsExpanded);
        Assert.True(secondItem.HasChildren);
        Assert.Equal(appeared, Assert.Single(secondItem.Children).FullPath);
    }

    private static async Task<UiShellHandle> LaunchAsync(ControlledListings? files = null)
    {
        var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: files is null ? null :
            services => services.AddSingleton<IWorkspaceFileService>(files));
        try
        {
            await UiTestHost.WaitForAsync(() => shell.ViewModel.SelectedRunspace?.ProviderItems.Count > 0);
            return shell;
        }
        catch
        {
            await shell.DisposeAsync();
            throw;
        }
    }

    private static Task Shortcut(UiShellHandle shell, RawInputModifiers modifier)
    {
        var previous = shell.ViewModel.RefreshFileExplorerCommand.ExecutionTask;
        Press(shell.Window, Key.R, PhysicalKey.R, modifier);
        return CurrentRefresh(shell.ViewModel, previous);
    }

    private static Task CurrentRefresh(MainWindowViewModel viewModel, Task? previous = null)
    {
        var refresh = Assert.IsAssignableFrom<Task>(viewModel.RefreshFileExplorerCommand.ExecutionTask);
        Assert.NotSame(previous, refresh);
        return refresh;
    }

    private static string Write(DirectoryInfo directory, string name)
    {
        var file = Path.Combine(directory.FullName, name);
        File.WriteAllText(file, $"# {name}\n");
        return file;
    }

    private static FileExplorerItemViewModel Item(IEnumerable<FileExplorerItemViewModel> items, string path) =>
        Assert.Single(items, item => item.FullPath == path);

    private static T Find<T>(Visual root, string name) where T : Control => UiTestHost.FindRequiredDescendant<T>(root, name);

    private static Rect Bounds(Control control, Visual root) => new(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);

    private static void Click(TopLevel root, Control control, MouseButton button = MouseButton.Left)
    {
        var point = Bounds(control, root).Center;
        root.MouseDown(point, button);
        root.MouseUp(point, button);
    }

    private static void Press(TopLevel root, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        root.KeyPress(key, modifiers, physicalKey, null);
        root.KeyRelease(key, modifiers, physicalKey, null);
    }

    private sealed class WorkspacePaths : IDisposable
    {
        public DirectoryInfo Root { get; } = Directory.CreateTempSubdirectory("psa-explorer-refresh-");
        public void Dispose() => Root.Delete(recursive: true);
    }

    private sealed record ListingGate(string Directory)
    {
        public CancellationToken Token { get; set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ControlledListings : IWorkspaceFileService
    {
        private readonly WorkspaceFileService _inner = new();
        private ListingGate? _gate;
        private int _nativeWatchSignals;
        public ConcurrentQueue<(string Path, bool OnUiThread)> Requests { get; } = new();
        public ConcurrentQueue<TestWatch> Watches { get; } = new();
        public bool UseNativeWatches { get; init; }
        public int NativeWatchSignals => Volatile.Read(ref _nativeWatchSignals);
        public string? UnreadablePath { get; set; }

        public async Task<IDisposable?> WatchDirectoryEntriesAsync(string workspaceRoot, string directoryPath,
            Action changed, CancellationToken cancellationToken = default)
        {
            var native = UseNativeWatches
                ? await _inner.WatchDirectoryEntriesAsync(workspaceRoot, directoryPath, () =>
                {
                    Interlocked.Increment(ref _nativeWatchSignals);
                    changed();
                }, cancellationToken) : null;
            if (UseNativeWatches && native is null)
            {
                return null;
            }
            var watch = new TestWatch(directoryPath, changed, native);
            Watches.Enqueue(watch);
            return watch;
        }

        public ListingGate PauseNext(string path)
        {
            var gate = new ListingGate(path);
            Volatile.Write(ref _gate, gate);
            return gate;
        }

        public async Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string directoryPath, CancellationToken cancellationToken = default)
        {
            Requests.Enqueue((directoryPath, Dispatcher.UIThread.CheckAccess()));
            if (directoryPath == UnreadablePath)
            {
                throw new UnauthorizedAccessException("Test folder access denied.");
            }

            if (Volatile.Read(ref _gate) is { } gate && gate.Directory == directoryPath &&
                ReferenceEquals(Interlocked.CompareExchange(ref _gate, null, gate), gate))
            {
                var snapshot = await _inner.GetEntriesAsync(directoryPath, cancellationToken);
                gate.Token = cancellationToken;
                gate.Started.TrySetResult();
                await gate.Release.Task; // Simulate an IO provider that returns a stale result even after cancellation.
                return snapshot;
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
    }

    private sealed class TestWatch(string path, Action changed, IDisposable? native) : IDisposable
    {
        private volatile bool _disposed;
        public string Path { get; } = path;
        public bool Disposed => _disposed;

        public void Signal() => changed();

        public void Dispose()
        {
            native?.Dispose();
            _disposed = true;
        }
    }
}
