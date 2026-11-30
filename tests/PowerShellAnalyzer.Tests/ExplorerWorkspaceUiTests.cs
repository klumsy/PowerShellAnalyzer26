using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerWorkspaceUiTests
{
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
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string directoryPath, CancellationToken cancellationToken = default)
        {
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

        public Task CreateNewTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            _inner.CreateNewTextAsync(filePath, content, cancellationToken);
    }
}
