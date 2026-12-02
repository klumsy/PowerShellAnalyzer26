using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerDragUiTests
{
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
}
