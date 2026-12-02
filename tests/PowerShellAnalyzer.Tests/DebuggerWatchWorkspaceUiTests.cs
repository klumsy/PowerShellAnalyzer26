using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerWatchWorkspaceUiTests
{
    [AvaloniaFact]
    public async Task OptInRestoresSeparateDefinitionsWithoutValuesAndOptOutErasesProfiles()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-watch-profile-ui-");
        try
        {
            var north = Path.Combine(root.FullName, "Read-North.ps1");
            var south = Path.Combine(root.FullName, "Read-South.ps1");
            var marker = Path.Combine(root.FullName, "watch-executed.txt");
            var expression = $"[IO.File]::WriteAllText('{marker.Replace("'", "''", StringComparison.Ordinal)}','unexpected')";
            const string capturedValue = "private-session-value-do-not-persist";
            await File.WriteAllTextAsync(north, "$reading = 'fresh-stop-value'\n$reading", token);
            await File.WriteAllTextAsync(south, "'south'", token);
            var profile = Path.Combine(root.FullName, "Workspace", "watch-expressions.json");

            await using (var firstShell = await LaunchAsync(root.FullName))
            {
                var owner = firstShell.ViewModel;
                var first = Assert.Single(owner.Runspaces);
                Assert.False(owner.RememberWatchExpressions);
                first.CommandText = $"$reading = '{capturedValue}'";
                await owner.RunCommandCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => !first.IsBusy && first.LatestExecutionRequestId > 0);
                first.WatchExpressionInput = "$reading";
                await owner.EvaluateWatchNowCommand.ExecuteAsync(null);
                var reading = Assert.Single(first.WatchEntries);
                Assert.Contains(capturedValue, reading.DisplayValue, StringComparison.Ordinal);
                owner.TogglePinWatchEntryCommand.Execute(reading);
                var threshold = await AddWatchAsync(owner, first, "$threshold");
                owner.SetWatchEnabled(first, threshold, false);
                owner.TogglePinWatchEntryCommand.Execute(threshold);
                owner.MovePinnedWatchUpCommand.Execute(threshold);
                await AddWatchAsync(owner, first, expression);
                Assert.False(File.Exists(profile));

                var confirmation = OpenWatchSettings(firstShell.Window);
                await UiTestHost.WaitForAsync(() => confirmation.FindControl<Button>("WatchWorkspaceCancel")!.IsFocused);
                Click(confirmation, confirmation.FindControl<Button>("WatchWorkspaceCancel")!);
                Assert.False(owner.RememberWatchExpressions);
                Assert.False(File.Exists(profile));

                confirmation = OpenWatchSettings(firstShell.Window);
                await UiTestHost.CaptureAsync(confirmation, "debugger-watch-persistence-opt-in.png", firstShell.ContentRoot);
                Click(confirmation, confirmation.FindControl<Button>("WatchWorkspaceApply")!);
                await UiTestHost.WaitForAsync(() => owner.RememberWatchExpressions && owner.CanChangeWatchWorkspace);
                await owner.NewRunspaceCommand.ExecuteAsync(null);
                var peer = owner.SelectedRunspace!;
                Assert.True(owner.TryRenameRunspace(peer, "South relay"));
                await AddWatchAsync(owner, peer, "$south");

                await owner.OpenDocumentFromPathAsync(north, token);
                var privateNorth = owner.PrepareOwnedScriptDebugger()!;
                privateNorth.WatchExpression = "$privateNorth";
                privateNorth.AddWatch();
                privateNorth.ToggleWatchPin();
                await owner.OpenDocumentFromPathAsync(south, token);
                var privateSouth = owner.PrepareOwnedScriptDebugger()!;
                privateSouth.WatchExpression = "$privateSouth";
                privateSouth.AddWatch();
                await owner.FlushProfileWritesAsync();
                var bytes = await File.ReadAllTextAsync(profile, token);
                Assert.DoesNotContain(capturedValue, bytes, StringComparison.Ordinal);
                Assert.DoesNotContain("displayValue", bytes, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("rawValue", bytes, StringComparison.OrdinalIgnoreCase);
                Assert.False(File.Exists(marker));
            }

            await using (var secondShell = await LaunchAsync(root.FullName))
            {
                var owner = secondShell.ViewModel;
                var window = secondShell.Window;
                Assert.True(owner.RememberWatchExpressions);
                var first = Assert.Single(owner.Runspaces);
                var restored = first.WatchEntries.ToArray();
                Assert.Equal(new[] { "$reading", "$threshold", expression }, restored.Select(row => row.Expression));
                Assert.Equal(new[] { "$threshold", "$reading" }, first.PinnedWatchEntries.Select(row => row.Expression));
                Assert.False(restored[1].IsEnabled);
                Assert.All(restored, row =>
                {
                    Assert.Null(row.RawValue);
                    Assert.Equal(DebuggerWatchEvaluationSource.None, row.EvaluationSource);
                    Assert.DoesNotContain(capturedValue, row.DisplayValue, StringComparison.Ordinal);
                });
                Assert.False(File.Exists(marker));

                window.SetInspectorPaneWidth(310);
                window.FindControl<Avalonia.Controls.Primitives.ToggleButton>("InspectorDebuggerModeButton")!
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await UiTestHost.CaptureAsync(window, "debugger-watch-persistence-restored.png", secondShell.ContentRoot);

                await owner.NewRunspaceCommand.ExecuteAsync(null);
                var peer = owner.SelectedRunspace!;
                Assert.Equal("$south", Assert.Single(peer.WatchEntries).Expression);
                Assert.True(await owner.RemoveRunspaceAsync(peer, reset: false, peer.LatestExecutionRequestId, peer.CommandTextRevision));
                await owner.NewRunspaceCommand.ExecuteAsync(null);
                Assert.Empty(owner.SelectedRunspace!.WatchEntries);
                owner.SelectedRunspace = first;
                Assert.True(await owner.RemoveRunspaceAsync(first, reset: true, first.LatestExecutionRequestId, first.CommandTextRevision));
                var reset = owner.SelectedRunspace!;
                Assert.NotSame(first, reset);
                Assert.Equal(new[] { "$threshold", "$reading" }, reset.PinnedWatchEntries.Select(row => row.Expression));

                await owner.OpenDocumentFromPathAsync(north, token);
                await reset.Session.AddLineBreakpointAsync(north, 2, cancellationToken: token);
                await owner.DebugDocumentCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => reset.IsDebuggerStopped &&
                    reset.WatchEntries[0].DisplayValue.Contains("fresh-stop-value", StringComparison.Ordinal) &&
                    reset.WatchEntries[2].EvaluationState == DebuggerWatchEvaluationState.ManualOnly);
                Assert.False(File.Exists(marker));
                Assert.Equal(DebuggerWatchEvaluationSource.None, reset.WatchEntries[2].EvaluationSource);
                await owner.ContinueDebugCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => !reset.IsBusy);

                window.FindControl<MenuItem>("StartOwnedScriptDebuggerMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                var privateDebugger = owner.OwnedScriptDebugger!;
                var privateNorth = Assert.Single(privateDebugger.Watches);
                Assert.Equal("$privateNorth", privateNorth.Expression);
                Assert.True(privateNorth.IsPinned);
                Assert.Empty(privateNorth.Value);
                var tool = Assert.Single(window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
                await UiTestHost.CaptureAsync(tool, "private-debugger-watch-persistence.png", secondShell.ContentRoot);
                tool.Hide();
                await owner.OpenDocumentFromPathAsync(south, token);
                Assert.Equal("$privateSouth", Assert.Single(owner.PrepareOwnedScriptDebugger()!.Watches).Expression);

                var confirmation = OpenWatchSettings(window);
                Click(confirmation, confirmation.FindControl<Button>("WatchWorkspaceApply")!);
                await UiTestHost.WaitForAsync(() => !owner.RememberWatchExpressions && owner.CanChangeWatchWorkspace);
                Assert.False(File.Exists(profile));
                Assert.Equal(3, reset.WatchEntries.Count);
                Assert.Single(owner.OwnedScriptDebugger!.Watches);
            }

            await using var third = await LaunchAsync(root.FullName);
            Assert.False(third.ViewModel.RememberWatchExpressions);
            Assert.Empty(Assert.Single(third.ViewModel.Runspaces).WatchEntries);
            await third.ViewModel.OpenDocumentFromPathAsync(north, token);
            Assert.Empty(third.ViewModel.PrepareOwnedScriptDebugger()!.Watches);
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task CorruptWatchProfileDoesNotBlockRestoringADocumentAndCanBeRemoved()
    {
        var root = Directory.CreateTempSubdirectory("psa-corrupt-watch-profile-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var path = Path.Combine(root.FullName, "Kept.ps1");
            await File.WriteAllTextAsync(path, "'kept'", token);
            var workspace = new JsonWorkspaceSessionStore();
            using (var checkpoint = await workspace.PrepareAsync(root.FullName,
                new WorkspaceSession(null, true, [new("Kept.ps1", path, 1, null, null)], 0), token))
                checkpoint.Commit();
            var file = Path.Combine(root.FullName, "Workspace", "watch-expressions.json");
            await File.WriteAllTextAsync(file, "{invalid", token);

            await using var shell = await LaunchAsync(root.FullName);
            Assert.Equal(path, shell.ViewModel.SelectedDocument!.SourcePath);
            Assert.False(shell.ViewModel.RememberWatchExpressions);
            Assert.Contains("Unreadable", shell.ViewModel.WatchWorkspaceMenuLabel, StringComparison.Ordinal);
            var confirmation = OpenWatchSettings(shell.Window);
            Click(confirmation, confirmation.FindControl<Button>("WatchWorkspaceApply")!);
            await UiTestHost.WaitForAsync(() => !File.Exists(file) && shell.ViewModel.CanChangeWatchWorkspace);
            Assert.Equal("'kept'", shell.ViewModel.SelectedDocument!.Text);
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task OptOutDrainsAnOlderSaveSoItCannotRecreateTheProfile()
    {
        var root = Directory.CreateTempSubdirectory("psa-watch-opt-out-order-");
        var token = TestContext.Current.CancellationToken;
        var store = new GatedStore();
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(root.FullName,
                configureServices: services => services.AddSingleton<IDebuggerWatchWorkspaceStore>(store),
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
            var owner = shell.ViewModel;
            var runspace = Assert.Single(owner.Runspaces);
            try
            {
                await owner.ChangeWatchWorkspaceAsync(true);
                await AddWatchAsync(owner, runspace, "$earlier");
                await store.Started.Task.WaitAsync(token);
                var disabling = owner.ChangeWatchWorkspaceAsync(false);
                Assert.False(disabling.IsCompleted);
                Assert.False(owner.CanChangeWatchWorkspace);
                await AddWatchAsync(owner, runspace, "$whileDisabling");
                store.Release.TrySetResult();
                await disabling.WaitAsync(token);
                await owner.FlushProfileWritesAsync();
                Assert.False(owner.RememberWatchExpressions);
                Assert.Null(await store.LoadAsync(root.FullName, token));
                Assert.Equal(2, store.Writes);
                Assert.Equal(2, runspace.WatchEntries.Count);
            }
            finally { store.Release.TrySetResult(); }
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task AWindowWithoutTheWorkspaceLeaseCannotRestoreOrModifySavedWatches()
    {
        var root = Directory.CreateTempSubdirectory("psa-watch-lease-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var store = new JsonDebuggerWatchWorkspaceStore();
            await store.SaveAsync(root.FullName, new([new("runspace1", false, [new("$owned", true, 0)])]), token);
            using var lease = await new JsonWorkspaceSessionStore().TryAcquireAsync(root.FullName, token);
            Assert.NotNull(lease);

            await using var shell = await LaunchAsync(root.FullName);
            var owner = shell.ViewModel;
            Assert.False(owner.RememberWatchExpressions);
            Assert.False(owner.CanChangeWatchWorkspace);
            Assert.Empty(Assert.Single(owner.Runspaces).WatchEntries);
            await owner.ChangeWatchWorkspaceAsync(true);
            var saved = Assert.IsType<DebuggerWatchWorkspace>(await store.LoadAsync(root.FullName, token));
            Assert.Equal("$owned", Assert.Single(Assert.Single(saved.Contexts).Watches).Expression);
        }
        finally { root.Delete(recursive: true); }
    }

    private static Task<UiShellHandle> LaunchAsync(string root) =>
        UiTestHost.LaunchMainWindowAsync(root, workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);

    private static async Task<DebuggerWatchEntryViewModel> AddWatchAsync(MainWindowViewModel owner, RunspaceTabViewModel runspace, string expression)
    {
        runspace.WatchExpressionInput = expression;
        await owner.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        return Assert.Single(runspace.WatchEntries, row => row.Expression == expression);
    }

    private static WatchWorkspaceWindow OpenWatchSettings(MainWindow window)
    {
        window.FindControl<MenuItem>("WatchWorkspaceMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return Assert.Single(window.OwnedWindows.OfType<WatchWorkspaceWindow>());
    }

    private static void Click(Window window, Control button)
    {
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private sealed class GatedStore : IDebuggerWatchWorkspaceStore
    {
        private readonly JsonDebuggerWatchWorkspaceStore _inner = new();
        private int _writes;
        internal int Writes => Volatile.Read(ref _writes);
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<DebuggerWatchWorkspace?> LoadAsync(string profileRoot, CancellationToken token) =>
            _inner.LoadAsync(profileRoot, token);

        public async Task SaveAsync(string profileRoot, DebuggerWatchWorkspace workspace, CancellationToken token)
        {
            if (Interlocked.Increment(ref _writes) == 2)
            {
                Started.SetResult();
                await Release.Task.WaitAsync(token);
            }
            await _inner.SaveAsync(profileRoot, workspace, token);
        }

        public Task ForgetAsync(string profileRoot, CancellationToken token) => _inner.ForgetAsync(profileRoot, token);
    }
}
