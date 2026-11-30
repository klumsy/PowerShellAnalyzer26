using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerWorkspaceUiTests
{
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

    private sealed class WorkspacePaths : IDisposable
    {
        public DirectoryInfo Root { get; } = Directory.CreateTempSubdirectory("psa-workspace-ui-");
        public void Dispose() => Root.Delete(recursive: true);
    }

    private sealed class GatedFileService(string delayedPath) : IWorkspaceFileService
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
                Started.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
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
}
