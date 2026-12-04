using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerMoveTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CrossParentMoveDoesNotOverwriteOrFollowLinksAndRejectsCycles()
    {
        using var files = new Fixture();
        var service = new WorkspaceFileService();
        var existing = Path.Combine(files.Destination, "Deploy.ps1");
        await File.WriteAllTextAsync(existing, "'destination'", Token);
        await Assert.ThrowsAsync<IOException>(() => service.MoveWorkspaceEntryAsync(files.Root, ["Runbooks", "Release"],
            ["Archive", "Ready"], "Deploy.ps1", false, Token));
        Assert.Equal(Fixture.Original, await File.ReadAllTextAsync(files.Script, Token));
        Assert.Equal("'destination'", await File.ReadAllTextAsync(existing, Token));
        await Assert.ThrowsAsync<IOException>(() => service.MoveWorkspaceEntryAsync(files.Root, [], ["Runbooks", "Release"], "Runbooks", true, Token));
        await Assert.ThrowsAsync<IOException>(() => service.MoveWorkspaceEntryAsync(files.Root, [], [], "Runbooks", true, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => service.MoveWorkspaceEntryAsync(files.Root, [], [".."], "Runbooks", true, Token));

        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(Path.Combine(files.Root, "Alias"), files.Destination);
            File.CreateSymbolicLink(Path.Combine(files.Root, "Link.ps1"), files.Script);
            await Assert.ThrowsAsync<IOException>(() => service.MoveWorkspaceEntryAsync(files.Root, [], ["Alias"], "Runbooks", true, Token));
            await Assert.ThrowsAsync<IOException>(() => service.MoveWorkspaceEntryAsync(files.Root, [], ["Archive"], "Link.ps1", false, Token));
        }

        await service.MoveWorkspaceEntryAsync(files.Root, [], ["Archive", "Ready"], "Runbooks", true, Token);
        Assert.False(File.Exists(files.Script));
        Assert.Equal(Fixture.Original, await File.ReadAllTextAsync(files.MovedScript, Token));
        await service.MoveWorkspaceEntryAsync(files.Root, ["Archive", "Ready", "Runbooks", "Release"], [], "Deploy.ps1", false, Token);
        Assert.False(File.Exists(files.MovedScript));
        Assert.Equal(Fixture.Original, await File.ReadAllTextAsync(Path.Combine(files.Root, "Deploy.ps1"), Token));
    }

    [Fact]
    public async Task TwoMovesToTheSameDestinationPreserveTheLosingSource()
    {
        using var files = new Fixture();
        var a = Directory.CreateDirectory(Path.Combine(files.Root, "StagingA", "Bundle"));
        var b = Directory.CreateDirectory(Path.Combine(files.Root, "StagingB", "Bundle"));
        await File.WriteAllTextAsync(Path.Combine(a.FullName, "a.txt"), "A", Token);
        await File.WriteAllTextAsync(Path.Combine(b.FullName, "b.txt"), "B", Token);
        var service = new WorkspaceFileService();
        var outcomes = await Task.WhenAll(MoveAsync("StagingA"), MoveAsync("StagingB"));
        Assert.Single(outcomes, error => error is null);
        Assert.IsType<IOException>(Assert.Single(outcomes, error => error is not null));
        var moved = Assert.Single(Directory.GetFiles(Path.Combine(files.Destination, "Bundle")));
        var losing = Assert.Single(new[] { a.FullName, b.FullName }, Directory.Exists);
        Assert.NotEqual(Path.GetFileName(moved), Path.GetFileName(Assert.Single(Directory.GetFiles(losing))));

        async Task<Exception?> MoveAsync(string parent) => await Record.ExceptionAsync(() =>
            service.MoveWorkspaceEntryAsync(files.Root, [parent], ["Archive", "Ready"], "Bundle", true, Token));
    }

    [AvaloniaTheory]
    [InlineData(180)]
    [InlineData(310)]
    public async Task KeyboardRowMenuMovesAnExpandedFolderAndItsDirtyTabIntoAnUnopenedBranch(int width)
    {
        using var files = new Fixture();
        var picker = new MovePicker(() => Task.FromResult<string?>(files.Destination));
        await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = width == 180 ? 820 : 1150;
        window.Height = 680;
        window.SetSidebarPaneWidth(width);
        await vm.OpenFolderAsync(files.Root, Token);
        var source = Assert.Single(vm.FileExplorerItems, item => item.Name == "Runbooks");
        var archive = Assert.Single(vm.FileExplorerItems, item => item.Name == "Archive");
        source.IsExpanded = true;
        await UiTestHost.WaitForAsync(() => source.ChildrenLoaded);
        var release = Assert.Single(source.Children);
        release.IsExpanded = true;
        await UiTestHost.WaitForAsync(() => release.ChildrenLoaded);
        Assert.False(archive.ChildrenLoaded);
        await vm.OpenDocumentFromPathAsync(files.Script, Token);
        var document = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
        const string draft = "# still unsaved\r\n'New deployment'\r\n";
        document.Text = draft;
        document.CaretOffset = 10;
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
        TreeViewItem? row = null;
        await UiTestHost.WaitForAsync(() => (row = tree.GetVisualDescendants().OfType<TreeViewItem>()
            .FirstOrDefault(item => ReferenceEquals(item.DataContext, source) && item.Bounds.Width > 0)) is not null);
        vm.SelectedFileExplorerItem = source;
        Assert.True(row!.Focus());
        window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        window.KeyRelease(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
        await UiTestHost.WaitForAsync(() => row.ContextMenu is { IsOpen: true } menu && menu.Items.OfType<MenuItem>()
            .Any(item => Equals(item.Header, "Move to Folder...") && item.Bounds.Width > 0));
        var action = Assert.Single(row.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Move to Folder..."));
        if (width == 180)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-move-menu-180.png", shell.ContentRoot)));
        }
        Click(action);
        try
        {
            await UiTestHost.WaitForAsync(() => vm.SelectedFileExplorerItem?.FullPath == files.MovedFolder &&
                vm.StatusText.StartsWith("Moved Runbooks", StringComparison.Ordinal));
        }
        catch (TimeoutException failure)
        {
            throw new InvalidOperationException($"Picker opened: {picker.Entered.Task.IsCompletedSuccessfully}; " +
                $"selected: {vm.SelectedFileExplorerItem?.FullPath}; moved on disk: {File.Exists(files.MovedScript)}; status: {vm.StatusText}", failure);
        }
        Assert.Equal(files.Root, await picker.Entered.Task.WaitAsync(Token));
        Assert.Same(document, vm.SelectedDocument);
        Assert.Equal(files.MovedScript, document.SourcePath);
        Assert.Equal(draft, document.Text);
        Assert.Equal(10, document.CaretOffset);
        Assert.True(document.IsDirty);
        Assert.False(File.Exists(files.Script));
        Assert.Equal(Fixture.Original, await File.ReadAllTextAsync(files.MovedScript, Token));
        Assert.True(archive.IsExpanded);
        var ready = Assert.Single(archive.Children);
        Assert.True(ready.IsExpanded);
        var moved = Assert.Single(ready.Children);
        Assert.True(moved.IsExpanded);
        Assert.True(Assert.Single(moved.Children).IsExpanded);
        Assert.True(Assert.Single(Assert.Single(moved.Children).Children).IsDirty);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, $"explorer-moved-folder-{width}.png", shell.ContentRoot)));
        await vm.SaveSelectedDocumentAsync(Token);
        Assert.Equal(draft, await File.ReadAllTextAsync(files.MovedScript, Token));
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADelayedPickerNeverMovesAReplacementRowOrOverridesANewerSelection(bool switchWorkspace)
    {
        using var files = new Fixture();
        var reply = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var picker = new MovePicker(() => reply.Task);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(files.Root, Token);
        var source = Assert.Single(vm.FileExplorerItems, item => item.Name == "Runbooks");
        var archive = Assert.Single(vm.FileExplorerItems, item => item.Name == "Archive");
        vm.SelectedFileExplorerItem = source;
        var moving = shell.Window.MoveExplorerItemAsync(source);
        await picker.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8), Token);
        if (switchWorkspace)
        {
            await vm.OpenFolderAsync(files.Destination, Token);
        }
        else
        {
            vm.SelectedFileExplorerItem = archive;
        }
        var currentStatus = vm.StatusText;
        reply.SetResult(files.Destination);
        await moving;
        Assert.Equal(switchWorkspace, File.Exists(files.Script));
        Assert.Equal(!switchWorkspace, File.Exists(files.MovedScript));
        if (switchWorkspace)
        {
            Assert.Equal(currentStatus, vm.StatusText);
        }
        else
        {
            Assert.Same(archive, vm.SelectedFileExplorerItem);
            Assert.False(archive.IsExpanded);
        }
    }

    private static void Click(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseDown(point, MouseButton.Left);
        top.MouseUp(point, MouseButton.Left);
    }

    private sealed class MovePicker(Func<Task<string?>> choose) : IWorkspacePathPicker
    {
        public TaskCompletionSource<string> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<string?> PickFolderAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickFileAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickSavePathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);
        public Task<string?> PickMoveFolderAsync(Window owner, string workspaceRoot)
        {
            Entered.SetResult(workspaceRoot);
            return choose();
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("psa-explorer-move-");
        internal const string Original = "'Original deployment'\r\n";
        internal Fixture()
        {
            var release = _root.CreateSubdirectory(Path.Combine("Runbooks", "Release"));
            Script = Path.Combine(release.FullName, "Deploy.ps1");
            File.WriteAllText(Script, Original);
            Destination = _root.CreateSubdirectory(Path.Combine("Archive", "Ready")).FullName;
        }
        internal string Root => _root.FullName;
        internal string Script { get; }
        internal string Destination { get; }
        internal string MovedFolder => Path.Combine(Destination, "Runbooks");
        internal string MovedScript => Path.Combine(MovedFolder, "Release", "Deploy.ps1");
        public void Dispose() => _root.Delete(recursive: true);
    }
}
