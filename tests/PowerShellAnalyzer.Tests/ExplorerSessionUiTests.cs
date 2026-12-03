using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed partial class DirtyDocumentUiTests
{
    [AvaloniaFact]
    public async Task ExplorerReturnsToTheSavedBranchAndSelectionWithoutOpeningItsFile()
    {
        var token = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory("psa-explorer-restart-");
        try
        {
            var profile = temp.CreateSubdirectory("Profile").FullName;
            var workspace = temp.CreateSubdirectory("Relay Watch");
            var routes = workspace.CreateSubdirectory("Field operations").CreateSubdirectory("Routes");
            var plan = Path.Combine(routes.FullName, "Edit route.ps1");
            var selection = Path.Combine(routes.FullName, "New traffic report.ps1");
            var archive = workspace.CreateSubdirectory("Archived reports");
            await File.WriteAllTextAsync(plan, "'saved route'", token);
            await File.WriteAllTextAsync(selection, "throw 'never opened or run'", token);
            await File.WriteAllTextAsync(Path.Combine(archive.FullName, "Old report.ps1"), "'archive'", token);

            await using (var shell = await UiTestHost.LaunchMainWindowAsync(profile,
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled))
            {
                var vm = shell.ViewModel;
                var field = await OpenBranchesAsync(vm);
                vm.SelectedFileExplorerItem = Assert.Single(field.Children, row => row.FullPath == selection);
                await vm.OpenDocumentFromPathAsync(plan, token);
                vm.SelectedDocument!.Text = "'dirty route proposal'";
                Assert.True(RequestPlatformClose(shell.Window));
                var prompt = await GetDialogAsync(shell.Window);
                Click(prompt, prompt.KeepDraftButton);
                await UiTestHost.WaitForAsync(() => !shell.Window.IsVisible);
            }

            var checkpoint = Assert.IsType<WorkspaceSession>(await new JsonWorkspaceSessionStore().LoadAsync(profile, token));
            Assert.Equal(["Field operations", "Field operations/Routes"], checkpoint.Explorer!.Expanded);
            Assert.Equal("Field operations/Routes/New traffic report.ps1", checkpoint.Explorer.Selected);
            await using var restored = await UiTestHost.LaunchMainWindowAsync(profile,
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
            var actual = restored.ViewModel;
            await UiTestHost.WaitForAsync(() => actual.StatusText.StartsWith("Restored", StringComparison.Ordinal));
            var routeFolder = Assert.Single(Assert.Single(actual.FileExplorerItems, row => row.Name == "Field operations").Children);
            Assert.True(routeFolder.IsExpanded);
            Assert.True(Assert.Single(actual.FileExplorerItems, row => row.Name == "Field operations").IsExpanded);
            Assert.False(Assert.Single(actual.FileExplorerItems, row => row.Name == "Archived reports").ChildrenLoaded);
            Assert.Equal(selection, actual.SelectedFileExplorerItem?.FullPath);
            Assert.True(Assert.Single(routeFolder.Children, row => row.FullPath == plan).IsDirty);
            var tab = Assert.Single(actual.Documents);
            Assert.Same(tab, actual.SelectedDocument);
            Assert.Equal(plan, tab.SourcePath);
            Assert.Equal("'dirty route proposal'", tab.Text);
            Assert.Equal("'saved route'", await File.ReadAllTextAsync(plan, token));
            Assert.DoesNotContain(actual.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);

            var tree = UiTestHost.FindRequiredDescendant<TreeView>(restored.Window, "SidebarExplorerTree");
            await UiTestHost.WaitForAsync(() => ReferenceEquals(tree.SelectedItem, actual.SelectedFileExplorerItem) &&
                tree.GetVisualDescendants().OfType<TreeViewItem>().Any(row => row.IsSelected && row.IsEffectivelyVisible));
            Assert.False(tree.IsKeyboardFocusWithin);
            restored.Window.Width = 1080;
            restored.Window.Height = 735;
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(restored.Window, "explorer-restored-navigation.png", restored.ContentRoot)));

            async Task<FileExplorerItemViewModel> OpenBranchesAsync(MainWindowViewModel vm)
            {
                await vm.OpenFolderAsync(workspace.FullName, token);
                var field = Assert.Single(vm.FileExplorerItems, row => row.Name == "Field operations");
                field.IsExpanded = true;
                await UiTestHost.WaitForAsync(() => field.ChildrenLoaded);
                var nested = Assert.Single(field.Children);
                nested.IsExpanded = true;
                await UiTestHost.WaitForAsync(() => nested.ChildrenLoaded);
                return nested;
            }
        }
        finally { temp.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task ExplorerRestoreIgnoresMissingBranchesAndDoesNotTraverseLinks()
    {
        var token = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory("psa-stale-explorer-restart-");
        try
        {
            var profile = temp.CreateSubdirectory("Profile").FullName;
            var workspace = temp.CreateSubdirectory("Project");
            var source = workspace.CreateSubdirectory("Source");
            var elsewhere = temp.CreateSubdirectory("Other project");
            await File.WriteAllTextAsync(Path.Combine(source.FullName, "Build.ps1"), "'local'", token);
            await File.WriteAllTextAsync(Path.Combine(elsewhere.FullName, "Unrelated.ps1"), "'outside'", token);
            if (!OperatingSystem.IsWindows()) Directory.CreateSymbolicLink(Path.Combine(workspace.FullName, "Previous"), elsewhere.FullName);
            await WriteExplorerSessionAsync(profile, workspace.FullName,
                new(["Source", "Missing", "Previous"], "Previous/Unrelated.ps1", false), token);

            await using var shell = await UiTestHost.LaunchMainWindowAsync(profile,
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
            var actual = shell.ViewModel;
            await UiTestHost.WaitForAsync(() => actual.StatusText.StartsWith("Restored", StringComparison.Ordinal));
            Assert.True(Assert.Single(actual.FileExplorerItems, row => row.Name == "Source").IsExpanded);
            Assert.DoesNotContain(actual.FileExplorerItems, row => row.Name == "Missing");
            if (!OperatingSystem.IsWindows())
            {
                var linked = Assert.Single(actual.FileExplorerItems, row => row.Name == "Previous");
                Assert.False(linked.IsExpanded);
                Assert.DoesNotContain(linked.Children, row => row.Name == "Unrelated.ps1");
            }
            Assert.Null(actual.SelectedFileExplorerItem);
        }
        finally { temp.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task NewWorkspaceAndSelectionTakePrecedenceOverAWaitingExplorerRestore()
    {
        var token = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory("psa-explorer-restore-race-");
        try
        {
            var profile = temp.CreateSubdirectory("Profile").FullName;
            var oldRoot = temp.CreateSubdirectory("Old workspace");
            var nested = oldRoot.CreateSubdirectory("Jobs");
            var current = temp.CreateSubdirectory("New workspace");
            await File.WriteAllTextAsync(Path.Combine(nested.FullName, "Stale.ps1"), "'old'", token);
            await File.WriteAllTextAsync(Path.Combine(current.FullName, "Current.ps1"), "'new'", token);
            await WriteExplorerSessionAsync(profile, oldRoot.FullName, new(["Jobs"], "Jobs/Stale.ps1", false), token);
            var service = new DelayedExplorerRestoreFiles();
            var shown = new TaskCompletionSource<MainWindow>(TaskCreationOptions.RunContinuationsAsynchronously);
            var launch = UiTestHost.LaunchMainWindowAsync(profile,
                services => services.AddSingleton<IWorkspaceFileService>(service),
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled, onShown: window => shown.SetResult(window));
            var window = await shown.Task.WaitAsync(token);
            var vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            FileExplorerItemViewModel selected;
            try
            {
                await service.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
                await vm.OpenFolderAsync(current.FullName, token);
                selected = Assert.Single(vm.FileExplorerItems);
                vm.SelectedFileExplorerItem = selected;
            }
            finally { service.Release.TrySetResult(); }

            await using var shell = await launch;
            Assert.Equal(current.FullName, vm.WorkspaceFolderPath);
            Assert.Same(selected, vm.SelectedFileExplorerItem);
            Assert.Equal("Current.ps1", Assert.Single(vm.FileExplorerItems).Name);
        }
        finally { temp.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task ExplorerNavigationAloneUpdatesAnEnabledCrashCheckpoint()
    {
        var token = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory("psa-explorer-crash-checkpoint-");
        try
        {
            var profile = temp.CreateSubdirectory("Profile").FullName;
            var workspace = temp.CreateSubdirectory("Project");
            var jobs = workspace.CreateSubdirectory("Jobs");
            await File.WriteAllTextAsync(Path.Combine(jobs.FullName, "Selected.ps1"), "'job'", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(profile,
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
            var vm = shell.ViewModel;
            await vm.OpenFolderAsync(workspace.FullName, token);
            await vm.ToggleWorkspaceCrashRecoveryCommand.ExecuteAsync(null);
            var store = new JsonWorkspaceSessionStore();
            var original = Assert.IsType<WorkspaceSession>(await store.LoadAsync(profile, token));
            Assert.True(original.IsCrashCheckpoint);
            Assert.Null(original.Explorer);
            var branch = Assert.Single(vm.FileExplorerItems);
            branch.IsExpanded = true;
            await UiTestHost.WaitForAsync(() => branch.ChildrenLoaded);
            vm.SelectedFileExplorerItem = Assert.Single(branch.Children);
            var profileFile = Path.Combine(profile, "Workspace", "session.json");
            await UiTestHost.WaitForAsync(() => File.ReadAllText(profileFile).Contains("Jobs/Selected.ps1", StringComparison.Ordinal));
            var latest = Assert.IsType<WorkspaceSession>(await store.LoadAsync(profile, token));
            Assert.True(latest.IsCrashCheckpoint);
            Assert.Equal(["Jobs"], latest.Explorer!.Expanded);
            Assert.Equal("Jobs/Selected.ps1", latest.Explorer.Selected);
            Assert.Empty(latest.Tabs);
        }
        finally { temp.Delete(recursive: true); }
    }

    private static async Task WriteExplorerSessionAsync(string profile, string folder, WorkspaceExplorerState explorer, CancellationToken token)
    {
        using var saved = await new JsonWorkspaceSessionStore().PrepareAsync(profile, new WorkspaceSession(folder, true, [], -1)
        {
            Explorer = explorer
        }, token);
        saved.Commit();
    }

    private sealed class DelayedExplorerRestoreFiles : IWorkspaceFileService
    {
        private readonly WorkspaceFileService _files = new();
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IReadOnlyList<WorkspaceFileEntry>?> ReadExplorerRestoreEntriesAsync(string workspaceRoot, string directoryPath,
            int maximumEntries, CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            return await _files.ReadExplorerRestoreEntriesAsync(workspaceRoot, directoryPath, maximumEntries, cancellationToken);
        }

        public Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string path, CancellationToken token) => _files.GetEntriesAsync(path, token);
        public Task<string> ReadAllTextAsync(string path, CancellationToken token) => _files.ReadAllTextAsync(path, token);
        public Task WriteAllTextAsync(string path, string content, CancellationToken token) => _files.WriteAllTextAsync(path, content, token);
        public Task CreateNewTextAsync(string path, string content, CancellationToken token) => _files.CreateNewTextAsync(path, content, token);
        public Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string path, string before, string content, CancellationToken token) =>
            _files.WriteExistingTextIfUnchangedAsync(path, before, content, token);
    }
}
