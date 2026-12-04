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

public sealed class ExplorerGitUiTests
{
    [AvaloniaFact(Skip = "Git is not installed on PATH.", SkipUnless = nameof(GitAvailable))]
    public async Task ReviewsChangesOutsideExpandedRowsAndKeepsDraftsAndTheIndexUnchanged()
    {
        if (!WorkspaceTextSearchTests.HasAnchoredFolderSearch) return;
        using var fixture = new WorkspaceGitTests.GitFixture();
        var token = TestContext.Current.CancellationToken;
        await fixture.InitializeAsync(token);
        var retired = Path.Combine(fixture.Workspace, "retired.ps1");
        await File.WriteAllTextAsync(retired, "# retired task\n", token);
        await fixture.RunAsync(token, "add", "-A");
        await fixture.RunAsync(token, "commit", "-m", "Add retirement fixture");
        File.Delete(retired);
        var relay = Path.Combine(fixture.Workspace, "relay [local].ps1");
        const string disk = "# committed relay\n$Signal = 20\n";
        const string draft = "# committed relay\n$Signal = 40\n";
        await File.WriteAllTextAsync(relay, "# committed relay\n$Signal = 15\n", token);
        await fixture.RunAsync(token, "add", "area [release]/relay [local].ps1");
        await File.WriteAllTextAsync(relay, disk, token);
        await fixture.RunAsync(token, "mv", "area [release]/apply.ps1", "area [release]/apply now.ps1");
        var notes = Directory.CreateDirectory(Path.Combine(fixture.Workspace, "notes")).FullName;
        var untracked = Path.Combine(notes, "station report.ps1");
        await File.WriteAllTextAsync(untracked, "# new survey\n", token);
        var indexFile = Path.Combine(fixture.Root, ".git", "index");
        var indexBytes = await File.ReadAllBytesAsync(indexFile, token);

        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        await owner.OpenFolderAsync(fixture.Workspace, token);
        await owner.OpenDocumentFromPathAsync(relay, token);
        var document = owner.SelectedDocument!;
        document.Text = draft;
        var menu = window.FindControl<MenuItem>("ExplorerGitChangesMenuItem")!;
        Assert.False(menu.IsEnabled);
        await owner.EnableExplorerGitAsync(fixture.Workspace);
        await UiTestHost.WaitForAsync(() => menu.IsEnabled && owner.ExplorerGitStatus?.Entries.Count == 4);
        var folder = Assert.Single(owner.FileExplorerItems, entry => entry.FullPath == notes);
        Assert.False(folder.ChildrenLoaded);
        var gitButton = UiTestHost.FindRequiredDescendant<Button>(window, "ExplorerGitButton");
        var flyout = Assert.IsType<Flyout>(gitButton.Flyout);
        flyout.ShowAt(gitButton);
        var flyoutContent = Assert.IsType<StackPanel>(flyout.Content);
        var review = Assert.Single(flyoutContent.GetVisualDescendants().OfType<Button>(), item => item.Name == "ReviewExplorerGitChanges");
        await UiTestHost.WaitForAsync(() => review.IsEffectivelyVisible);
        review.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        var dialog = Assert.Single(window.OwnedWindows.OfType<ExplorerGitChangesWindow>());
        dialog.Width = 620;
        dialog.Height = 410;
        var model = Assert.IsType<ExplorerGitChangesViewModel>(dialog.DataContext);
        var list = dialog.FindControl<ListBox>("GitChangesList")!;
        var query = dialog.FindControl<TextBox>("GitChangesQuery")!;
        var state = dialog.FindControl<ComboBox>("GitChangesFilter")!;
        await UiTestHost.WaitForAsync(() => query.IsFocused && list.ItemCount == 4 && dialog.ClientSize.Width == 620);
        Assert.False(folder.ChildrenLoaded);
        Assert.Equal(2, model.Rows.Count(row => row.HasStagedChange));
        Assert.Equal(3, model.Rows.Count(row => row.HasWorkingTreeChange));
        state.SelectedItem = model.Filters.Single(filter => filter.Title == "Staged");
        await UiTestHost.WaitForAsync(() => list.ItemCount == 2);
        query.Text = "apply.ps1";
        await UiTestHost.WaitForAsync(() => list.ItemCount == 1 && model.Selected?.Path == "apply now.ps1");
        Assert.Equal("Previous path: apply.ps1", model.SelectedDetail);
        query.Text = "";
        state.SelectedItem = model.Filters[0];
        await UiTestHost.WaitForAsync(() => list.ItemCount == 4);
        var header = dialog.FindControl<TextBlock>("GitChangesStagedHeader")!;
        var cell = list.GetVisualDescendants().OfType<TextBlock>().First(item => item.Name == "GitChangeStagedValue");
        Assert.InRange(Math.Abs(header.TranslatePoint(default, dialog)!.Value.X -
            cell.TranslatePoint(default, dialog)!.Value.X), 0, 1);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "explorer-git-changes.png", shell.ContentRoot)));

        query.Text = "relay [local]";
        await UiTestHost.WaitForAsync(() => model.Selected?.Path == "relay [local].ps1");
        var comparison = await CompareAsync();
        var captured = Assert.IsType<ExplorerFileComparisonViewModel>(comparison.DataContext);
        await UiTestHost.WaitForAsync(() => captured.Rows.Count > 0);
        Assert.Equal("Current (unsaved draft)", captured.CurrentLabel);
        Assert.Contains(captured.Rows, row => row.IsAdded && row.Text == "$Signal = 40");
        Assert.DoesNotContain(captured.Rows, row => row.Text == "$Signal = 15" || row.Text == "$Signal = 20");
        comparison.Close();
        await UiTestHost.WaitForAsync(() => query.IsFocused);

        query.Text = "retired";
        await UiTestHost.WaitForAsync(() => model.Selected?.IsDeleted == true);
        Assert.False(model.CanReveal);
        var deleted = await CompareAsync();
        var deletedPreview = Assert.IsType<ExplorerFileComparisonViewModel>(deleted.DataContext);
        await UiTestHost.WaitForAsync(() => deletedPreview.Rows.Count > 0);
        Assert.Equal("Current (deleted at Git scan)", deletedPreview.CurrentLabel);
        Assert.Contains(deletedPreview.Rows, row => row.IsRemoved && row.Text == "# retired task");
        deleted.Close();
        await File.WriteAllTextAsync(retired, "# retired task\n", token);
        var staleDiff = await CompareAsync();
        var stale = Assert.IsType<ExplorerFileComparisonViewModel>(staleDiff.DataContext);
        await UiTestHost.WaitForAsync(() => stale.Summary.StartsWith("Could not read", StringComparison.Ordinal));
        Assert.Empty(stale.Rows);
        staleDiff.Close();

        query.Text = "station report";
        await UiTestHost.WaitForAsync(() => model.Selected?.Path == "notes/station report.ps1");
        dialog.FindControl<Button>("GitChangesReveal")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && owner.SelectedFileExplorerItem?.FullPath == untracked);
        Assert.True(folder.IsExpanded);
        Assert.Same(document, owner.SelectedDocument);
        Assert.Equal(draft, document.Text);
        Assert.Equal(disk, await File.ReadAllTextAsync(relay, token));
        Assert.Equal(indexBytes, await File.ReadAllBytesAsync(indexFile, token));

        async Task<DocumentDiskComparisonWindow> CompareAsync()
        {
            Assert.True(query.Focus());
            dialog.KeyPress(Key.Enter, default, PhysicalKey.Enter, null);
            dialog.KeyRelease(Key.Enter, default, PhysicalKey.Enter, null);
            await UiTestHost.WaitForAsync(() => dialog.OwnedWindows.OfType<DocumentDiskComparisonWindow>().Any(child => child.IsVisible));
            return Assert.Single(dialog.OwnedWindows.OfType<DocumentDiskComparisonWindow>(), child => child.IsVisible);
        }
    }

    [AvaloniaFact(Skip = "Git is not installed on PATH.", SkipUnless = nameof(GitAvailable))]
    public async Task OptInBadgesAndHeadDiffDistinguishTheUnsavedDraftFromDisk()
    {
        if (!WorkspaceTextSearchTests.HasAnchoredFolderSearch) return;
        using var fixture = new WorkspaceGitTests.GitFixture();
        var token = TestContext.Current.CancellationToken;
        await fixture.InitializeAsync(token);
        var path = Path.Combine(fixture.Workspace, "relay [local].ps1");
        const string disk = "# committed relay\n$Signal = 20\n";
        const string draft = "# committed relay\n$Signal = 40\n";
        await File.WriteAllTextAsync(path, disk, token);
        var folder = Directory.CreateDirectory(Path.Combine(fixture.Workspace, "notes")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "untracked.ps1"), "# new\n", token);

        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        await vm.OpenFolderAsync(fixture.Workspace, token);
        await vm.OpenDocumentFromPathAsync(path, token);
        var doc = vm.SelectedDocument!;
        doc.Text = draft;
        var relay = Assert.Single(vm.FileExplorerItems, row => row.FullPath == path);
        var notes = Assert.Single(vm.FileExplorerItems, row => row.FullPath == folder);
        Assert.False(vm.ExplorerGitEnabled);
        Assert.False(relay.HasGitBadge);
        Assert.True(relay.IsDirty);

        var button = UiTestHost.FindRequiredDescendant<Button>(window, "ExplorerGitButton");
        var flyout = Assert.IsType<Flyout>(button.Flyout);
        flyout.ShowAt(button);
        var content = Assert.IsType<StackPanel>(flyout.Content);
        await UiTestHost.WaitForAsync(() => content.IsEffectivelyVisible);
        var enable = Assert.Single(content.GetVisualDescendants().OfType<Button>(), control => control.Name == "EnableExplorerGitButton");
        Assert.Contains("trust", vm.ExplorerGitMessage);
        enable.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await UiTestHost.WaitForAsync(() => relay.GitBadge == "M" && notes.GitBadge == "+");
        flyout.Hide();
        notes.IsExpanded = true;
        await UiTestHost.WaitForAsync(() => notes.Children.Any(child => child.GitBadge == "U"));
        Assert.Contains("working tree modified", relay.GitDescription);
        Assert.True(relay.IsDirty);
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
        var row = Assert.Single(tree.GetVisualDescendants().OfType<TreeViewItem>(), item => ReferenceEquals(item.DataContext, relay));
        window.Width = 1050;
        window.Height = 730;
        window.SetSidebarPaneWidth(180);
        var badge = Assert.Single(row.GetVisualDescendants().OfType<TextBlock>(), label => label.Name == "ExplorerGitBadge");
        var dirty = Assert.Single(row.GetVisualDescendants().OfType<TextBlock>(), label => label.Classes.Contains("explorer-dirty-marker"));
        await UiTestHost.WaitForAsync(() => tree.Bounds.Width < 180 && badge.Bounds.Width > 0 && badge.IsEffectivelyVisible);
        var badgeX = badge.TranslatePoint(default, tree)!.Value.X;
        Assert.True(dirty.TranslatePoint(default, tree)!.Value.X + dirty.Bounds.Width <= badgeX);
        Assert.True(badgeX + badge.Bounds.Width <= tree.Bounds.Width);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-git-status.png", shell.ContentRoot)));

        Assert.True(row.Focus(NavigationMethod.Tab));
        window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        window.KeyRelease(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        MenuItem? compare = null;
        await UiTestHost.WaitForAsync(() => (compare = row.ContextMenu?.ItemsSource?.OfType<MenuItem>()
            .FirstOrDefault(item => Equals(item.Header, "Compare with Git HEAD..."))) is { Bounds.Width: > 0 });
        compare!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<DocumentDiskComparisonWindow>().Any());
        var dialog = Assert.Single(window.OwnedWindows.OfType<DocumentDiskComparisonWindow>());
        var snapshot = Assert.IsType<ExplorerFileComparisonViewModel>(dialog.DataContext);
        await UiTestHost.WaitForAsync(() => snapshot.Rows.Count > 0);
        Assert.StartsWith("HEAD at ", snapshot.BaselineLabel);
        Assert.Equal("Current (unsaved draft)", snapshot.CurrentLabel);
        Assert.Contains(snapshot.Rows, line => line.IsAdded && line.Text == "$Signal = 40");
        Assert.DoesNotContain(snapshot.Rows, line => line.Text == "$Signal = 20");
        Assert.False(dialog.FindControl<Button>("ReviewMergeButton")!.IsEffectivelyVisible);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "explorer-git-head-comparison.png", shell.ContentRoot)));
        dialog.Close();
        Assert.Same(doc, vm.SelectedDocument);
        Assert.Equal(disk, await File.ReadAllTextAsync(path, token));
        Assert.Equal(draft, doc.Text);
        Assert.True(doc.IsDirty);

        await File.WriteAllTextAsync(path, "# committed relay\n$Signal = 10\n", token);
        await vm.RefreshFileExplorerCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !relay.HasGitBadge && notes.GitBadge == "+");
        Assert.True(relay.IsDirty);
        Assert.Equal(draft, doc.Text);
    }

    [AvaloniaFact]
    public async Task ChangingWorkspaceCancelsGitAndDoesNotInheritOptIn()
    {
        using var fixture = new WorkspaceGitTests.GitFixture();
        var first = Directory.CreateDirectory(Path.Combine(fixture.Root, "first")).FullName;
        var next = Directory.CreateDirectory(Path.Combine(fixture.Root, "next")).FullName;
        var git = new DelayedGitService();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(Path.Combine(first, "script.ps1"), "42", token);
        await File.WriteAllTextAsync(Path.Combine(next, "script.ps1"), "41", token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services => services.AddSingleton<IWorkspaceGitService>(git));
        var owner = shell.ViewModel;
        await owner.OpenFolderAsync(first, token);
        Assert.False(git.Entered.Task.IsCompleted);
        var pending = owner.EnableExplorerGitAsync(first);
        await git.Entered.Task.WaitAsync(token);
        shell.Window.FindControl<MenuItem>("ExplorerGitChangesMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var review = Assert.Single(shell.Window.OwnedWindows.OfType<ExplorerGitChangesWindow>());
        Assert.Contains("Reading", Assert.IsType<ExplorerGitChangesViewModel>(review.DataContext).Summary);
        await owner.OpenFolderAsync(next, token);
        Assert.False(review.IsVisible);
        git.Release.TrySetResult();
        await pending;
        Assert.True(git.Cancelled);
        Assert.Equal(next, owner.WorkspaceFolderPath);
        Assert.False(owner.ExplorerGitEnabled);
        Assert.False(Assert.Single(owner.FileExplorerItems).HasGitBadge);
        await owner.EnableExplorerGitAsync(first);
        Assert.Equal(1, git.Calls);
    }

    public static bool GitAvailable => WorkspaceGitTests.GitAvailable;

    private sealed class DelayedGitService : IWorkspaceGitService
    {
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Cancelled { get; private set; }
        internal int Calls { get; private set; }

        public async Task<WorkspaceGitStatus> ReadStatusAsync(string workspace, CancellationToken cancellationToken)
        {
            Calls++;
            Entered.TrySetResult();
            await Release.Task;
            Cancelled = cancellationToken.IsCancellationRequested;
            return new(workspace, "", new string('a', 40), [new("script.ps1", ' ', 'M')]);
        }

        public Task<WorkspaceDocumentText?> ReadBaselineAsync(WorkspaceGitStatus status, string relativePath, CancellationToken cancellationToken) =>
            Task.FromResult<WorkspaceDocumentText?>(null);
    }
}
