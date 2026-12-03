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
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RangeReviewListsOnlyIndependentEntriesAndKeepsBothDirtyTabs(bool keyboard)
    {
        var temp = Directory.CreateTempSubdirectory("psa-trash-selection-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var root = temp.CreateSubdirectory("Workspace");
            var recovery = temp.CreateSubdirectory("Recovery");
            var folder = root.CreateSubdirectory("01 Archive Surveys");
            var child = Path.Combine(folder.FullName, "02 Coastal Relay.ps1");
            var notes = Path.Combine(root.FullName, "03 Calibration Notes.ps1");
            var keep = Path.Combine(root.FullName, "04 Keep.ps1");
            await File.WriteAllTextAsync(child, "'Coastal relay'", token);
            await File.WriteAllTextAsync(notes, "'Calibration notes'", token);
            await File.WriteAllTextAsync(keep, "'Unselected'", token);
            var trash = new TestTrash(recovery.FullName);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
                services.AddSingleton<IWorkspaceTrashService>(trash));
            var vm = shell.ViewModel;
            var window = shell.Window;
            await vm.OpenFolderAsync(root.FullName, token);
            await vm.OpenDocumentFromPathAsync(child, token);
            var draft = vm.SelectedDocument!;
            draft.Text = "'Draft coastal relay'";
            await vm.OpenDocumentFromPathAsync(notes, token);
            var second = vm.SelectedDocument!;
            second.Text = "'Draft calibration'";

            var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
            var first = vm.FileExplorerItems.Single(item => item.FullPath == folder.FullName);
            first.IsExpanded = true;
            await UiTestHost.WaitForAsync(() => first.ChildrenLoaded && tree.TreeContainerFromItem(first.Children.Single()) is { IsEffectivelyVisible: true });
            var row = Assert.IsType<TreeViewItem>(tree.TreeContainerFromItem(first));
            tree.SelectedItem = first;
            Assert.True(row.Focus(NavigationMethod.Tab));
            Press(window, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
            Press(window, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
            await UiTestHost.WaitForAsync(() => tree.SelectedItems.Count == 3);
            Assert.Equal(new[] { folder.FullName, child, notes }, tree.SelectedItems.Cast<FileExplorerItemViewModel>().Select(item => item.FullPath));
            if (keyboard)
            {
                if (OperatingSystem.IsMacOS()) Press(window, Key.Back, PhysicalKey.Backspace, RawInputModifiers.Meta);
                else Press(window, Key.Delete, PhysicalKey.Delete, RawInputModifiers.None);
            }
            else
            {
                Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
                var last = Assert.IsType<TreeViewItem>(tree.TreeContainerFromItem(vm.FileExplorerItems.Single(item => item.FullPath == notes)));
                await UiTestHost.WaitForAsync(() => last.ContextMenu?.IsOpen == true);
                var action = last.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Move Selected Items to Trash..."));
                Assert.True(action.IsEffectivelyEnabled);
                action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                last.ContextMenu?.Close();
            }
            var dialog = await DialogAsync(window);
            dialog.Width = dialog.MinWidth;
            var review = Assert.IsType<ExplorerTrashReview>(dialog.DataContext);
            Assert.Equal([folder.Name, Path.GetFileName(notes)], review.Entries.Select(entry => entry.RelativePath));
            Assert.All(review.Tabs, entry => Assert.Equal("Unsaved edits", entry.State));
            Assert.Equal(2, review.Tabs.Count);
            Assert.Empty(trash.ValidatedPaths);
            Assert.Equal(0, trash.MoveCount);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "explorer-trash-selection-review.png", shell.ContentRoot)));

            Click(dialog, "ExplorerTrashConfirm");
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.SelectedFileExplorerItem?.FullPath == keep);
            Assert.Equal([folder.FullName, notes], trash.ValidatedPaths);
            Assert.Equal(trash.ValidatedPaths, trash.MovedPaths);
            Assert.False(File.Exists(notes));
            Assert.False(Directory.Exists(folder.FullName));
            Assert.True(File.Exists(keep));
            Assert.Equal("'Coastal relay'", await File.ReadAllTextAsync(Path.Combine(recovery.FullName, folder.Name, Path.GetFileName(child)), token));
            Assert.Equal("'Calibration notes'", await File.ReadAllTextAsync(Path.Combine(recovery.FullName, Path.GetFileName(notes)), token));
            Assert.Same(second, vm.SelectedDocument);
            Assert.Contains(draft, vm.Documents);
            Assert.Equal(("'Draft coastal relay'", OpenDocumentDiskState.Missing), (draft.Text, draft.DiskState));
            Assert.Equal(("'Draft calibration'", OpenDocumentDiskState.Missing), (second.Text, second.DiskState));
        }
        finally { temp.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task FullReviewKeepsFooterReachableAndAChangedSelectionCannotMoveAnything()
    {
        var temp = Directory.CreateTempSubdirectory("psa-trash-long-review-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var root = temp.CreateSubdirectory("Workspace");
            var trash = new TestTrash(temp.CreateSubdirectory("Recovery").FullName);
            var paths = Enumerable.Range(1, MainWindowViewModel.ExplorerTransferLimit + 1).Select(index =>
                Path.Combine(root.FullName, $"Survey {index:D2}.ps1")).ToArray();
            foreach (var path in paths) await File.WriteAllTextAsync(path, "'Survey'", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
                services.AddSingleton<IWorkspaceTrashService>(trash));
            var vm = shell.ViewModel;
            await vm.OpenFolderAsync(root.FullName, token);
            Assert.Null(await vm.ReviewExplorerTrashAsync(vm.FileExplorerItems));
            Assert.Contains("up to 24", vm.StatusText);
            foreach (var path in paths[..8]) await vm.OpenDocumentFromPathAsync(path, token);
            var current = true;
            var opening = shell.Window.ShowExplorerTrashAsync(vm.FileExplorerItems.Take(24).ToArray(), () => current);
            var dialog = await DialogAsync(shell.Window);
            dialog.Width = dialog.MinWidth;
            var confirm = dialog.FindControl<Button>("ExplorerTrashConfirm")!;
            var close = dialog.FindControl<Button>("ExplorerTrashCancel")!;
            await UiTestHost.WaitForAsync(() => close.IsFocused && confirm.Bounds.Height > 0);
            current = false;
            Click(dialog, "ExplorerTrashConfirm");
            var notice = dialog.FindControl<TextBlock>("ExplorerTrashError")!;
            await UiTestHost.WaitForAsync(() => Equals(close.Content, "Close") && close.IsFocused);
            Assert.Contains("Nothing was moved.", notice.Text);
            Assert.Empty(trash.ValidatedPaths);
            Assert.Equal(0, trash.MoveCount);
            foreach (var path in paths) Assert.True(File.Exists(path));
            var footer = close.TranslatePoint(default, dialog)!.Value;
            Assert.True(footer.Y + close.Bounds.Height <= dialog.ClientSize.Height);
            var right = confirm.TranslatePoint(default, dialog)!.Value;
            Assert.True(right.X + confirm.Bounds.Width <= dialog.ClientSize.Width);
            Assert.False(new Rect(footer, close.Bounds.Size).Intersects(new Rect(right, confirm.Bounds.Size)));
            Click(dialog, "ExplorerTrashCancel");
            await opening;
        }
        finally { temp.Delete(recursive: true); }
    }

    [AvaloniaTheory]
    [InlineData("validation")]
    [InlineData("move")]
    [InlineData("stop")]
    public async Task BatchReportsExactlyWhatMovedAndDoesNotRetryAConsumedReview(string failure)
    {
        var temp = Directory.CreateTempSubdirectory("psa-trash-partial-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var root = temp.CreateSubdirectory("Workspace");
            var recovery = temp.CreateSubdirectory("Recovery");
            var a = Path.Combine(root.FullName, "A.ps1");
            var b = Path.Combine(root.FullName, "B.ps1");
            await File.WriteAllTextAsync(a, "'A'", token);
            await File.WriteAllTextAsync(b, "'B'", token);
            var firstRecycled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var trash = new TestTrash(recovery.FullName)
            {
                RejectValidationPath = failure == "validation" ? b : null,
                RejectMovePath = failure == "move" ? b : null,
                AfterMove = failure == "stop" ? _ => { firstRecycled.TrySetResult(); return release.Task; } : null
            };
            await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
                services.AddSingleton<IWorkspaceTrashService>(trash));
            var vm = shell.ViewModel;
            await vm.OpenFolderAsync(root.FullName, token);
            await vm.OpenDocumentFromPathAsync(a, token);
            var first = vm.SelectedDocument!;
            await vm.OpenDocumentFromPathAsync(b, token);
            var second = vm.SelectedDocument!;
            var selected = vm.FileExplorerItems.Where(row => !row.IsDirectory).ToArray();
            var opening = shell.Window.ShowExplorerTrashAsync(selected, selectionIsCurrent: null);
            var dialog = await DialogAsync(shell.Window);
            Click(dialog, "ExplorerTrashConfirm");
            if (failure == "stop")
            {
                await firstRecycled.Task.WaitAsync(token);
                Click(dialog, "ExplorerTrashCancel");
                release.TrySetResult();
            }
            var note = dialog.FindControl<TextBlock>("ExplorerTrashError")!;
            var close = dialog.FindControl<Button>("ExplorerTrashCancel")!;
            await UiTestHost.WaitForAsync(() => Equals(close.Content, "Close"));
            Assert.Equal([a, b], trash.ValidatedPaths);
            Assert.Contains(failure == "validation" ? "Nothing was moved." : "Moved 1 of 2 items to Trash.", note.Text);
            Assert.Equal(note.Text, vm.StatusText);
            Assert.True(File.Exists(b));
            Assert.False(second.CanSaveMissingDocument);
            if (failure == "validation")
            {
                Assert.Empty(trash.MovedPaths);
                Assert.True(File.Exists(a));
            }
            else
            {
                Assert.Equal([a], trash.MovedPaths);
                Assert.False(File.Exists(a));
                Assert.True(first.CanSaveMissingDocument);
                Assert.Contains(vm.FileExplorerItems, row => row.FullPath == b);
                Assert.DoesNotContain(vm.FileExplorerItems, row => row.FullPath == a);
            }
            var calls = trash.MoveCount;
            Click(dialog, "ExplorerTrashConfirm");
            Assert.Equal(calls, trash.MoveCount);
            Click(dialog, "ExplorerTrashCancel");
            await opening;
        }
        finally { temp.Delete(recursive: true); }
    }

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

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }

    private sealed class TestTrash(string recoveryRoot) : IWorkspaceTrashService
    {
        public bool IsSupported => true;
        public bool Reject { get; init; }
        public string? RejectValidationPath { get; init; }
        public string? RejectMovePath { get; init; }
        public Func<string, Task>? AfterMove { get; init; }
        public int MoveCount { get; private set; }
        public List<string> ValidatedPaths { get; } = [];
        public List<string> MovedPaths { get; } = [];

        public Task<WorkspaceTrashTicket> InspectAsync(string workspace, IReadOnlyList<string> segments, bool directory,
            CancellationToken cancellationToken) => Task.FromResult<WorkspaceTrashTicket>(new Ticket(
                Path.Combine(workspace, Path.Combine(segments.ToArray())), directory));

        public Task ValidateAsync(WorkspaceTrashTicket ticket, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var selected = Assert.IsType<Ticket>(ticket);
            ValidatedPaths.Add(selected.Path);
            if (selected.Path == RejectValidationPath) throw new IOException("The item changed on disk.");
            return Task.CompletedTask;
        }

        public Task MoveAsync(WorkspaceTrashTicket ticket, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            MoveCount++;
            var selected = Assert.IsType<Ticket>(ticket);
            if (Reject || selected.Path == RejectMovePath) throw new IOException("Trash unavailable for this volume.");
            var target = Path.Combine(recoveryRoot, Path.GetFileName(selected.Path));
            if (selected.IsDirectory) Directory.Move(selected.Path, target);
            else File.Move(selected.Path, target);
            MovedPaths.Add(selected.Path);
            return AfterMove?.Invoke(selected.Path) ?? Task.CompletedTask;
        }

        private sealed record Ticket(string Path, bool IsDirectory) : WorkspaceTrashTicket;
    }
}
