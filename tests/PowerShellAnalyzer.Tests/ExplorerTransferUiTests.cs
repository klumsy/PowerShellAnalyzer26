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

public sealed class ExplorerTransferUiTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CrossFolderCopyKeepsBytesAndNeverReplacesAnExistingEntry()
    {
        using var files = new Fixture();
        var bytes = new byte[] { 0, 3, 0xFD, 0x11, 7 };
        await File.WriteAllBytesAsync(files.SourceFile, bytes, Token);
        var service = new WorkspaceFileService();
        await service.CopyWorkspaceFileAsync(files.Root, ["Plans"], ["Archive"], "Deploy.ps1", "Deploy.ps1", Token);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(files.ArchivedFile, Token));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(files.SourceFile, Token));

        await File.WriteAllBytesAsync(files.ArchivedFile, [0xAB], Token);
        await Assert.ThrowsAsync<IOException>(() => service.CopyWorkspaceFileAsync(files.Root, ["Plans"], ["Archive"],
            "Deploy.ps1", "Deploy.ps1", Token));
        Assert.Equal(new byte[] { 0xAB }, await File.ReadAllBytesAsync(files.ArchivedFile, Token));
        Assert.Single(Directory.EnumerateFileSystemEntries(files.Archive));
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(Path.Combine(files.Root, "Alias"), files.Archive);
            File.CreateSymbolicLink(Path.Combine(files.Plans, "Link.ps1"), files.SourceFile);
            await Assert.ThrowsAsync<IOException>(() => service.CopyWorkspaceFileAsync(files.Root, ["Plans"], ["Alias"],
                "Deploy.ps1", "copy.ps1", Token));
            await Assert.ThrowsAsync<IOException>(() => service.CopyWorkspaceFileAsync(files.Root, ["Plans"], ["Archive"],
                "Link.ps1", "copy.ps1", Token));
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KeyboardCutAndPasteKeepsADirtyTabAndBreakpointAfterTheSourceFolderCollapses(bool cutFolder)
    {
        using var files = new Fixture();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = 900;
        window.Height = 650;
        window.SetSidebarPaneWidth(180);
        await vm.OpenFolderAsync(files.Root, Token);
        var (tree, bar) = GetExplorer(window);
        var plans = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Plans);
        var destination = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Archive);
        plans.IsExpanded = true;
        await UiTestHost.WaitForAsync(() => plans.ChildrenLoaded);
        var source = Assert.Single(plans.Children, item => item.FullPath == files.SourceFile);
        await vm.OpenDocumentFromPathAsync(files.SourceFile, Token);
        var document = vm.SelectedDocument!;
        document.CaretLine = 1;
        await vm.ToggleBreakpointCommand.ExecuteAsync(null);
        var runspace = Assert.Single(vm.Runspaces);
        var breakpoint = Assert.Single(runspace.Session.GetBreakpointSnapshot(), point => point.IsWorkspaceOwned);
        const string draft = "'Release'\r\n'not saved yet'\r\n";
        document.Text = draft;

        await FocusAsync(tree, vm, cutFolder ? plans : source);
        Press(window, Key.X, PhysicalKey.X, PasteModifier());
        await UiTestHost.WaitForAsync(() => bar.IsEffectivelyVisible);
        Assert.Equal("CUT", vm.ExplorerTransferLabel);
        Assert.Equal(cutFolder ? "Plans" : "Deploy.ps1", vm.ExplorerTransferName);
        Assert.True(File.Exists(files.SourceFile));
        Assert.False(File.Exists(files.ArchivedFile));

        await FocusAsync(tree, vm, plans);
        Press(window, Key.Left, PhysicalKey.ArrowLeft);
        await UiTestHost.WaitForAsync(() => !plans.IsExpanded);
        await FocusAsync(tree, vm, destination);
        Assert.False(destination.ChildrenLoaded);
        var snapshot = cutFolder ? "explorer-cut-folder-180.png" : "explorer-cut-paste-180.png";
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, snapshot, shell.ContentRoot)));
        Press(window, Key.V, PhysicalKey.V, PasteModifier());
        var movedFile = cutFolder ? Path.Combine(files.Archive, "Plans", "Deploy.ps1") : files.ArchivedFile;
        var selected = cutFolder ? Path.GetDirectoryName(movedFile)! : movedFile;
        await UiTestHost.WaitForAsync(() => !bar.IsEffectivelyVisible && vm.SelectedFileExplorerItem?.FullPath == selected);

        Assert.False(File.Exists(files.SourceFile));
        Assert.Equal(Fixture.Saved, await File.ReadAllTextAsync(movedFile, Token));
        Assert.Same(document, vm.SelectedDocument);
        Assert.Equal(movedFile, document.SourcePath);
        Assert.True(document.IsDirty);
        Assert.Equal(draft, document.Text);
        var moved = Assert.Single(runspace.Session.GetBreakpointSnapshot(), point => point.IsWorkspaceOwned);
        Assert.Equal(breakpoint.Id, moved.Id);
        Assert.Equal(movedFile, moved.Path);
        await UiTestHost.WaitForAsync(() => FindRow(tree, vm.SelectedFileExplorerItem!)?.IsKeyboardFocusWithin == true);
        Assert.True(destination.IsExpanded);
    }

    [AvaloniaFact]
    public async Task RowMenuCopyAndRootPasteUseSavedBytesAndLeaveTheDirtyTabAlone()
    {
        using var files = new Fixture();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        await vm.OpenFolderAsync(files.Root, Token);
        var (tree, bar) = GetExplorer(window);
        var plans = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Plans);
        var archive = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Archive);
        plans.IsExpanded = true;
        await UiTestHost.WaitForAsync(() => plans.ChildrenLoaded);
        var source = Assert.Single(plans.Children, item => item.FullPath == files.SourceFile);
        await vm.OpenDocumentFromPathAsync(files.SourceFile, Token);
        var document = vm.SelectedDocument!;
        document.Text = "'Private draft'";
        var sourceRow = await FocusAsync(tree, vm, source);
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => sourceRow.ContextMenu is { IsOpen: true } menu &&
            menu.Items.OfType<MenuItem>().Any(option => Equals(option.Header, "Copy File") && option.Bounds.Width > 0));
        Click(Assert.Single(sourceRow.ContextMenu!.Items.OfType<MenuItem>(), option => Equals(option.Header, "Copy File")));
        await UiTestHost.WaitForAsync(() => bar.IsEffectivelyVisible && vm.ExplorerTransferLabel == "COPY");

        var rootCopy = Path.Combine(files.Root, "Deploy.ps1");
        Click(UiTestHost.FindRequiredDescendant<Button>(window, "ExplorerPasteRoot"));
        await UiTestHost.WaitForAsync(() => vm.SelectedFileExplorerItem?.FullPath == rootCopy);
        Assert.Equal(Fixture.Saved, await File.ReadAllTextAsync(rootCopy, Token));
        Assert.Same(document, vm.SelectedDocument);
        Assert.Equal(files.SourceFile, document.SourcePath);
        Assert.Equal("'Private draft'", document.Text);
        Assert.True(document.IsDirty);

        await File.WriteAllTextAsync(files.ArchivedFile, "'Existing destination'", Token);
        await FocusAsync(tree, vm, archive);
        Press(window, Key.V, PhysicalKey.V, PasteModifier());
        await UiTestHost.WaitForAsync(() => vm.StatusText.StartsWith("Could not paste Deploy.ps1:", StringComparison.Ordinal));
        Assert.Equal("'Existing destination'", await File.ReadAllTextAsync(files.ArchivedFile, Token));
        Assert.True(bar.IsEffectivelyVisible);
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.False(bar.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task ReopeningAWorkspaceRetiresTheCapturedTransferAndItsOldDestination()
    {
        using var files = new Fixture();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(files.Root, Token);
        var plans = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Plans);
        var archive = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Archive);
        Assert.True(vm.StageExplorerTransfer(plans, cut: true));
        var stalePaste = Assert.IsType<Func<Task>>(vm.CaptureExplorerPaste(archive));
        await vm.OpenFolderAsync(files.Root, Token);
        await stalePaste();
        Assert.False(vm.HasExplorerTransfer);
        Assert.True(File.Exists(files.SourceFile));
        Assert.False(Directory.Exists(Path.Combine(files.Archive, "Plans")));
    }

    private static (TreeView Tree, Border TransferBar) GetExplorer(MainWindow window) =>
        (UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree"),
            UiTestHost.FindRequiredDescendant<Border>(window, "ExplorerTransferBar"));

    private static TreeViewItem? FindRow(TreeView tree, FileExplorerItemViewModel item) =>
        tree.GetVisualDescendants().OfType<TreeViewItem>()
            .FirstOrDefault(row => ReferenceEquals(row.DataContext, item) && row.IsEffectivelyVisible && row.Bounds.Width > 0);

    private static async Task<TreeViewItem> FocusAsync(TreeView tree, MainWindowViewModel vm, FileExplorerItemViewModel item)
    {
        await UiTestHost.WaitForAsync(() => FindRow(tree, item) is not null);
        var row = FindRow(tree, item)!;
        vm.SelectedFileExplorerItem = item;
        Assert.True(row.Focus());
        return row;
    }

    private static RawInputModifiers PasteModifier() =>
        OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifier = RawInputModifiers.None)
    {
        window.KeyPress(key, modifier, physical, null);
        window.KeyRelease(key, modifier, physical, null);
    }

    private static void Click(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseDown(point, MouseButton.Left);
        top.MouseUp(point, MouseButton.Left);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("psa-explorer-transfer-");
        internal const string Saved = "'Release'\r\n";
        internal Fixture()
        {
            Plans = _root.CreateSubdirectory("Plans").FullName;
            Archive = _root.CreateSubdirectory("Archive").FullName;
            File.WriteAllText(SourceFile, Saved);
        }
        internal string Root => _root.FullName;
        internal string Plans { get; }
        internal string Archive { get; }
        internal string SourceFile => Path.Combine(Plans, "Deploy.ps1");
        internal string ArchivedFile => Path.Combine(Archive, "Deploy.ps1");
        public void Dispose() => _root.Delete(recursive: true);
    }
}
