using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerClipboardImportTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Check [staging].ps1", true)]
    [InlineData("Caf\u00E9 (draft).ps1", true)]
    [InlineData(".tooling", true)]
    [InlineData("C:\\Change.ps1", false)]
    [InlineData("Layouts/Deep", false)]
    [InlineData("Notes ", false)]
    [InlineData("CON.txt", false)]
    [InlineData("lpt\u00B2.ps1", false)]
    public void ImportedNamesAllowOrdinaryDesktopNamesButNotPathSyntax(string name, bool accepted) =>
        Assert.Equal(accepted, WorkspaceEntryName.CanImport(name));

    [AvaloniaFact]
    public async Task ExplorerPasteReviewsMixedFileClipboardDataAndImportsWithoutOpeningOrRunningIt()
    {
        using var files = new Files();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 945;
        window.Height = 700;
        window.SetSidebarPaneWidth(180);
        await vm.OpenFolderAsync(files.Workspace, Token);
        var selected = vm.SelectedDocument!;
        selected.Text = "# keep the unsaved draft";
        var clipboard = window.Clipboard!;
        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateText("This text is not a part of the file import."));
        data.Add(DataTransferItem.CreateFile(ExternalWorkspaceDropUiTests.LocalItem(files.Script)));
        data.Add(DataTransferItem.CreateFile(ExternalWorkspaceDropUiTests.LocalItem(files.NestedScript)));
        data.Add(DataTransferItem.CreateFile(ExternalWorkspaceDropUiTests.LocalItem(files.Folder)));
        await clipboard.SetDataAsync(data);
        try
        {
            var target = Assert.Single(vm.FileExplorerItems, item => item.FullPath == files.Target);
            var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
            TreeViewItem? FindRow() => tree.GetVisualDescendants().OfType<TreeViewItem>()
                .SingleOrDefault(row => ReferenceEquals(row.DataContext, target) && row.IsEffectivelyVisible);
            await UiTestHost.WaitForAsync(() => FindRow()?.Bounds.Width > 0);
            tree.SelectedItem = target;
            Assert.True(FindRow()!.Focus());
            var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.V, modifier, PhysicalKey.V, null);
            window.KeyRelease(Key.V, modifier, PhysicalKey.V, null);
            var dialog = await WaitForReviewAsync(window);
            var review = Assert.IsType<ExplorerClipboardReview>(dialog.DataContext);
            Assert.Equal(files.Target, review.Destination);
            Assert.Equal(["Check [staging].ps1", "Layouts"], review.Entries.Select(item => item.Name));
            Assert.Empty(Directory.EnumerateFileSystemEntries(files.Target));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "explorer-clipboard-import-review.png", shell.ContentRoot)));
            Click(dialog.FindControl<Button>("ClipboardImportCopy")!);
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.StatusText.StartsWith("Imported 2 items", StringComparison.Ordinal));
            Assert.Equal(Files.ScriptText, await File.ReadAllTextAsync(Path.Combine(files.Target, "Check [staging].ps1"), Token));
            Assert.Equal(Files.NestedText, await File.ReadAllTextAsync(Path.Combine(files.Target, "Layouts", "survey.psd1"), Token));
            Assert.True(Directory.Exists(Path.Combine(files.Target, "Layouts", "Empty")));
            Assert.Equal(2, Directory.EnumerateFileSystemEntries(files.Target).Count());
            Assert.True(File.Exists(files.Script));
            Assert.True(File.Exists(files.NestedScript));
            Assert.Same(selected, vm.SelectedDocument);
            Assert.Equal("# keep the unsaved draft", selected.Text);
            Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
        }
        finally { await clipboard.ClearAsync(); }
    }

    [AvaloniaFact]
    public async Task PasteIgnoresPathTextAndRechecksAllDestinationNamesBeforePublishingAnything()
    {
        using var files = new Files();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        await vm.OpenFolderAsync(files.Workspace, Token);
        var paste = window.FindControl<MenuItem>("PasteClipboardIntoWorkspaceMenuItem")!;
        var clipboard = window.Clipboard!;
        try
        {
            await clipboard.SetTextAsync(files.Script);
            await window.ShowExplorerClipboardImportAsync(null).WaitAsync(TimeSpan.FromSeconds(10), Token);
            Assert.Empty(window.OwnedWindows.OfType<ExplorerClipboardWindow>());
            Assert.False(File.Exists(Path.Combine(files.Workspace, "Check [staging].ps1")));

            await clipboard.SetFilesAsync([ExternalWorkspaceDropUiTests.LocalItem(files.Script),
                ExternalWorkspaceDropUiTests.LocalItem(files.Folder)]);
            paste.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var review = await WaitForReviewAsync(window);
            var occupied = Directory.CreateDirectory(Path.Combine(files.Workspace, "Layouts"));
            Click(review.FindControl<Button>("ClipboardImportCopy")!);
            var notice = review.FindControl<TextBlock>("ClipboardImportNotice")!;
            await UiTestHost.WaitForAsync(() => notice.Text?.Contains("No items were copied", StringComparison.Ordinal) == true);
            Assert.False(File.Exists(Path.Combine(files.Workspace, "Check [staging].ps1")));
            Assert.Empty(occupied.EnumerateFileSystemInfos());
            Click(review.FindControl<Button>("ClipboardImportCancel")!);
        }
        finally { await clipboard.ClearAsync(); }
    }

    [AvaloniaFact]
    public async Task ChangedWorkspaceRetiresTheApprovedDestination()
    {
        using var files = new Files();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(files.Workspace, Token);
        var prepare = vm.CaptureExplorerClipboardImport(null)!;
        var review = prepare([new(files.Script, false)])!;
        var next = Directory.CreateDirectory(Path.Combine(files.Input, "Other workspace"));
        await vm.OpenFolderAsync(next.FullName, Token);
        Assert.Contains("destination changed", await review.Apply(Token), StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(files.Workspace, "Check [staging].ps1")));
        Assert.Empty(next.EnumerateFileSystemInfos());
    }

    [AvaloniaFact]
    public async Task StopKeepsPublishedCopiesAndDoesNotStartAnotherItem()
    {
        using var files = new Files();
        var service = new PausableImport();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(service));
        var (window, vm) = (shell.Window, shell.ViewModel);
        await vm.OpenFolderAsync(files.Workspace, Token);
        var clipboard = window.Clipboard!;
        await clipboard.SetFilesAsync([ExternalWorkspaceDropUiTests.LocalItem(files.Script),
            ExternalWorkspaceDropUiTests.LocalItem(files.Folder)]);
        try
        {
            window.FindControl<MenuItem>("PasteClipboardIntoWorkspaceMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var dialog = await WaitForReviewAsync(window);
            Click(dialog.FindControl<Button>("ClipboardImportCopy")!);
            await service.SecondItemEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
            Assert.True(File.Exists(Path.Combine(files.Workspace, "Check [staging].ps1")));
            var stop = dialog.FindControl<Button>("ClipboardImportCancel")!;
            Assert.Equal("Stop", stop.Content);
            Click(stop);
            var notice = dialog.FindControl<TextBlock>("ClipboardImportNotice")!;
            await UiTestHost.WaitForAsync(() => notice.Text?.Contains("Copied 1 of 2", StringComparison.Ordinal) == true && stop.IsEnabled);
            Assert.False(Directory.Exists(Path.Combine(files.Workspace, "Layouts")));
            Assert.True(File.Exists(files.Script));
            Assert.True(Directory.Exists(files.Folder));
            Assert.Contains(vm.FileExplorerItems, item => item.Name == "Check [staging].ps1");
            Click(stop);
        }
        finally { await clipboard.ClearAsync(); }
    }

    [Fact]
    public async Task ImportsOrdinaryFilesAcrossRootsWithoutOverwritingOrLeavingStagingItems()
    {
        using var files = new Files();
        var service = new WorkspaceFileService();
        await service.ImportLocalEntryAsync(files.Script, false, files.Workspace, ["Intake"], "Copy.ps1", Token);
        await service.ImportLocalEntryAsync(files.Folder, true, files.Workspace, ["Intake"], "Layouts", Token);
        var copied = Path.Combine(files.Target, "Copy.ps1");
        Assert.Equal(Files.ScriptText, await File.ReadAllTextAsync(copied, Token));
        Assert.Equal(Files.NestedText, await File.ReadAllTextAsync(Path.Combine(files.Target, "Layouts", "survey.psd1"), Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.ImportLocalEntryAsync(files.Script, false, files.Workspace, ["Intake"], "Canceled.ps1", new(true)));
        await Assert.ThrowsAsync<IOException>(() => service.ImportLocalEntryAsync(files.NestedScript, false, files.Workspace,
            ["Intake"], "Copy.ps1", Token));
        Assert.Equal(Files.ScriptText, await File.ReadAllTextAsync(copied, Token));
        Assert.Equal(2, Directory.EnumerateFileSystemEntries(files.Target).Count());
    }

    [Fact]
    public async Task ImportsRejectLinksSpecialEntriesAndCopyingAnAncestorIntoTheWorkspace()
    {
        using var files = new Files();
        var service = new WorkspaceFileService();
        var workspaceParent = Directory.GetParent(files.Workspace)!.FullName;
        await Assert.ThrowsAsync<IOException>(() => service.ImportLocalEntryAsync(workspaceParent, true, files.Workspace, ["Intake"], "Recursive", Token));
        if (!OperatingSystem.IsWindows())
        {
            var link = Path.Combine(files.Input, "link.ps1");
            File.CreateSymbolicLink(link, files.Script);
            var directoryLink = Path.Combine(files.Input, "Shortcut");
            Directory.CreateSymbolicLink(directoryLink, files.Folder);
            var nestedLink = Path.Combine(files.Folder, "nested.ps1");
            File.CreateSymbolicLink(nestedLink, files.Script);
            await Assert.ThrowsAsync<IOException>(() => service.ImportLocalEntryAsync(link, false, files.Workspace, ["Intake"], "Link.ps1", Token));
            await Assert.ThrowsAsync<IOException>(() => service.ImportLocalEntryAsync(Path.Combine(directoryLink, "survey.psd1"),
                false, files.Workspace, ["Intake"], "survey.psd1", Token));
            await Assert.ThrowsAsync<IOException>(() => service.ImportLocalEntryAsync(files.Folder, true, files.Workspace, ["Intake"], "Layouts", Token));
        }
        Assert.Empty(Directory.EnumerateFileSystemEntries(files.Target));
    }

    private static async Task<ExplorerClipboardWindow> WaitForReviewAsync(Window owner)
    {
        await UiTestHost.WaitForAsync(() => owner.OwnedWindows.OfType<ExplorerClipboardWindow>().Any(dialog => dialog.IsVisible &&
            dialog.FindControl<Button>("ClipboardImportCopy")?.Bounds.Width > 0));
        return Assert.Single(owner.OwnedWindows.OfType<ExplorerClipboardWindow>());
    }

    private static void Click(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseDown(at, MouseButton.Left);
        top.MouseUp(at, MouseButton.Left);
    }

    private sealed class Files : IDisposable
    {
        private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("psa-clipboard-");
        internal const string ScriptText = "throw 'importing a script must not run it'\n";
        internal const string NestedText = "@{ Mode = 'Survey' }\n";
        internal string Workspace { get; }
        internal string Input { get; }
        internal string Target { get; }
        internal string Script { get; }
        internal string Folder { get; }
        internal string NestedScript { get; }

        internal Files()
        {
            Workspace = _temp.CreateSubdirectory("Survey workspace").FullName;
            Input = _temp.CreateSubdirectory("External path").FullName;
            Target = Directory.CreateDirectory(Path.Combine(Workspace, "Intake")).FullName;
            Script = Path.Combine(Input, "Check [staging].ps1");
            Folder = Directory.CreateDirectory(Path.Combine(Input, "Layouts")).FullName;
            NestedScript = Path.Combine(Folder, "survey.psd1");
            Directory.CreateDirectory(Path.Combine(Folder, "Empty"));
            File.WriteAllText(Script, ScriptText);
            File.WriteAllText(NestedScript, NestedText);
        }

        public void Dispose() => _temp.Delete(recursive: true);
    }

    private sealed class PausableImport : IWorkspaceFileService
    {
        private readonly WorkspaceFileService _files = new();
        public TaskCompletionSource SecondItemEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task ImportLocalEntryAsync(string sourcePath, bool isDirectory, string workspaceRoot,
            IReadOnlyList<string> destinationParent, string name, CancellationToken cancellationToken = default)
        {
            if (isDirectory)
            {
                SecondItemEntered.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            await _files.ImportLocalEntryAsync(sourcePath, isDirectory, workspaceRoot, destinationParent, name, cancellationToken);
        }

        public Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string directoryPath, CancellationToken cancellationToken = default) =>
            _files.GetEntriesAsync(directoryPath, cancellationToken);
        public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default) =>
            _files.ReadAllTextAsync(path, cancellationToken);
        public Task WriteAllTextAsync(string path, string content, CancellationToken cancellationToken = default) =>
            _files.WriteAllTextAsync(path, content, cancellationToken);
        public Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string path, string expectedText, string content,
            CancellationToken cancellationToken = default) =>
            _files.WriteExistingTextIfUnchangedAsync(path, expectedText, content, cancellationToken);
        public Task CreateNewTextAsync(string path, string content, CancellationToken cancellationToken = default) =>
            _files.CreateNewTextAsync(path, content, cancellationToken);
    }
}
