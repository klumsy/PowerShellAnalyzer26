using Avalonia.Headless.XUnit;
using AvaloniaEdit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed partial class DirtyDocumentUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkspaceCloseWaitsForALateProfileWriteAndRechecksThePreparedView(bool moveCaret)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-close-profile-race-");
        var checkpoint = new ClosingCheckpointGate();
        var history = new ClosingHistoryGate();
        try
        {
            var profile = directory.CreateSubdirectory("Profile").FullName;
            var path = Path.Combine(directory.FullName, "Survey.ps1");
            const string source = "# Read the survey\nGet-Process";
            await File.WriteAllTextAsync(path, source, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(profile,
                services => services.AddSingleton<IWorkspaceSessionStore>(checkpoint).AddSingleton<ISavedCommandHistoryStore>(history),
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
            var vm = shell.ViewModel;
            vm.AutoParse = false;
            await vm.OpenDocumentFromPathAsync(path, token);
            var document = vm.SelectedDocument!;
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window);
            var attempts = 0;
            shell.Window.Closing += (_, args) => { if (args.IsProgrammatic) attempts++; };
            Task<bool>? settings = null;

            try
            {
                Assert.True(RequestPlatformClose(shell.Window));
                var captured = await checkpoint.Prepared.Task.WaitAsync(TimeSpan.FromSeconds(8), token);
                Assert.Equal(path, captured.Tabs[captured.ActiveTab].Path);
                settings = vm.UpdateSavedHistorySettingsAsync(enabled: true, clear: false);
                await history.Writing.Task.WaitAsync(TimeSpan.FromSeconds(8), token);
                checkpoint.Release.TrySetResult();
                await UiTestHost.WaitForAsync(() => vm.StatusText == "Finishing workspace profile writes..." || attempts != 0);
                Assert.Equal(0, attempts);
                Assert.True(shell.Window.IsVisible);
                Assert.True(vm.IsProfileWritePending);
                Assert.True(RequestPlatformClose(shell.Window));
                Assert.Null(await checkpoint.LoadAsync(profile, token));
                if (moveCaret)
                {
                    editor.CaretOffset = source.Length;
                    Assert.Equal(source.Length, document.CaretOffset);
                }
                else
                {
                    Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "workspace-close-waits-for-profile.png", shell.ContentRoot)));
                }
            }
            finally
            {
                checkpoint.Release.TrySetResult();
                history.Release.TrySetResult();
            }

            Assert.True(await settings!);
            if (moveCaret)
            {
                await UiTestHost.WaitForAsync(() => vm.StatusText.StartsWith("The workspace changed during quit", StringComparison.Ordinal));
                Assert.True(shell.Window.IsVisible);
                Assert.Null(await checkpoint.LoadAsync(profile, token));
                Assert.True(RequestPlatformClose(shell.Window));
            }
            await UiTestHost.WaitForAsync(() => !shell.Window.IsVisible);
            Assert.Equal(moveCaret ? 2 : 1, attempts);
            var saved = Assert.IsType<WorkspaceSession>(await checkpoint.LoadAsync(profile, token));
            Assert.False(saved.IsCrashCheckpoint);
            var active = saved.Tabs[saved.ActiveTab];
            Assert.Equal(path, active.Path);
            Assert.Equal(document.CaretOffset, active.Caret);
            Assert.Equal(source, await File.ReadAllTextAsync(path, token));
            Assert.True((await history.LoadAsync(profile, token)).Enabled);
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed class ClosingCheckpointGate : IWorkspaceSessionStore
    {
        private readonly JsonWorkspaceSessionStore _store = new();
        internal TaskCompletionSource<WorkspaceSession> Prepared { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IDisposable?> TryAcquireAsync(string root, CancellationToken token) => _store.TryAcquireAsync(root, token);
        public Task<WorkspaceSession?> LoadAsync(string root, CancellationToken token) => _store.LoadAsync(root, token);

        public async Task<IWorkspaceSessionCheckpoint> PrepareAsync(string root, WorkspaceSession session, CancellationToken token)
        {
            var prepared = await _store.PrepareAsync(root, session, token);
            try
            {
                Prepared.TrySetResult(session);
                await Release.Task.WaitAsync(token);
                return prepared;
            }
            catch
            {
                prepared.Dispose();
                throw;
            }
        }
    }

    private sealed class ClosingHistoryGate : ISavedCommandHistoryStore
    {
        private readonly JsonSavedCommandHistoryStore _store = new();
        internal TaskCompletionSource Writing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<SavedCommandHistory> LoadAsync(string root, CancellationToken token) => _store.LoadAsync(root, token);

        public async Task SaveAsync(string root, SavedCommandHistory archive, CancellationToken token)
        {
            Writing.TrySetResult();
            await Release.Task.WaitAsync(token);
            await _store.SaveAsync(root, archive, token);
        }
    }
}
