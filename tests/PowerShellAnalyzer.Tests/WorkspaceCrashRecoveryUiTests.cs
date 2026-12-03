using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed partial class DirtyDocumentUiTests
{
    [AvaloniaFact]
    public async Task WorkspaceRecoveryDrainsAPreparedAutosaveBeforePublishingQuit()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-recovery-order-");
        var store = new PausedRecoveryStore();
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(root.FullName,
                services => services.AddSingleton<IWorkspaceSessionStore>(store),
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
            var vm = shell.ViewModel;
            await vm.ToggleWorkspaceCrashRecoveryCommand.ExecuteAsync(null);
            vm.SelectedDocument!.Text = PausedRecoveryStore.PendingDraft;
            try
            {
                await store.Prepared.Task.WaitAsync(TimeSpan.FromSeconds(8), token);
                Assert.True(RequestPlatformClose(shell.Window));
                var prompt = await GetDialogAsync(shell.Window);
                Click(prompt, prompt.DiscardChangesButton);
                await DrainCloseReviewAsync(vm);
                Assert.True(shell.Window.IsVisible);
            }
            finally
            {
                store.Release.TrySetResult();
            }
            await UiTestHost.WaitForAsync(() => !shell.Window.IsVisible);
            var state = (await store.LoadAsync(root.FullName, token))!;
            Assert.False(state.IsCrashCheckpoint);
            Assert.True(state.CrashRecoveryEnabled);
            Assert.Empty(state.Tabs);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task WorkspaceRecoveryBoundsLargeDraftsAndReportsWhatWasSkipped()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-recovery-limit-");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(root.FullName,
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
            var vm = shell.ViewModel;
            vm.AutoParse = false;
            var large = vm.SelectedDocument!;
            var small = NewDocument(vm);
            small.Text = "'compact draft'";
            large.Text = new string('x', WorkspaceSession.MaxDocumentCharacters + 1);
            await vm.ToggleWorkspaceCrashRecoveryCommand.ExecuteAsync(null);
            var store = shell.Host.Services.GetRequiredService<IWorkspaceSessionStore>();
            var state = (await store.LoadAsync(root.FullName, token))!;
            Assert.Equal(1, state.OmittedDrafts);
            Assert.Equal(small.Text, Assert.Single(state.Tabs).Draft);
            Assert.Contains("One draft exceeded", vm.StatusText);
            Assert.True(large.IsDirty);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task WorkspaceRecoveryOptInAndDisableAreDurableWithoutSavingTheDraft()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-recovery-opt-in-");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(root.FullName,
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
            var vm = shell.ViewModel;
            var store = shell.Host.Services.GetRequiredService<IWorkspaceSessionStore>();
            var draft = vm.SelectedDocument!;
            draft.Text = "'do not save this file'";
            Assert.False(vm.WorkspaceCrashRecoveryEnabled);
            Assert.Null(await store.LoadAsync(root.FullName, token));
            await ClickFileMenuItemAsync(shell.Window, "WorkspaceCrashRecoveryMenuItem");
            await UiTestHost.WaitForAsync(() => vm.WorkspaceCrashRecoveryEnabled && !vm.IsWorkspaceRecoveryPreferencePending);
            Assert.Equal(draft.Text, Assert.Single((await store.LoadAsync(root.FullName, token))!.Tabs).Draft);

            await ClickFileMenuItemAsync(shell.Window, "WorkspaceCrashRecoveryMenuItem");
            await UiTestHost.WaitForAsync(() => !vm.WorkspaceCrashRecoveryEnabled && !vm.IsWorkspaceRecoveryPreferencePending);
            var checkpoint = await store.LoadAsync(root.FullName, token);
            Assert.NotNull(checkpoint);
            Assert.False(checkpoint.CrashRecoveryEnabled);
            Assert.False(checkpoint.IsCrashCheckpoint);
            Assert.Empty(checkpoint.Tabs);
            Assert.True(draft.IsDirty);
            Assert.Equal("'do not save this file'", draft.Text);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task WorkspaceRecoveryDiscardClearsTheDraftBeforeClosingItsTabAndNormalQuitRetiresRecovery()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-recovery-discard-");
        try
        {
            await using (var shell = await UiTestHost.LaunchMainWindowAsync(root.FullName,
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled))
            {
                var vm = shell.ViewModel;
                var store = shell.Host.Services.GetRequiredService<IWorkspaceSessionStore>();
                var discarded = vm.SelectedDocument!;
                discarded.Text = "'discard from tab'";
                var retained = NewDocument(vm);
                retained.Text = "'discard at quit'";
                vm.SelectedDocument = discarded;
                await vm.ToggleWorkspaceCrashRecoveryCommand.ExecuteAsync(null);
                Assert.Equal(2, (await store.LoadAsync(root.FullName, token))!.Tabs.Count);
                retained.BookmarkLines.Add(1);
                var checkpointPath = Path.Combine(root.FullName, "Workspace", "session.json");
                await UiTestHost.WaitForAsync(() => File.ReadAllText(checkpointPath).Contains("\"bookmarks\"", StringComparison.Ordinal));

                var closing = vm.CloseSelectedDocumentCommand.ExecuteAsync(null);
                var prompt = await GetDialogAsync(shell.Window);
                Click(prompt, prompt.DiscardChangesButton);
                await closing;
                Assert.DoesNotContain(discarded, vm.Documents);
                var checkpoint = (await store.LoadAsync(root.FullName, token))!;
                Assert.True(checkpoint.IsCrashCheckpoint);
                Assert.Equal(retained.Text, Assert.Single(checkpoint.Tabs).Draft);
                Assert.Equal([1], checkpoint.Tabs[0].Bookmarks!.Lines);

                Assert.True(RequestPlatformClose(shell.Window));
                prompt = await GetDialogAsync(shell.Window);
                Click(prompt, prompt.DiscardChangesButton);
                await UiTestHost.WaitForAsync(() => !shell.Window.IsVisible);
                checkpoint = (await store.LoadAsync(root.FullName, token))!;
                Assert.True(checkpoint.CrashRecoveryEnabled);
                Assert.False(checkpoint.IsCrashCheckpoint);
                Assert.Empty(checkpoint.Tabs);
            }

            await using var reopened = await UiTestHost.LaunchMainWindowAsync(root.FullName,
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
            Assert.True(reopened.ViewModel.WorkspaceCrashRecoveryEnabled);
            Assert.DoesNotContain(reopened.ViewModel.Documents, document => document.IsDirty || document.Text.Contains("'discard", StringComparison.Ordinal));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private sealed class PausedRecoveryStore : IWorkspaceSessionStore
    {
        internal const string PendingDraft = "'pending automatic draft'";
        private readonly JsonWorkspaceSessionStore _store = new();
        internal readonly TaskCompletionSource Prepared = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IDisposable?> TryAcquireAsync(string profileRoot, CancellationToken token) => _store.TryAcquireAsync(profileRoot, token);
        public Task<WorkspaceSession?> LoadAsync(string profileRoot, CancellationToken token) => _store.LoadAsync(profileRoot, token);

        public async Task<IWorkspaceSessionCheckpoint> PrepareAsync(string profileRoot, WorkspaceSession session, CancellationToken token)
        {
            var checkpoint = await _store.PrepareAsync(profileRoot, session, token);
            if (session.IsCrashCheckpoint && session.Tabs.Any(tab => tab.Draft == PendingDraft) && Prepared.TrySetResult())
                await Release.Task;
            return checkpoint;
        }
    }
}
