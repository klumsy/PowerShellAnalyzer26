using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerDuplicateTests
{
    [Fact]
    public async Task BinaryBytesArePreservedAndCompetingCopiesDoNotReplaceTheWinner()
    {
        using var files = new Fixture();
        var service = new WorkspaceFileService();
        var token = TestContext.Current.CancellationToken;
        var bytes = Enumerable.Range(0, 120_000).Select(i => (byte)i).ToArray();
        var first = Path.Combine(files.Root, "First.bin");
        var second = Path.Combine(files.Root, "Second.bin");
        await File.WriteAllBytesAsync(first, bytes, token);
        await File.WriteAllBytesAsync(second, [0xFF, 0x00, 0xAA], token);
        var outcomes = await Task.WhenAll(TryCopy("First.bin"), TryCopy("Second.bin"));
        var winner = Assert.Single(outcomes, result => result.Error is null);
        Assert.IsType<IOException>(Assert.Single(outcomes, result => result.Error is not null).Error);
        var copy = Path.Combine(files.Root, "Snapshot.bin");
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(files.Root, winner.Source), token), await File.ReadAllBytesAsync(copy, token));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(first, token));
        await service.DuplicateWorkspaceFileAsync(files.Root, [], "First.bin", "Large snapshot.bin", token);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(files.Root, "Large snapshot.bin"), token));
        Assert.Empty(Directory.EnumerateFiles(files.Root, ".psa-copy-*.tmp"));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(copy) & (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead));
        }

        async Task<(string Source, Exception? Error)> TryCopy(string source) => (source, await Record.ExceptionAsync(() =>
            service.DuplicateWorkspaceFileAsync(files.Root, [], source, "Snapshot.bin", token)));
    }

    [Fact]
    public async Task CopyRejectsTraversalLinksDirectoriesAndCancellation()
    {
        using var files = new Fixture();
        var service = new WorkspaceFileService();
        var token = TestContext.Current.CancellationToken;
        var child = Directory.CreateDirectory(Path.Combine(files.Root, "Scripts"));
        var other = Path.Combine(child.FullName, "Audit.ps1");
        await File.WriteAllTextAsync(other, "'audit'", token);
        await Assert.ThrowsAsync<ArgumentException>(() => service.DuplicateWorkspaceFileAsync(files.Root, [], "../Source.ps1", "Copy.ps1", token));
        await Assert.ThrowsAsync<ArgumentException>(() => service.DuplicateWorkspaceFileAsync(files.Root, [], "Source.ps1", "../Copy.ps1", token));
        await Assert.ThrowsAsync<IOException>(() => service.DuplicateWorkspaceFileAsync(files.Root, [], "Scripts", "Copy.ps1", token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.DuplicateWorkspaceFileAsync(files.Root, [],
            "Source.ps1", "Copy.ps1", new CancellationToken(canceled: true)));
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(files.Root, "Linked.ps1"), other);
            Directory.CreateSymbolicLink(Path.Combine(files.Root, "Alias"), child.FullName);
            await Assert.ThrowsAsync<IOException>(() => service.DuplicateWorkspaceFileAsync(files.Root, [], "Linked.ps1", "Copy.ps1", token));
            await Assert.ThrowsAsync<IOException>(() => service.DuplicateWorkspaceFileAsync(files.Root, ["Alias"], "Audit.ps1", "Copy.ps1", token));
            await Assert.ThrowsAsync<IOException>(() => service.DuplicateWorkspaceFileAsync(files.Root, [], "Source.ps1", "Linked.ps1", token));
            Assert.Equal("'audit'", await File.ReadAllTextAsync(other, token));
        }
        Assert.False(File.Exists(Path.Combine(files.Root, "Copy.ps1")));
        Assert.False(File.Exists(Path.Combine(child.FullName, "Copy.ps1")));
        Assert.Empty(Directory.EnumerateFiles(files.Root, ".psa-copy-*.tmp"));
    }

    [Fact]
    public async Task UnixCopyRejectsANamedPipeWithoutWaitingForAWriter()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux(), "Named pipe fixture uses mkfifo.");
        using var files = new Fixture();
        Assert.Equal(0, MakeFifo(Path.Combine(files.Root, "Stream.ps1"), 0x180));
        await Assert.ThrowsAsync<IOException>(() => new WorkspaceFileService()
            .DuplicateWorkspaceFileAsync(files.Root, [], "Stream.ps1", "Copy.ps1", TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Path.Combine(files.Root, "Copy.ps1")));
    }

    [AvaloniaFact]
    public async Task ACompletedCopyDoesNotMoveANewerSelection()
    {
        using var files = new Fixture();
        var newerPath = Path.Combine(files.Root, "Notes.ps1");
        await File.WriteAllTextAsync(newerPath, "# Notes", TestContext.Current.CancellationToken);
        var gate = new DelayedCopyService();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(gate));
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        await vm.OpenFolderAsync(files.Root, token);
        var source = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Source);
        var newer = Assert.Single(vm.FileExplorerItems, item => item.FullPath == newerPath);
        vm.SelectedFileExplorerItem = source;
        var pending = vm.CaptureExplorerDuplicate(source)!.Value.Duplicate("Snapshot.ps1");
        try
        {
            await gate.Entered.Task.WaitAsync(token);
            vm.SelectedFileExplorerItem = newer;
        }
        finally
        {
            gate.Release.TrySetResult();
        }
        Assert.Null(await pending);
        Assert.Same(newer, vm.SelectedFileExplorerItem);
        Assert.Contains(vm.FileExplorerItems, item => item.Name == "Snapshot.ps1");
        Assert.Equal(Fixture.SavedBytes, await File.ReadAllBytesAsync(Path.Combine(files.Root, "Snapshot.ps1"), token));
    }

    private sealed class DelayedCopyService : IWorkspaceFileService
    {
        private readonly WorkspaceFileService _inner = new();
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task DuplicateWorkspaceFileAsync(string root, IReadOnlyList<string> segments, string source, string copy,
            CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            await _inner.DuplicateWorkspaceFileAsync(root, segments, source, copy, cancellationToken);
        }
        public Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string path, CancellationToken cancellationToken = default) =>
            _inner.GetEntriesAsync(path, cancellationToken);
        public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default) =>
            _inner.ReadAllTextAsync(path, cancellationToken);
        public Task WriteAllTextAsync(string path, string content, CancellationToken cancellationToken = default) =>
            _inner.WriteAllTextAsync(path, content, cancellationToken);
        public Task CreateNewTextAsync(string path, string content, CancellationToken cancellationToken = default) =>
            _inner.CreateNewTextAsync(path, content, cancellationToken);
        public Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string path, string expected, string content,
            CancellationToken cancellationToken = default) => _inner.WriteExistingTextIfUnchangedAsync(path, expected, content, cancellationToken);
    }

    [AvaloniaFact]
    public async Task ExplorerMenuCopiesSavedBytesAndKeepsTheDirtyTabAndCaret()
    {
        using var files = new Fixture();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = 820;
        window.Height = 660;
        window.SetSidebarPaneWidth(180);
        var token = TestContext.Current.CancellationToken;
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(files.Source, token);
        var document = vm.SelectedDocument!;
        document.Text = "#region @1 Deployment\n'changes not saved'\n#endregion";
        document.CaretOffset = 11;
        var draft = document.Text;
        var tabs = vm.Documents.Count;
        var item = Assert.Single(vm.FileExplorerItems);
        vm.SelectedFileExplorerItem = item;
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
        await UiTestHost.WaitForAsync(() => Row() is { IsSelected: true, Bounds.Width: > 0 });
        var row = Row()!;
        Assert.True(row.Focus(NavigationMethod.Tab));
        window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        window.KeyRelease(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        await UiTestHost.WaitForAsync(() => row.ContextMenu is { IsOpen: true } menu &&
            menu.Items.OfType<MenuItem>().Any(option => Equals(option.Header, "Duplicate File...") && option.Bounds.Height > 0));
        var action = Assert.Single(row.ContextMenu!.Items.OfType<MenuItem>(), option => Equals(option.Header, "Duplicate File..."));
        var popup = TopLevel.GetTopLevel(action)!;
        var point = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), popup)!.Value;
        popup.MouseDown(point, MouseButton.Left);
        popup.MouseUp(point, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<ExplorerNewScriptWindow>().Any(dialog =>
            dialog.Title == "Duplicate File" && dialog.FindControl<TextBox>("ScriptName")?.IsFocused == true));
        var dialog = Assert.Single(window.OwnedWindows.OfType<ExplorerNewScriptWindow>());
        Assert.Equal("Source copy.ps1", dialog.FindControl<TextBox>("ScriptName")!.SelectedText);
        Assert.Contains("not unsaved edits", dialog.FindControl<TextBlock>("NameHint")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "explorer-duplicate-saved-file.png", shell.ContentRoot)));
        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.SelectedFileExplorerItem?.Name == "Source copy.ps1");
        var destination = Path.Combine(files.Root, "Source copy.ps1");
        Assert.Equal(Fixture.SavedBytes, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(Fixture.SavedBytes, await File.ReadAllBytesAsync(files.Source, token));
        Assert.Same(document, vm.SelectedDocument);
        Assert.True(document.IsDirty);
        Assert.Equal(draft, document.Text);
        Assert.Equal(11, document.CaretOffset);
        Assert.Equal(tabs, vm.Documents.Count);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-duplicated-saved-file-180.png", shell.ContentRoot)));

        var stale = vm.CaptureExplorerDuplicate(item)!.Value.Duplicate;
        var other = Directory.CreateDirectory(Path.Combine(files.Root, "Other"));
        await vm.OpenFolderAsync(other.FullName, token);
        Assert.Contains("file changed", await stale("Stale copy.ps1"));
        Assert.False(File.Exists(Path.Combine(files.Root, "Stale copy.ps1")));

        TreeViewItem? Row() => tree.GetVisualDescendants().OfType<TreeViewItem>()
            .FirstOrDefault(candidate => ReferenceEquals(candidate.DataContext, item));
    }

    private sealed class Fixture : IDisposable
    {
        internal static byte[] SavedBytes => [0xEF, 0xBB, 0xBF, (byte)'#', (byte)' ', (byte)'s', 0x0D, 0x0A];
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("psa-explorer-copy-");
        internal string Root => _root.FullName;
        internal string Source => Path.Combine(Root, "Source.ps1");
        internal Fixture() => File.WriteAllBytes(Source, SavedBytes);
        public void Dispose() => _root.Delete(recursive: true);
    }

    [DllImport("libc", EntryPoint = "mkfifo")]
    private static extern int MakeFifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);
}
