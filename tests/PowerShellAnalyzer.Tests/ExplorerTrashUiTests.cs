using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerTrashUiTests
{
    [AvaloniaFact]
    public async Task KeyboardReviewKeepsOpenDraftsAndMovesOnlyTheConfirmedFolder()
    {
        var folder = Directory.CreateTempSubdirectory("psa-trash-ui-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var root = folder.CreateSubdirectory("Workspace");
            var recovery = folder.CreateSubdirectory("TestRecovery");
            var source = root.CreateSubdirectory("Field Surveys");
            var neighbor = root.CreateSubdirectory("Next Review");
            var path = Path.Combine(source.FullName, "Station.ps1");
            var other = Path.Combine(source.FullName, "Routing.ps1");
            await File.WriteAllTextAsync(path, "'saved station'", token);
            await File.WriteAllTextAsync(other, "'saved routing'", token);
            var trash = new TestTrash(recovery.FullName);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
                services.AddSingleton<IWorkspaceTrashService>(trash));
            var vm = shell.ViewModel;
            var owner = shell.Window;
            await vm.OpenFolderAsync(root.FullName, token);
            await vm.OpenDocumentFromPathAsync(other, token);
            var clean = vm.SelectedDocument!;
            await vm.OpenDocumentFromPathAsync(path, token);
            var draft = vm.SelectedDocument!;
            draft.Text = "'new station draft'";
            var item = Assert.Single(vm.FileExplorerItems, row => row.FullPath == source.FullName);
            vm.SelectedFileExplorerItem = item;
            Assert.True(vm.StageExplorerTransfer(item, cut: true));
            var tree = UiTestHost.FindRequiredDescendant<TreeView>(owner, "SidebarExplorerTree");
            TreeViewItem? row = null;
            await UiTestHost.WaitForAsync(() => (row = tree.GetVisualDescendants().OfType<TreeViewItem>()
                .SingleOrDefault(entry => ReferenceEquals(entry.DataContext, item))) is { IsEffectivelyVisible: true });
            Assert.True(row!.Focus());
            var key = OperatingSystem.IsMacOS() ? Key.Back : Key.Delete;
            var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.None;
            var physical = OperatingSystem.IsMacOS() ? PhysicalKey.Backspace : PhysicalKey.Delete;
            owner.KeyPress(key, modifier, physical, null);
            owner.KeyRelease(key, modifier, physical, null);

            var dialog = await DialogAsync(owner);
            var review = Assert.IsType<ExplorerTrashReview>(dialog.DataContext);
            Assert.Equal("Field Surveys", review.RelativePath);
            Assert.True(review.IsDirectory);
            Assert.Equal(["Open", "Unsaved edits"], review.Tabs.Select(tab => tab.State));
            var cancel = dialog.FindControl<Button>("ExplorerTrashCancel")!;
            await UiTestHost.WaitForAsync(() => cancel.IsFocused);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "explorer-trash-open-drafts.png", shell.ContentRoot)));
            Assert.Equal(0, trash.MoveCount);

            Click(dialog, "ExplorerTrashConfirm");
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.SelectedFileExplorerItem?.FullPath == neighbor.FullName);
            Assert.Equal(1, trash.MoveCount);
            Assert.False(Directory.Exists(source.FullName));
            Assert.False(vm.HasExplorerTransfer);
            Assert.Contains(draft, vm.Documents);
            Assert.Contains(clean, vm.Documents);
            Assert.Equal(path, draft.SourcePath);
            Assert.Equal("'new station draft'", draft.Text);
            Assert.True(draft.IsDirty);
            Assert.False(clean.IsDirty);
            Assert.Equal(OpenDocumentDiskState.Missing, draft.DiskState);
            Assert.Equal(OpenDocumentDiskState.Missing, clean.DiskState);
            Assert.Equal("'saved station'", await File.ReadAllTextAsync(Path.Combine(recovery.FullName, source.Name, "Station.ps1"), token));
            Assert.Equal("'saved routing'", await File.ReadAllTextAsync(Path.Combine(recovery.FullName, source.Name, "Routing.ps1"), token));
            Assert.Empty(vm.SelectedRunspace!.TranscriptBlocks.Where(block => block.HasCommandText));
        }
        finally { folder.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task CancelDirtyRevisionAndBackendFailureLeaveTheOriginalInPlace()
    {
        var root = Directory.CreateTempSubdirectory("psa-trash-guard-ui-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var path = Path.Combine(root.FullName, "Route.ps1");
            await File.WriteAllTextAsync(path, "'saved'", token);
            var trash = new TestTrash(root.FullName) { Reject = true };
            await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
                services.AddSingleton<IWorkspaceTrashService>(trash));
            var vm = shell.ViewModel;
            await vm.OpenFolderAsync(root.FullName, token);
            await vm.OpenDocumentFromPathAsync(path, token);
            var draft = vm.SelectedDocument!;
            var item = Assert.Single(vm.FileExplorerItems);
            var first = shell.Window.ShowExplorerTrashAsync(item);
            var dialog = await DialogAsync(shell.Window);
            Click(dialog, "ExplorerTrashCancel");
            await first;
            Assert.Equal(0, trash.MoveCount);

            var second = shell.Window.ShowExplorerTrashAsync(item);
            dialog = await DialogAsync(shell.Window);
            draft.Text = "'edited after review'";
            Click(dialog, "ExplorerTrashConfirm");
            var error = dialog.FindControl<TextBlock>("ExplorerTrashError")!;
            await UiTestHost.WaitForAsync(() => error.IsEffectivelyVisible);
            Assert.Contains("affected tab changed", error.Text);
            Assert.Equal(0, trash.MoveCount);
            dialog.Close();
            await second;

            var third = shell.Window.ShowExplorerTrashAsync(item);
            dialog = await DialogAsync(shell.Window);
            Click(dialog, "ExplorerTrashConfirm");
            error = dialog.FindControl<TextBlock>("ExplorerTrashError")!;
            await UiTestHost.WaitForAsync(() => error.IsEffectivelyVisible);
            Assert.Contains("Trash unavailable", error.Text);
            Assert.Equal(1, trash.MoveCount);
            Assert.Equal("'saved'", await File.ReadAllTextAsync(path, token));
            Assert.Equal("'edited after review'", draft.Text);
            Assert.False(draft.CanSaveMissingDocument);
            dialog.Close();
            await third;
        }
        finally { root.Delete(recursive: true); }
    }

    private static async Task<ExplorerTrashWindow> DialogAsync(Window owner)
    {
        await UiTestHost.WaitForAsync(() => owner.OwnedWindows.OfType<ExplorerTrashWindow>().Any(window => window.IsVisible));
        return Assert.Single(owner.OwnedWindows.OfType<ExplorerTrashWindow>(), window => window.IsVisible);
    }

    private static void Click(Window owner, string control) =>
        owner.FindControl<Button>(control)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private sealed class TestTrash(string recoveryRoot) : IWorkspaceTrashService
    {
        public bool IsSupported => true;
        public bool Reject { get; init; }
        public int MoveCount { get; private set; }

        public Task<WorkspaceTrashTicket> InspectAsync(string workspace, IReadOnlyList<string> segments, bool directory,
            CancellationToken cancellationToken) => Task.FromResult<WorkspaceTrashTicket>(new Ticket(
                Path.Combine(workspace, Path.Combine(segments.ToArray())), directory));

        public Task MoveAsync(WorkspaceTrashTicket ticket, CancellationToken cancellationToken)
        {
            MoveCount++;
            if (Reject) throw new IOException("Trash unavailable for this volume.");
            var selected = Assert.IsType<Ticket>(ticket);
            var target = Path.Combine(recoveryRoot, Path.GetFileName(selected.Path));
            if (selected.IsDirectory) Directory.Move(selected.Path, target);
            else File.Move(selected.Path, target);
            return Task.CompletedTask;
        }

        private sealed record Ticket(string Path, bool IsDirectory) : WorkspaceTrashTicket;
    }
}
