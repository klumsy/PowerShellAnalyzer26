using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using AvaloniaEdit.Editing;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class ExternalWorkspaceDropUiTests
{
    [AvaloniaFact]
    public async Task MixedNativeFileAndTextFormatsOpenTabsWithoutPastingIntoTheDirtyEditor()
    {
        using var files = new Files();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1000;
        window.Height = 700;
        var original = vm.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<TextArea>(window);
        using (var textDrop = new DataTransfer())
        {
            textDrop.Add(DataTransferItem.CreateText("# plain text drag\n"));
            Send(editor, DragDrop.DropEvent, textDrop);
            await UiTestHost.WaitForAsync(() => original.Text.Contains("# plain text drag", StringComparison.Ordinal));
        }
        original.Text = "'unsaved draft'";
        original.CaretOffset = 3;
        var hint = UiTestHost.FindRequiredDescendant<Border>(window, "EditorExternalDropHint");
        using var drop = new DataTransfer();
        var first = DataTransferItem.CreateFile(LocalItem(files.Script));
        first.Set(DataFormat.Text, "this must not be inserted into the script");
        drop.Add(first);
        drop.Add(DataTransferItem.CreateFile(LocalItem(files.Note)));
        drop.Add(DataTransferItem.CreateFile(LocalItem(files.Script)));
        var allowed = DragDropEffects.Copy | DragDropEffects.Move;
        var enter = Send(editor, DragDrop.DragEnterEvent, drop, allowed);
        Assert.Equal(DragDropEffects.Copy, enter.DragEffects);
        Assert.True(hint.IsEffectivelyVisible);
        Assert.Equal(3, original.CaretOffset);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "external-workspace-file-drop.png", shell.ContentRoot)));
        var finish = Send(editor, DragDrop.DropEvent, drop, allowed);
        Assert.True(finish.Handled);
        Assert.Equal(DragDropEffects.Copy, finish.DragEffects);
        await UiTestHost.WaitForAsync(() => vm.StatusText == "Opened 2 dropped files.");
        Assert.False(hint.IsVisible);
        Assert.Equal(new[] { files.Script, files.Note }, vm.Documents.Skip(1).Select(item => item.SourcePath));
        Assert.Equal(files.Note, vm.SelectedDocument!.SourcePath);
        Assert.Equal("'unsaved draft'", original.Text);
        Assert.True(original.IsDirty);
        Assert.Equal(3, original.CaretOffset);
        Assert.DoesNotContain(Assert.Single(vm.Runspaces).TranscriptBlocks, block => block.HasCommandText);
        Assert.True(File.Exists(files.Script));
        Assert.Equal("# background notes", File.ReadAllText(files.Note));
    }

    [AvaloniaFact]
    public async Task DroppingAFolderAndAFileOnExplorerChangesTheRootWithoutClosingTabs()
    {
        using var files = new Files();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var token = TestContext.Current.CancellationToken;
        await vm.OpenFolderAsync(files.Other.FullName, token);
        await vm.OpenDocumentFromPathAsync(files.Note, token);
        var original = vm.SelectedDocument!;
        original.Text = "# Unsaved notes";
        var sidebar = UiTestHost.FindRequiredDescendant<Control>(window, "WorkbenchSidebar");
        var hint = UiTestHost.FindRequiredDescendant<Border>(window, "ExplorerExternalDropHint");
        using var drop = Payload(LocalItem(files.Workspace.FullName), LocalItem(files.Note), LocalItem(files.Script));
        Assert.Equal(DragDropEffects.Copy, Send(sidebar, DragDrop.DragOverEvent, drop).DragEffects);
        Assert.True(hint.IsEffectivelyVisible);
        Send(sidebar, DragDrop.DragLeaveEvent, drop);
        Assert.False(hint.IsVisible);
        Send(sidebar, DragDrop.DropEvent, drop);
        await UiTestHost.WaitForAsync(() => vm.WorkspaceFolderPath == files.Workspace.FullName && vm.SelectedDocument?.SourcePath == files.Script);
        Assert.Contains(vm.FileExplorerItems, item => item.FullPath == files.Script);
        Assert.Same(original, Assert.Single(vm.Documents, item => item.SourcePath == files.Note));
        Assert.Equal("# Unsaved notes", original.Text);
        Assert.Equal("# background notes", File.ReadAllText(files.Note));
    }

    [AvaloniaFact]
    public async Task RefusesMoveOnlyAndAmbiguousOrNonLocalPayloadsAndReportsUnreadableFiles()
    {
        using var files = new Files();
        var binary = Path.Combine(files.Workspace.FullName, "Opaque");
        var large = Path.Combine(files.Workspace.FullName, "TooLarge.txt");
        await File.WriteAllBytesAsync(binary, [0, 2, 3, 0]);
        await File.WriteAllTextAsync(large, new string('x', 2 * 1024 * 1024 + 1));
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var sidebar = UiTestHost.FindRequiredDescendant<Control>(window, "WorkbenchSidebar");
        var original = vm.SelectedDocument!;
        var root = vm.WorkspaceFolderPath;
        using var move = Payload(LocalItem(files.Script));
        Assert.Equal(DragDropEffects.None, Send(sidebar, DragDrop.DropEvent, move, DragDropEffects.Move).DragEffects);
        using var ambiguous = Payload(LocalItem(files.Workspace.FullName), LocalItem(files.Other.FullName), LocalItem(files.Script));
        Send(sidebar, DragDrop.DropEvent, ambiguous);
        Assert.Contains("just one folder", vm.StatusText);
        Assert.Equal(root, vm.WorkspaceFolderPath);
        Assert.Same(original, Assert.Single(vm.Documents));

        using var remote = new DataTransfer();
        remote.Add(DataTransferItem.CreateText("https://example.invalid/readme.txt"));
        var textOnly = Send(sidebar, DragDrop.DropEvent, remote);
        Assert.False(textOnly.Handled);
        Assert.Equal(DragDropEffects.None, textOnly.DragEffects);
        using var largeBatch = Payload(Enumerable.Repeat(LocalItem(files.Script), 25).ToArray());
        Assert.Equal(DragDropEffects.None, Send(sidebar, DragDrop.DropEvent, largeBatch).DragEffects);
        Assert.Contains("up to 24", vm.StatusText);
        Assert.Same(original, Assert.Single(vm.Documents));
        await vm.OpenDroppedWorkspaceItemsAsync([new("relative.ps1", false)], TestContext.Current.CancellationToken);
        Assert.Contains("local file system", vm.StatusText);
        using var oversized = Payload(LocalItem(large));
        Send(sidebar, DragDrop.DropEvent, oversized);
        await UiTestHost.WaitForAsync(() => vm.StatusText.Contains("drop limit", StringComparison.Ordinal));
        Assert.Same(original, Assert.Single(vm.Documents));

        using var mixed = Payload(LocalItem(binary), LocalItem(files.Script));
        Send(sidebar, DragDrop.DropEvent, mixed);
        await UiTestHost.WaitForAsync(() => vm.StatusText.StartsWith("Opened 1 dropped file; skipped 1.", StringComparison.Ordinal));
        Assert.DoesNotContain(vm.Documents, item => item.SourcePath == binary);
        Assert.Equal(files.Script, vm.SelectedDocument!.SourcePath);
        Assert.Contains("does not look like a text document", vm.StatusText);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SlowDropCannotOverrideANewerDocumentOpen(bool folder)
    {
        using var files = new Files();
        var path = folder ? files.Workspace.FullName : files.Script;
        var service = new PendingDropRead(path);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(service));
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        var originalRoot = vm.WorkspaceFolderPath;
        var drop = vm.OpenDroppedWorkspaceItemsAsync([new(path, folder)], token);
        await service.Entered.Task.WaitAsync(token);
        try { await vm.OpenDocumentFromPathAsync(files.Note, token); }
        finally { service.Release.TrySetResult(); }
        await drop.WaitAsync(token);
        Assert.Equal(files.Note, vm.SelectedDocument!.SourcePath);
        Assert.DoesNotContain(vm.Documents, item => item.SourcePath == files.Script);
        Assert.Equal(originalRoot, vm.WorkspaceFolderPath);
    }

    private static DragEventArgs Send(Interactive target, RoutedEvent<DragEventArgs> route, IDataTransfer data,
        DragDropEffects effects = DragDropEffects.Copy)
    {
        var e = new DragEventArgs(route, data, target, new Point(25, 10), KeyModifiers.None) { DragEffects = effects };
        target.RaiseEvent(e);
        return e;
    }

    private static DataTransfer Payload(params IStorageItem[] files)
    {
        var transfer = new DataTransfer();
        foreach (var file in files) transfer.Add(DataTransferItem.CreateFile(file));
        return transfer;
    }

    // Headless has no desktop storage provider, and Avalonia seals its storage interfaces.
    // Use the pinned framework's real filesystem payload implementation only in the fixture.
    internal static IStorageItem LocalItem(string path) => Assert.IsAssignableFrom<IStorageItem>(
        typeof(IStorageItem).Assembly.GetType("Avalonia.Platform.Storage.FileIO.StorageProviderHelpers", throwOnError: true)!
            .GetMethod("TryCreateBclStorageItem", BindingFlags.Static | BindingFlags.Public)!.Invoke(null, [path]));

    private sealed class Files : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("psa-drop-");
        public DirectoryInfo Workspace { get; }
        public DirectoryInfo Other { get; }
        public string Script { get; }
        public string Note { get; }

        public Files()
        {
            Workspace = _root.CreateSubdirectory("Relay workspace");
            Other = _root.CreateSubdirectory("Other folder");
            Script = Path.Combine(Workspace.FullName, "Relay.ps1");
            Note = Path.Combine(Other.FullName, "Notes.md");
            File.WriteAllText(Script, "throw 'opening the source must not execute it'");
            File.WriteAllText(Note, "# background notes");
        }

        public void Dispose() => _root.Delete(recursive: true);
    }

    internal sealed class PendingDropRead(string gated) : IWorkspaceFileService
    {
        private readonly WorkspaceFileService _files = new();
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<string?> ReadTextWithinLimitAsync(string path, int maxCharacters, CancellationToken cancellationToken = default)
        {
            await WaitIfGatedAsync(path, cancellationToken);
            return await _files.ReadTextWithinLimitAsync(path, maxCharacters, cancellationToken);
        }

        public async Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string directoryPath, CancellationToken cancellationToken = default)
        {
            await WaitIfGatedAsync(directoryPath, cancellationToken);
            return await _files.GetEntriesAsync(directoryPath, cancellationToken);
        }

        private async Task WaitIfGatedAsync(string path, CancellationToken cancellationToken)
        {
            if (path == gated)
            {
                Entered.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
        }

        public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default) =>
            _files.ReadAllTextAsync(path, cancellationToken);
        public Task WriteAllTextAsync(string path, string content, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string path, string expectedText, string content,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task CreateNewTextAsync(string path, string content, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
