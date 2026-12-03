using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using AvaloniaEdit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed partial class DirtyDocumentUiTests
{
    [AvaloniaFact]
    public async Task WorkspaceSessionRestoresPinnedTabOrderAndTheExactActiveTab()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-session-tab-order-");
        try
        {
            var profile = directory.CreateSubdirectory("Profile").FullName;
            var project = directory.CreateSubdirectory("Scripts").FullName;
            var names = new[] { "Routes.ps1", "Alerts.ps1", "Telemetry.ps1", "Reports.ps1" };
            foreach (var name in names)
                await File.WriteAllTextAsync(Path.Combine(project, name), $"# {name}", token);

            await using (var shell = await UiTestHost.LaunchMainWindowAsync(profile,
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled))
            {
                var vm = shell.ViewModel;
                foreach (var name in names)
                    await vm.OpenDocumentFromPathAsync(Path.Combine(project, name), token);
                var routes = Assert.Single(vm.Documents, tab => tab.Title == names[0]);
                routes.BookmarkLines.Add(1);
                var alerts = Assert.Single(vm.Documents, tab => tab.Title == names[1]);
                var telemetry = Assert.Single(vm.Documents, tab => tab.Title == names[2]);
                var reports = Assert.Single(vm.Documents, tab => tab.Title == names[3]);
                Assert.True(vm.TryToggleDocumentPin(telemetry));
                Assert.True(vm.TryToggleDocumentPin(alerts));
                Assert.True(vm.TryMoveDocumentTab(alerts, telemetry, after: false));
                Assert.True(vm.TryMoveDocumentTab(reports, routes, after: false));
                vm.SelectedDocument = routes;
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
                Assert.True(RequestPlatformClose(shell.Window));
                await UiTestHost.WaitForAsync(() => !shell.Window.IsVisible);
            }

            await using var restored = await UiTestHost.LaunchMainWindowAsync(profile,
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
            var actual = restored.ViewModel;
            await UiTestHost.WaitForAsync(() => actual.StatusText.StartsWith("Restored", StringComparison.Ordinal));
            Assert.Equal([names[1], names[2], names[3], names[0]], actual.Documents.Select(tab => tab.Title));
            Assert.Equal([true, true, false, false], actual.Documents.Select(tab => tab.IsPinned));
            Assert.Same(actual.Documents[^1], actual.SelectedDocument);
            Assert.Equal($"# {names[0]}", actual.SelectedDocument!.Text);
            Assert.Equal([1], actual.SelectedDocument.BookmarkLines);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task WorkspaceSessionReopensTabsAndKeepsDraftsWithoutRebindingChangedFiles()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-session-restart-");
        try
        {
            var profile = directory.CreateSubdirectory("Profile").FullName;
            var project = directory.CreateSubdirectory("Telemetry").FullName;
            var changed = Path.Combine(project, "Routes.ps1");
            var matching = Path.Combine(project, "Telemetry.psm1");
            var clean = Path.Combine(project, "Readme.ps1");
            var discarded = Path.Combine(project, "Discard.ps1");
            await File.WriteAllTextAsync(changed, "'routes original'", token);
            await File.WriteAllTextAsync(matching, "'telemetry original'", token);
            await File.WriteAllTextAsync(clean, "'clean original'", token);
            await File.WriteAllTextAsync(discarded, "'discard original'", token);
            const string changedDraft = "# Routing draft\r\nfunction Get-TransitStatus { 'draft' }";
            const string kept = "# Telemetry draft\nfunction Sync-Telemetry { 'ready' }";
            var executionMarker = Path.Combine(directory.FullName, "executed");
            var scratch = $"Set-Content -LiteralPath '{executionMarker.Replace("'", "''")}' -Value 'ran'";
            const int caret = 27;

            await using (var shell = await UiTestHost.LaunchMainWindowAsync(profile,
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled))
            {
                var vm = shell.ViewModel;
                vm.AutoParse = false;
                await vm.OpenFolderAsync(project, token);
                await vm.OpenDocumentFromPathAsync(clean, token);
                vm.SelectedDocument!.BookmarkLines.Add(1);
                await vm.OpenDocumentFromPathAsync(changed, token);
                var original = vm.SelectedDocument!;
                original.Text = changedDraft;
                original.BookmarkLines.Add(2);
                await vm.OpenDocumentFromPathAsync(matching, token);
                vm.SelectedDocument!.Text = kept;
                vm.SelectedDocument.BookmarkLines.Add(1);
                await vm.OpenDocumentFromPathAsync(discarded, token);
                vm.SelectedDocument!.Text = "'discarded edits'";
                vm.SelectedDocument.BookmarkLines.Add(1);
                var untitled = NewDocument(vm);
                untitled.Text = scratch;
                untitled.BookmarkLines.Add(1);
                vm.SelectedDocument = original;
                vm.IsFileExplorerVisible = false;
                original.CaretOffset = caret;
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
                Assert.True(RequestPlatformClose(shell.Window));
                var prompt = await GetDialogAsync(shell.Window);
                Assert.Equal("Routes.ps1", prompt.DocumentName.Text);
                Assert.True(prompt.KeepDraftButton.IsVisible);
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(prompt, "workspace-keep-draft.png", shell.ContentRoot)));
                Click(prompt, prompt.KeepDraftButton);
                prompt = await GetDialogAsync(shell.Window);
                Assert.Equal("Telemetry.psm1", prompt.DocumentName.Text);
                Click(prompt, prompt.KeepDraftButton);
                prompt = await GetDialogAsync(shell.Window);
                Click(prompt, prompt.DiscardChangesButton);
                prompt = await GetDialogAsync(shell.Window);
                Assert.Equal(untitled.Title, prompt.DocumentName.Text);
                Click(prompt, prompt.KeepDraftButton);
                await UiTestHost.WaitForAsync(() => !shell.Window.IsVisible);
            }

            await File.WriteAllTextAsync(changed, "'newer external content'", token);
            await File.WriteAllTextAsync(clean, "'fresh clean file'", token);
            await using var restored = await UiTestHost.LaunchMainWindowAsync(profile,
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
            var actual = restored.ViewModel;
            restored.Window.Width = 820;
            restored.Window.Height = 620;
            await UiTestHost.WaitForAsync(() => actual.StatusText.StartsWith("Restored", StringComparison.Ordinal));
            Assert.Equal(project, actual.WorkspaceFolderPath);
            Assert.False(actual.IsFileExplorerVisible);
            Assert.Equal(5, actual.Documents.Count);
            Assert.Equal(clean, actual.Documents[0].SourcePath);
            Assert.Equal("'fresh clean file'", actual.Documents[0].Text);
            Assert.Empty(actual.Documents[0].BookmarkLines);
            var recovered = actual.Documents[1];
            Assert.Same(recovered, actual.SelectedDocument);
            Assert.Contains("Recovered", recovered.Title);
            Assert.True(recovered.IsDirty);
            Assert.Null(recovered.SourcePath);
            Assert.Contains(changed, recovered.StateSummary);
            Assert.Equal(changedDraft, recovered.Text);
            Assert.Equal([2], recovered.BookmarkLines);
            Assert.Equal(caret, recovered.CaretOffset);
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(restored.Window);
            Assert.Equal(caret, editor.CaretOffset);
            Assert.Equal(matching, actual.Documents[2].SourcePath);
            Assert.True(actual.Documents[2].IsDirty);
            Assert.Equal(kept, actual.Documents[2].Text);
            Assert.Equal([1], actual.Documents[2].BookmarkLines);
            Assert.Equal(discarded, actual.Documents[3].SourcePath);
            Assert.False(actual.Documents[3].IsDirty);
            Assert.Equal("'discard original'", actual.Documents[3].Text);
            Assert.Empty(actual.Documents[3].BookmarkLines);
            Assert.Null(actual.Documents[4].SourcePath);
            Assert.Equal(scratch, actual.Documents[4].Text);
            Assert.Equal([1], actual.Documents[4].BookmarkLines);
            Assert.All(actual.Documents, doc => Assert.Contains("Restored without parsing", doc.ParseSummary));
            Assert.False(File.Exists(executionMarker));
            Assert.Equal("'newer external content'", await File.ReadAllTextAsync(changed, token));
            Assert.Equal("'telemetry original'", await File.ReadAllTextAsync(matching, token));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(restored.Window, "workspace-restored-drafts-820.png", restored.ContentRoot)));
            await actual.ParseDocumentCommand.ExecuteAsync(null);
            Assert.Equal("Parse succeeded.", recovered.ParseSummary);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task WorkspaceSessionKeepsDraftWhenUserOpensItsPathBeforeRestoreFinishes()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-session-start-race-");
        try
        {
            var originalFolder = directory.CreateSubdirectory("Previous").FullName;
            var newFolder = directory.CreateSubdirectory("Next").FullName;
            var file = Path.Combine(originalFolder, "Active.ps1");
            const string disk = "'original'";
            const string draft = "'retained draft'";
            await File.WriteAllTextAsync(file, disk, token);
            var hash = Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(disk.AsSpan())));
            var store = new GatedWorkspaceSessionStore(new(originalFolder, false, [new("Active.ps1", file, 5, draft, hash)], 0));
            var shown = new TaskCompletionSource<MainWindow>(TaskCreationOptions.RunContinuationsAsynchronously);
            var launch = UiTestHost.LaunchMainWindowAsync(directory.FullName,
                services => services.AddSingleton<IWorkspaceSessionStore>(store),
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled, onShown: window => shown.SetResult(window));

            var window = await shown.Task.WaitAsync(token);
            var vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            try
            {
                await store.Started.Task.WaitAsync(token);
                await vm.OpenFolderAsync(newFolder, token);
                await vm.OpenDocumentFromPathAsync(file, token);
                Assert.Equal(file, vm.SelectedDocument?.SourcePath);
            }
            finally
            {
                store.Release.TrySetResult();
            }

            await using var shell = await launch;
            await UiTestHost.WaitForAsync(() => vm.StatusText.StartsWith("Recovered 1 draft", StringComparison.Ordinal));
            Assert.Equal(newFolder, vm.WorkspaceFolderPath);
            Assert.Equal(file, vm.SelectedDocument?.SourcePath);
            Assert.Equal(disk, vm.SelectedDocument?.Text);
            var recovered = Assert.Single(vm.Documents, doc => doc.IsDirty);
            Assert.Null(recovered.SourcePath);
            Assert.Equal(file, recovered.RecoveredFromPath);
            Assert.Equal(draft, recovered.Text);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task WorkspaceSessionCancelVetoAndFailedPublishNeverLoseTheKeptBuffer()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-session-veto-");
        try
        {
            var profile = directory.FullName;
            await using var shell = await UiTestHost.LaunchMainWindowAsync(profile,
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
            var store = shell.Host.Services.GetRequiredService<IWorkspaceSessionStore>();
            var checkpoint = new WorkspaceSession(null, false, [], -1);
            using (var original = await store.PrepareAsync(profile, checkpoint, token))
                original.Commit();
            var path = Path.Combine(profile, "Workspace", "session.json");
            var before = await File.ReadAllBytesAsync(path, token);
            var vm = shell.ViewModel;
            var draft = vm.SelectedDocument!;
            draft.Text = "'keep after retry'";

            Assert.True(RequestPlatformClose(shell.Window));
            var prompt = await GetDialogAsync(shell.Window);
            Click(prompt, prompt.CancelChangesButton);
            await DrainCloseReviewAsync(vm);
            Assert.True(shell.Window.IsVisible);
            Assert.Equal(before, await File.ReadAllBytesAsync(path, token));

            var vetoes = 0;
            shell.Window.Closing += Veto;
            await KeepAsync();
            await UiTestHost.WaitForAsync(() => vetoes == 1);
            Assert.True(shell.Window.IsVisible);
            Assert.Equal(before, await File.ReadAllBytesAsync(path, token));
            Assert.Equal(["session.json", "session.lock"], Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(path)!)
                .Select(Path.GetFileName).Order(StringComparer.Ordinal));
            shell.Window.Closing -= Veto;

            File.Delete(path);
            Directory.CreateDirectory(path);
            await KeepAsync();
            await UiTestHost.WaitForAsync(() => vm.StatusText.Contains("Could not checkpoint", StringComparison.Ordinal));
            Assert.True(shell.Window.IsVisible);
            Assert.True(draft.IsDirty);
            Assert.Equal("'keep after retry'", draft.Text);

            Directory.Delete(path);
            await KeepAsync();
            await UiTestHost.WaitForAsync(() => !shell.Window.IsVisible);
            Assert.Equal(draft.Text, Assert.Single((await store.LoadAsync(profile, token))!.Tabs).Draft);

            async Task KeepAsync()
            {
                Assert.True(RequestPlatformClose(shell.Window));
                var dialog = await GetDialogAsync(shell.Window);
                Click(dialog, dialog.KeepDraftButton);
            }

            void Veto(object? sender, WindowClosingEventArgs args)
            {
                if (!args.IsProgrammatic) return;
                vetoes++;
                args.Cancel = true;
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
    private sealed class GatedWorkspaceSessionStore(WorkspaceSession session) : IWorkspaceSessionStore
    {
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IDisposable?> TryAcquireAsync(string profileRoot, CancellationToken cancellationToken) =>
            Task.FromResult<IDisposable?>(new MemoryStream());

        public async Task<WorkspaceSession?> LoadAsync(string profileRoot, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return session;
        }

        public Task<IWorkspaceSessionCheckpoint> PrepareAsync(string profileRoot, WorkspaceSession value,
            CancellationToken cancellationToken) => throw new InvalidOperationException("No checkpoint expected.");
    }
}
