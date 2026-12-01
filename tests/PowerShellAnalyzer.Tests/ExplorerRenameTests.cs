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
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerRenameTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ExclusiveRenamePreservesBothFilesOnCollisionAndOnlyOneConcurrentFolderCanWin()
    {
        using var files = new Fixture();
        var service = new WorkspaceFileService();
        await Assert.ThrowsAsync<IOException>(() => service.RenameWorkspaceEntryAsync(files.Root, ["Runbooks"],
            "Deploy.ps1", "Audit.ps1", isDirectory: false, Token));
        Assert.Equal(Fixture.Original, await File.ReadAllTextAsync(files.Script, Token));
        Assert.Equal(Fixture.Other, await File.ReadAllTextAsync(files.Audit, Token));

        Directory.CreateDirectory(Path.Combine(files.Root, "QueueA"));
        Directory.CreateDirectory(Path.Combine(files.Root, "QueueB"));
        var outcomes = await Task.WhenAll(TryMove("QueueA"), TryMove("QueueB"));
        Assert.Single(outcomes, error => error is null);
        Assert.IsType<IOException>(Assert.Single(outcomes, error => error is not null));
        Assert.True(Directory.Exists(Path.Combine(files.Root, "Live")));
        Assert.Single(Directory.EnumerateDirectories(files.Root, "Queue*"));

        async Task<Exception?> TryMove(string name) => await Record.ExceptionAsync(() =>
            service.RenameWorkspaceEntryAsync(files.Root, [], name, "Live", isDirectory: true, Token));
    }

    [Fact]
    public async Task RenameRejectsTraversalWrongTypeAndLinkedParentsOrEntries()
    {
        using var files = new Fixture();
        var service = new WorkspaceFileService();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.RenameWorkspaceEntryAsync(files.Root, ["Runbooks"], "Deploy.ps1", "../outside.ps1", false, Token));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.RenameWorkspaceEntryAsync(files.Root, ["Runbooks"], "../Deploy.ps1", "Safe.ps1", false, Token));
        await Assert.ThrowsAsync<IOException>(() =>
            service.RenameWorkspaceEntryAsync(files.Root, [], "Runbooks", "Other", false, Token));
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(Path.Combine(files.Root, "Alias"), Path.Combine(files.Root, "Runbooks"));
            File.CreateSymbolicLink(Path.Combine(files.Root, "Link.ps1"), files.Script);
            await Assert.ThrowsAsync<IOException>(() =>
                service.RenameWorkspaceEntryAsync(files.Root, ["Alias"], "Deploy.ps1", "Out.ps1", false, Token));
            await Assert.ThrowsAsync<IOException>(() =>
                service.RenameWorkspaceEntryAsync(files.Root, [], "Link.ps1", "Out.ps1", false, Token));
        }
        Assert.Equal(Fixture.Original, await File.ReadAllTextAsync(files.Script, Token));
    }

    [AvaloniaFact]
    public async Task F2RenamesADirtyFileAndTheRowMenuRenamesItsExpandedParentWithoutChangingTheDraft()
    {
        using var files = new Fixture();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = 820;
        window.Height = 660;
        window.SetSidebarPaneWidth(180);
        await vm.OpenFolderAsync(files.Root, Token);
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
        var folder = Assert.Single(vm.FileExplorerItems);
        folder.IsExpanded = true;
        await UiTestHost.WaitForAsync(() => folder.Children.Any(item => item.Name == "Deploy.ps1"));
        await vm.OpenDocumentFromPathAsync(files.Script, Token);
        var document = vm.SelectedDocument!;
        const string draft = "#region @1 Deployment\n'not saved yet'\n#endregion";
        document.Text = draft;
        document.CaretOffset = 12;
        var item = Assert.Single(folder.Children, entry => entry.Name == "Deploy.ps1");
        await FocusAsync(item);
        Press(window, Key.F2, PhysicalKey.F2);
        var dialog = await FindDialog();
        var input = dialog.FindControl<TextBox>("ScriptName")!;
        var error = dialog.FindControl<TextBlock>("CreateError")!;
        Assert.Equal("Deploy.ps1", input.SelectedText);
        dialog.KeyTextInput("Audit.ps1");
        Press(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => error.IsVisible && input.IsFocused && error.Text!.Contains("already exists"));
        Assert.Equal(Fixture.Other, await File.ReadAllTextAsync(files.Audit, Token));
        Assert.True(File.Exists(files.Script));
        input.SelectAll();
        dialog.KeyTextInput("Deployment Dashboard.ps1");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "explorer-rename-file-modal.png", shell.ContentRoot)));
        // A successful submit can dispose the headless window before key release.
        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        var renamedFile = Path.Combine(files.Root, "Runbooks", "Deployment Dashboard.ps1");
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.SelectedFileExplorerItem?.FullPath == renamedFile);
        Assert.False(File.Exists(files.Script));
        Assert.Equal(Fixture.Original, await File.ReadAllTextAsync(renamedFile, Token));
        AssertDraftAt(renamedFile);
        Assert.True(vm.SelectedFileExplorerItem!.IsDirty);

        await FocusAsync(folder);
        var folderRow = FindRow(folder)!;
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => folderRow.ContextMenu is { IsOpen: true } menu &&
            menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Rename...") && item.Bounds.Width > 0));
        var rename = Assert.Single(folderRow.ContextMenu!.Items.OfType<MenuItem>(), i => Equals(i.Header, "Rename..."));
        var popup = TopLevel.GetTopLevel(rename)!;
        var point = rename.TranslatePoint(new Point(rename.Bounds.Width / 2, rename.Bounds.Height / 2), popup)!.Value;
        popup.MouseDown(point, MouseButton.Left);
        popup.MouseUp(point, MouseButton.Left);
        var second = await FindDialog();
        Assert.Equal("Runbooks", second.FindControl<TextBox>("ScriptName")!.SelectedText);
        second.KeyTextInput("Release Tasks");
        second.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        var nextFolder = Path.Combine(files.Root, "Release Tasks");
        var movedFile = Path.Combine(nextFolder, Path.GetFileName(renamedFile));
        await UiTestHost.WaitForAsync(() => !second.IsVisible && vm.SelectedFileExplorerItem?.FullPath == nextFolder);
        var moved = Assert.Single(vm.FileExplorerItems);
        Assert.True(moved.IsExpanded);
        Assert.True(Assert.Single(moved.Children, entry => entry.FullPath == movedFile).IsDirty);
        Assert.False(Directory.Exists(folder.FullPath));
        Assert.Equal(Fixture.Original, await File.ReadAllTextAsync(movedFile, Token));
        AssertDraftAt(movedFile);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-renamed-dirty-180.png", shell.ContentRoot)));

        await vm.SaveSelectedDocumentAsync(Token);
        Assert.Equal(draft, await File.ReadAllTextAsync(movedFile, Token));
        Assert.False(document.IsDirty);
        Assert.False(File.Exists(renamedFile));

        var stale = Assert.IsType<Func<string?, Task<string?>>>(vm.CaptureExplorerRename(moved));
        var other = Directory.CreateDirectory(Path.Combine(files.Root, "Other Workspace"));
        await vm.OpenFolderAsync(other.FullName, Token);
        Assert.Contains("item changed", await stale("Do not move"));
        Assert.True(Directory.Exists(nextFolder));
        Assert.Empty(other.EnumerateFileSystemInfos());

        void AssertDraftAt(string path)
        {
            Assert.Same(document, vm.SelectedDocument);
            Assert.Equal(path, document.SourcePath);
            Assert.Equal(Path.GetFileName(path), document.Title);
            Assert.Equal(draft, document.Text);
            Assert.Equal(12, document.CaretOffset);
            Assert.True(document.IsDirty);
        }

        TreeViewItem? FindRow(FileExplorerItemViewModel target) => tree.GetVisualDescendants().OfType<TreeViewItem>()
            .FirstOrDefault(row => ReferenceEquals(row.DataContext, target) && row.IsEffectivelyVisible && row.Bounds.Width > 0);

        async Task FocusAsync(FileExplorerItemViewModel target)
        {
            vm.SelectedFileExplorerItem = target;
            await UiTestHost.WaitForAsync(() => FindRow(target) is { IsSelected: true });
            Assert.True(FindRow(target)!.Focus(NavigationMethod.Tab));
        }

        async Task<ExplorerNewScriptWindow> FindDialog()
        {
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<ExplorerNewScriptWindow>()
                .Any(candidate => candidate.Title == "Rename" && candidate.FindControl<TextBox>("ScriptName")?.IsFocused == true));
            return Assert.Single(window.OwnedWindows.OfType<ExplorerNewScriptWindow>());
        }
    }

    private static void Press(TopLevel host, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        host.KeyPress(key, modifiers, physical, null);
        if (host is not Window { IsVisible: false })
        {
            host.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RenameCompletionPreservesANewerSelection(bool withinMovedFolder)
    {
        using var files = new Fixture();
        Directory.CreateDirectory(Path.Combine(files.Root, "Documentation"));
        var service = new DelayedRenameFileService();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(service));
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(files.Root, Token);
        var folder = Assert.Single(vm.FileExplorerItems, item => item.Name == "Runbooks");
        folder.IsExpanded = true;
        await UiTestHost.WaitForAsync(() => folder.ChildrenLoaded);
        var newer = withinMovedFolder ? Assert.Single(folder.Children, item => item.Name == "Audit.ps1") :
            Assert.Single(vm.FileExplorerItems, item => item.Name == "Documentation");
        vm.SelectedFileExplorerItem = folder;
        var rename = Assert.IsType<Func<string?, Task<string?>>>(vm.CaptureExplorerRename(folder));
        var pending = rename("Release Tasks");
        try
        {
            await service.Entered.Task.WaitAsync(Token);
            vm.SelectedFileExplorerItem = newer;
        }
        finally
        {
            service.Release.TrySetResult();
        }
        Assert.Null(await pending);
        var selected = vm.SelectedFileExplorerItem!;
        Assert.Equal(newer.Name, selected.Name);
        if (withinMovedFolder)
        {
            Assert.Equal(Path.Combine(files.Root, "Release Tasks", "Audit.ps1"), selected.FullPath);
        }
        else
        {
            Assert.Same(newer, selected);
        }
    }

    private sealed class DelayedRenameFileService : IWorkspaceFileService
    {
        private readonly WorkspaceFileService _files = new();
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string directoryPath, CancellationToken cancellationToken = default) =>
            _files.GetEntriesAsync(directoryPath, cancellationToken);

        public async Task RenameWorkspaceEntryAsync(string workspaceRoot, IReadOnlyList<string> parentSegments, string oldName,
            string newName, bool isDirectory, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            await _files.RenameWorkspaceEntryAsync(workspaceRoot, parentSegments, oldName, newName, isDirectory, cancellationToken);
        }

        public Task<string> ReadAllTextAsync(string filePath, CancellationToken cancellationToken = default) =>
            _files.ReadAllTextAsync(filePath, cancellationToken);
        public Task WriteAllTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string filePath, string expectedText, string content,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task CreateNewTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class Fixture : IDisposable
    {
        public const string Original = "'deployed from disk'\n";
        public const string Other = "'audit witness'\n";
        public string Root { get; } = Directory.CreateTempSubdirectory("psa-rename-").FullName;
        public string Script => Path.Combine(Root, "Runbooks", "Deploy.ps1");
        public string Audit => Path.Combine(Root, "Runbooks", "Audit.ps1");

        public Fixture()
        {
            Directory.CreateDirectory(Path.Combine(Root, "Runbooks"));
            File.WriteAllText(Script, Original);
            File.WriteAllText(Audit, Other);
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
