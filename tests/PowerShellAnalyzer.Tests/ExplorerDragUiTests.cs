using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerDragUiTests
{
    [AvaloniaFact]
    public async Task DragMovesAMixedSelectionTogetherWithoutReplacingTheStagedCopy()
    {
        using var root = new DragWorkspace();
        var archive = root.Folder("Archive");
        var intake = root.Folder("Intake");
        var surveys = root.Folder("Surveys");
        var survey = await root.WriteAsync("Surveys/North.ps1", "# north on disk\n");
        var notes = await root.WriteAsync("West Notes.ps1", "# west on disk\n");
        var clipboard = await root.WriteAsync("Template.ps1", "# already staged\n");
        var conflict = await root.WriteAsync("Archive/West Notes.ps1", "# leave me alone\n");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.SetSidebarPaneWidth(180);
        var token = TestContext.Current.CancellationToken;
        await vm.OpenFolderAsync(root.Path, token);
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
        var plans = vm.FileExplorerItems.Single(item => item.FullPath == surveys);
        plans.IsExpanded = true;
        await vm.OpenDocumentFromPathAsync(survey, token);
        var draft = vm.SelectedDocument!;
        draft.Text = "# unsaved north draft\n";
        vm.FollowActiveFileInExplorer = true;
        await UiTestHost.WaitForAsync(() => vm.SelectedFileExplorerItem?.FullPath == survey);
        Assert.True(vm.StageExplorerTransfer(vm.FileExplorerItems.Single(item => item.FullPath == clipboard), cut: false));
        var area = UiTestHost.FindRequiredDescendant<DocumentAreaView>(window, "DocumentArea");
        var hint = UiTestHost.FindRequiredDescendant<Border>(window, "EditorExternalDropHint");
        var heading = UiTestHost.FindRequiredDescendant<TextBlock>(window, "ExplorerHeading");
        var sourceRow = await RowAsync(window, surveys);
        var archiveRow = await RowAsync(window, archive);
        await SelectAsync();

        var origin = Position(window, sourceRow);
        window.MouseMove(origin);
        Assert.Contains(sourceRow, ((Visual)window.InputHitTest(origin)!).GetSelfAndVisualAncestors());
        Assert.Equal(3, tree.SelectedItems.Count);
        window.MouseDown(origin, MouseButton.Left);
        Assert.Equal(3, tree.SelectedItems.Count);
        window.MouseMove(Position(window, area), RawInputModifiers.LeftMouseButton);
        Assert.True(sourceRow.Classes.Contains("explorer-drag-source"));
        Assert.False(hint.IsVisible);
        EndDrag(window, area);
        Assert.Equal(3, tree.SelectedItems.Count);

        BeginDrag(window, sourceRow, archiveRow);
        Assert.True(archiveRow.Classes.Contains("explorer-drop-target"));
        EndDrag(window, archiveRow);
        await UiTestHost.WaitForAsync(() => vm.StatusText.Contains("Nothing was moved", StringComparison.Ordinal));
        Assert.True(File.Exists(survey) && File.Exists(notes));
        Assert.Equal("# leave me alone\n", await File.ReadAllTextAsync(conflict, token));

        var intakeRow = await RowAsync(window, intake);
        await SelectAsync();
        BeginDrag(window, sourceRow, intakeRow);
        Assert.True(intakeRow.Classes.Contains("explorer-drop-target"));
        tree.SelectedItems.Remove(sourceRow.DataContext!);
        tree.SelectedItems.Add(sourceRow.DataContext!);
        EndDrag(window, intakeRow);
        Assert.Empty(Directory.EnumerateFileSystemEntries(intake));

        await SelectAsync();
        BeginDrag(window, sourceRow, intakeRow);
        Assert.True(intakeRow.Classes.Contains("explorer-drop-target"));
        EndDrag(window, intakeRow);
        var moved = System.IO.Path.Combine(intake, "Surveys", "North.ps1");
        await UiTestHost.WaitForAsync(() => !vm.IsExplorerTransferRunning && !intakeRow.Classes.Contains("explorer-drop-target"));
        Assert.StartsWith("Moved 2 items to Intake.", vm.StatusText);
        Assert.Equal(moved, draft.SourcePath);
        Assert.False(File.Exists(survey) || File.Exists(notes));
        Assert.Equal("# north on disk\n", await File.ReadAllTextAsync(moved, token));
        Assert.Equal("# west on disk\n", await File.ReadAllTextAsync(System.IO.Path.Combine(intake, "West Notes.ps1"), token));
        Assert.Equal("# leave me alone\n", await File.ReadAllTextAsync(conflict, token));
        Assert.Same(draft, vm.SelectedDocument);
        Assert.True(draft.IsDirty);
        Assert.Equal("# unsaved north draft\n", draft.Text);
        Assert.Equal("Template.ps1", vm.ExplorerTransferName);
        Assert.False(vm.HasExplorerCut);
        await UiTestHost.CaptureAsync(window, "explorer-drag-selection-moved.png", shell.ContentRoot);

        async Task SelectAsync()
        {
            tree.SelectedItems.Clear();
            tree.SelectedItems.Add(sourceRow.DataContext!);
            tree.SelectedItems.Add((await RowAsync(window, survey)).DataContext!);
            tree.SelectedItems.Add((await RowAsync(window, notes)).DataContext!);
            await UiTestHost.WaitForAsync(() => heading.Text == "3 selected" && tree.SelectedItems.Count == 3);
        }
    }

    [AvaloniaFact]
    public async Task CancelingAnInFlightDropKeepsCompletedMovesAndAnIndependentCut()
    {
        using var root = new DragWorkspace();
        var archive = root.Folder("Archive");
        var first = await root.WriteAsync("A.ps1", "# first\n");
        var second = await root.WriteAsync("B.ps1", "# second\n");
        var staged = await root.WriteAsync("Staged.ps1", "# staged\n");
        var service = new ExplorerTransferUiTests.GatedEntryMove("B.ps1");
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(service));
        var (window, vm) = (shell.Window, shell.ViewModel);
        await vm.OpenFolderAsync(root.Path, TestContext.Current.CancellationToken);
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
        var origin = await RowAsync(window, first);
        var other = await RowAsync(window, second);
        var target = await RowAsync(window, archive);
        Assert.True(vm.StageExplorerTransfer(vm.FileExplorerItems.Single(item => item.FullPath == staged), cut: true));
        Assert.True(origin.FindAncestorOfType<TreeViewItem>()!.Focus());
        tree.SelectedItems.Clear();
        tree.SelectedItems.Add(origin.DataContext!);
        tree.SelectedItems.Add(other.DataContext!);
        var heading = UiTestHost.FindRequiredDescendant<TextBlock>(window, "ExplorerHeading");
        await UiTestHost.WaitForAsync(() => heading.Text == "2 selected");
        BeginDrag(window, origin, target);
        Assert.True(target.Classes.Contains("explorer-drop-target"));
        EndDrag(window, target);
        try
        {
            await UiTestHost.WaitForAsync(() => service.Started.Task.IsCompletedSuccessfully);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await UiTestHost.WaitForAsync(() => service.Canceled.Task.IsCompletedSuccessfully && !vm.IsExplorerTransferRunning);
        }
        finally { service.Finish.TrySetResult(); }
        Assert.False(File.Exists(first));
        Assert.Equal("# first\n", await File.ReadAllTextAsync(System.IO.Path.Combine(archive, "A.ps1"), TestContext.Current.CancellationToken));
        Assert.True(File.Exists(second) && File.Exists(staged));
        Assert.StartsWith("Moved 1 of 2 items.", vm.StatusText);
        Assert.Contains("Move canceled", vm.StatusText);
        Assert.True(vm.HasExplorerCut);
        Assert.Equal("Staged.ps1", vm.ExplorerTransferName);
    }

    [AvaloniaFact]
    public async Task DraggingTwoFilesOpensBothAndATapStillOpensOnlyOne()
    {
        using var root = new DragWorkspace();
        var east = await root.WriteAsync("East.ps1", "# east\n");
        var west = await root.WriteAsync("West.ps1", "# west\n");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var token = TestContext.Current.CancellationToken;
        await vm.OpenFolderAsync(root.Path, token);
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
        var first = await RowAsync(window, east);
        var second = await RowAsync(window, west);
        var area = UiTestHost.FindRequiredDescendant<DocumentAreaView>(window, "DocumentArea");
        var hint = UiTestHost.FindRequiredDescendant<Border>(window, "EditorExternalDropHint");
        SelectBoth();
        var click = Position(window, first);
        window.MouseDown(click, MouseButton.Left);
        window.MouseUp(click, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == east);
        Assert.Single(tree.SelectedItems);
        Assert.DoesNotContain(vm.Documents, tab => tab.SourcePath == west);
        var dirty = vm.SelectedDocument!;
        dirty.Text = "# dirty east\n";
        SelectBoth();
        BeginDrag(window, second, area);
        Assert.True(hint.IsVisible);
        Assert.Equal("2 selected files", UiTestHost.FindRequiredDescendant<TextBlock>(hint, "EditorDropDetail").Text);
        await UiTestHost.CaptureAsync(window, "explorer-drag-open-selection.png", shell.ContentRoot);
        EndDrag(window, area);
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == west && area.ActiveEditorHasFocus());
        Assert.Same(dirty, Assert.Single(vm.Documents, tab => tab.SourcePath == east));
        Assert.Equal("# dirty east\n", dirty.Text);
        Assert.Equal("# east\n", await File.ReadAllTextAsync(east, token));
        Assert.Equal("# west\n", await File.ReadAllTextAsync(west, token));

        void SelectBoth()
        {
            tree.SelectedItems.Clear();
            tree.SelectedItems.Add(first.DataContext!);
            tree.SelectedItems.Add(second.DataContext!);
        }
    }

    [AvaloniaFact]
    public async Task DragToEditorOpensATabWithoutMovingTheFileOrReplacingADirtyDraft()
    {
        var root = Directory.CreateTempSubdirectory("psa-drag-open-");
        try
        {
            var folder = root.CreateSubdirectory("Surveys");
            var path = Path.Combine(root.FullName, "Field Notes.ps1");
            const string source = "# field notes\n'North pier'\n";
            await File.WriteAllTextAsync(path, source);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var (window, vm) = (shell.Window, shell.ViewModel);
            window.Width = 1000;
            window.Height = 720;
            var token = TestContext.Current.CancellationToken;
            await vm.OpenFolderAsync(root.FullName, token);
            var original = vm.SelectedDocument!;
            original.Text = "'unsaved draft'";
            original.CaretOffset = 3;
            var area = UiTestHost.FindRequiredDescendant<DocumentAreaView>(window, "DocumentArea");
            var hint = UiTestHost.FindRequiredDescendant<Border>(window, "EditorExternalDropHint");
            var row = await RowAsync(window, path);
            var runspace = vm.SelectedRunspace!;

            BeginDrag(window, row, area);
            Assert.True(hint.IsEffectivelyVisible);
            Assert.Equal("Field Notes.ps1", UiTestHost.FindRequiredDescendant<TextBlock>(hint, "EditorDropDetail").Text);
            Assert.Same(original, Assert.Single(vm.Documents));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-drop-open-editor.png", shell.ContentRoot)));
            EndDrag(window, area);
            await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == path && area.ActiveEditorHasFocus());
            Assert.False(hint.IsVisible);
            var opened = vm.SelectedDocument!;
            Assert.Equal(source, opened.Text);
            Assert.Equal("'unsaved draft'", original.Text);
            Assert.Equal(3, original.CaretOffset);
            Assert.True(original.IsDirty);
            Assert.False(opened.IsPreview);
            Assert.Empty(folder.EnumerateFileSystemInfos());
            Assert.Equal(source, await File.ReadAllTextAsync(path, token));

            opened.Text = "# newer unsaved notes";
            vm.SelectedDocument = original;
            var tabs = UiTestHost.FindRequiredDescendant<TabControl>(area, "DocumentTabs");
            var header = tabs.GetVisualDescendants().OfType<TabItem>().First(tab => Equals(tab.DataContext, original));
            BeginDrag(window, row, header);
            Assert.True(hint.IsVisible);
            EndDrag(window, header);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(vm.SelectedDocument, opened) && area.ActiveEditorHasFocus());
            Assert.Equal(2, vm.Documents.Count);
            Assert.Equal("# newer unsaved notes", opened.Text);
            Assert.Equal(source, await File.ReadAllTextAsync(path, token));
            Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);

            var directory = await RowAsync(window, folder.FullName);
            BeginDrag(window, directory, area);
            Assert.False(hint.IsVisible);
            EndDrag(window, area);
            Assert.Equal(2, vm.Documents.Count);
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task AnEditorDropCannotBecomeAMoveOrOverrideALaterEditorSelection()
    {
        var root = Directory.CreateTempSubdirectory("psa-drag-open-guards-");
        try
        {
            var destination = root.CreateSubdirectory("Archive");
            var pending = Path.Combine(root.FullName, "Slow Survey.ps1");
            var other = Path.Combine(root.FullName, "Other.ps1");
            var token = TestContext.Current.CancellationToken;
            await File.WriteAllTextAsync(pending, "'North'", token);
            await File.WriteAllTextAsync(other, "'South'", token);
            var service = new ExternalWorkspaceDropUiTests.PendingDropRead(pending);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
                services.AddSingleton<IWorkspaceFileService>(service));
            var (window, vm) = (shell.Window, shell.ViewModel);
            await vm.OpenFolderAsync(root.FullName, token);
            await vm.OpenDocumentFromPathAsync(other, token);
            var otherDocument = vm.SelectedDocument!;
            var original = vm.Documents[0];
            vm.SelectedDocument = original;
            var row = await RowAsync(window, pending);
            var folder = await RowAsync(window, destination.FullName);
            var area = UiTestHost.FindRequiredDescendant<DocumentAreaView>(window, "DocumentArea");
            var hint = UiTestHost.FindRequiredDescendant<Border>(window, "EditorExternalDropHint");

            BeginDrag(window, row, area);
            Assert.True(hint.IsVisible);
            EndDrag(window, folder);
            Assert.False(hint.IsVisible);
            Assert.False(service.Entered.Task.IsCompleted);
            Assert.Empty(destination.EnumerateFileSystemInfos());
            Assert.True(File.Exists(pending));
            Assert.Same(original, vm.SelectedDocument);

            BeginDrag(window, row, area);
            Assert.True(hint.IsVisible);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            EndDrag(window, area);
            Assert.False(hint.IsVisible);
            Assert.False(service.Entered.Task.IsCompleted);

            BeginDrag(window, row, area);
            EndDrag(window, area);
            try
            {
                await UiTestHost.WaitForAsync(() => service.Entered.Task.IsCompletedSuccessfully);
                vm.SelectedDocument = otherDocument;
                vm.SelectedDocument = original;
                Assert.True(area.FocusActiveEditor());
            }
            finally { service.Release.TrySetResult(); }

            await UiTestHost.WaitForAsync(() => !vm.IsOpeningExplorerSelection);
            Assert.Same(original, vm.SelectedDocument);
            Assert.True(area.ActiveEditorHasFocus());
            Assert.False(hint.IsVisible);
            Assert.Equal([original, otherDocument], vm.Documents.ToArray());
            Assert.Equal("'North'", await File.ReadAllTextAsync(pending, token));
            Assert.Empty(destination.EnumerateFileSystemInfos());
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task DragMovesADirectoryAndAFileUsingTheSameDraftAndBreakpointIdentity()
    {
        var root = Directory.CreateTempSubdirectory("psa-drag-");
        try
        {
            var source = root.CreateSubdirectory("Survey");
            var target = root.CreateSubdirectory("Archive");
            var original = Path.Combine(source.FullName, "Station.ps1");
            const string disk = "$reading = 41\n$reading\n";
            await File.WriteAllTextAsync(original, disk);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var (window, vm) = (shell.Window, shell.ViewModel);
            window.Width = 1000;
            window.Height = 700;
            window.SetSidebarPaneWidth(180);
            var token = TestContext.Current.CancellationToken;
            await vm.OpenFolderAsync(root.FullName, token);
            await vm.OpenDocumentFromPathAsync(original, token);
            var document = vm.SelectedDocument!;
            document.CaretLine = 2;
            await vm.ToggleBreakpointCommand.ExecuteAsync(null);
            var runspace = Assert.Single(vm.Runspaces);
            var breakpoint = Assert.Single(runspace.Breakpoints);
            const string draft = "# unsaved note\n$reading = 42\n$reading\n";
            document.Text = draft;
            var count = vm.Documents.Count;
            var origin = await RowAsync(window, source.FullName);
            var archive = await RowAsync(window, target.FullName);
            BeginDrag(window, origin, archive);
            Assert.True(origin.Classes.Contains("explorer-drag-source"));
            Assert.True(archive.Classes.Contains("explorer-drop-target"));
            Assert.Equal(original, document.SourcePath);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-drag-folder-180.png", shell.ContentRoot)));
            EndDrag(window, archive);

            var moved = Path.Combine(target.FullName, source.Name, "Station.ps1");
            await UiTestHost.WaitForAsync(() => document.SourcePath == moved &&
                vm.SelectedFileExplorerItem?.FullPath == Path.GetDirectoryName(moved) && !File.Exists(original));
            Assert.Same(breakpoint, Assert.Single(runspace.Breakpoints));
            Assert.Equal(moved, breakpoint.Path);
            Assert.Equal(draft, document.Text);
            Assert.Equal(disk, await File.ReadAllTextAsync(moved, token));
            Assert.Equal(count, vm.Documents.Count);

            var movedFolder = vm.SelectedFileExplorerItem!;
            movedFolder.IsExpanded = true;
            var script = await RowAsync(window, moved);
            var rootPath = UiTestHost.FindRequiredDescendant<TextBlock>(window, "ExplorerWorkspacePath");
            BeginDrag(window, script, rootPath);
            Assert.True(rootPath.Classes.Contains("explorer-drop-target"));
            EndDrag(window, rootPath);
            var atRoot = Path.Combine(root.FullName, "Station.ps1");
            await UiTestHost.WaitForAsync(() => document.SourcePath == atRoot && vm.SelectedFileExplorerItem?.FullPath == atRoot);
            Assert.False(rootPath.Classes.Contains("explorer-drop-target"));
            Assert.Equal(draft, document.Text);
            Assert.Equal(disk, await File.ReadAllTextAsync(atRoot, token));
            Assert.Same(breakpoint, Assert.Single(runspace.Breakpoints));
            Assert.Equal(atRoot, breakpoint.Path);
            Assert.Equal(count, vm.Documents.Count);
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task DragRejectsDescendantsAndExistingEntriesAndEscapeLeavesBothPathsAlone()
    {
        var root = Directory.CreateTempSubdirectory("psa-drag-guards-");
        try
        {
            var source = root.CreateSubdirectory("Survey");
            var child = source.CreateSubdirectory("Nested");
            var target = root.CreateSubdirectory("Archive");
            var existing = target.CreateSubdirectory("Survey");
            await File.WriteAllTextAsync(Path.Combine(existing.FullName, "keep.txt"), "already there");
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var (window, vm) = (shell.Window, shell.ViewModel);
            await vm.OpenFolderAsync(root.FullName, TestContext.Current.CancellationToken);
            var sourceItem = Assert.Single(vm.FileExplorerItems, item => item.FullPath == source.FullName);
            sourceItem.IsExpanded = true;
            var origin = await RowAsync(window, source.FullName);
            var nested = await RowAsync(window, child.FullName);
            var archive = await RowAsync(window, target.FullName);

            BeginDrag(window, origin, nested);
            Assert.True(origin.Classes.Contains("explorer-drag-source"));
            Assert.False(nested.Classes.Contains("explorer-drop-target"));
            EndDrag(window, nested);
            Assert.True(Directory.Exists(child.FullName));

            BeginDrag(window, origin, archive);
            Assert.True(archive.Classes.Contains("explorer-drop-target"));
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(archive.Classes.Contains("explorer-drop-target"));
            EndDrag(window, archive);
            Assert.True(Directory.Exists(source.FullName));

            BeginDrag(window, origin, archive);
            EndDrag(window, archive);
            await UiTestHost.WaitForAsync(() => vm.StatusText.StartsWith("Could not move Survey:", StringComparison.Ordinal));
            Assert.True(Directory.Exists(child.FullName));
            Assert.Equal("already there", await File.ReadAllTextAsync(Path.Combine(existing.FullName, "keep.txt")));
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task DragScrollsAtTheTreeEdgeAndRefreshRetiresTheOldDestination()
    {
        var root = Directory.CreateTempSubdirectory("psa-drag-scroll-");
        try
        {
            var source = root.CreateSubdirectory("00 Source");
            var target = root.CreateSubdirectory("01 Archive");
            for (var i = 2; i < 50; i++) root.CreateSubdirectory($"{i:D2} Station");
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var (window, vm) = (shell.Window, shell.ViewModel);
            window.Height = 600;
            await vm.OpenFolderAsync(root.FullName, TestContext.Current.CancellationToken);
            var origin = await RowAsync(window, source.FullName);
            var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
            var scroll = tree.GetVisualDescendants().OfType<ScrollViewer>().First();
            await UiTestHost.WaitForAsync(() => scroll.Extent.Height > scroll.Viewport.Height);
            var edge = scroll.TranslatePoint(new Point(65, scroll.Bounds.Height - 8), window)!.Value;
            var from = Position(window, origin);
            window.MouseMove(from);
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(edge, RawInputModifiers.LeftMouseButton);
            await UiTestHost.WaitForAsync(() => origin.Classes.Contains("explorer-drag-source") && scroll.Offset.Y > 0);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.MouseUp(edge, MouseButton.Left);
            Assert.False(origin.Classes.Contains("explorer-drag-source"));
            Assert.True(Directory.Exists(source.FullName));
            Assert.Equal(50, root.GetDirectories().Length);

            scroll.Offset = default;
            var archive = await RowAsync(window, target.FullName);
            BeginDrag(window, origin, archive);
            Assert.True(archive.Classes.Contains("explorer-drop-target"));
            var position = Position(window, archive);
            await vm.RefreshFileExplorerCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !archive.Classes.Contains("explorer-drop-target"));
            window.MouseUp(position, MouseButton.Left);
            Assert.True(Directory.Exists(source.FullName));
            Assert.Empty(target.GetDirectories());
        }
        finally { root.Delete(recursive: true); }
    }

    private static async Task<Grid> RowAsync(Window window, string path)
    {
        Grid? row = null;
        await UiTestHost.WaitForAsync(() => (row = window.GetVisualDescendants().OfType<Grid>().FirstOrDefault(grid =>
            grid.Classes.Contains("explorer-row") && grid.IsEffectivelyVisible && grid.Bounds.Width > 0 &&
            grid.DataContext is FileExplorerItemViewModel item && item.FullPath == path)) is not null);
        return row!;
    }

    private static void BeginDrag(Window window, Control source, Control destination)
    {
        var from = Position(window, source);
        window.MouseMove(from);
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(Position(window, destination), RawInputModifiers.LeftMouseButton);
    }

    private static void EndDrag(Window window, Control target) => window.MouseUp(Position(window, target), MouseButton.Left);

    private static Point Position(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private sealed class DragWorkspace : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("psa-explorer-batch-drag-");
        internal string Path => _root.FullName;
        internal string Folder(string name) => _root.CreateSubdirectory(name).FullName;

        internal async Task<string> WriteAsync(string relative, string content)
        {
            var path = System.IO.Path.Combine(Path, relative);
            await File.WriteAllTextAsync(path, content, TestContext.Current.CancellationToken);
            return path;
        }

        public void Dispose() => _root.Delete(recursive: true);
    }
}
