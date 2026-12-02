using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class BreakpointWorkspaceUiTests
{
    [AvaloniaFact]
    public async Task ReopensSavedDefinitionsAndLeavesChangedOrUnsavedSourceInactive()
    {
        var root = Directory.CreateTempSubdirectory("psa-breakpoint-workspace-");
        var source = Path.Combine(root.FullName, "station-health.ps1");
        const string saved = """
            $signal = 24
            $station = 'Relay 07'
            'preflight'
            'signed-off'
            'obsolete line'
            'done'
            """;
        var artifactRoot = Path.Combine(root.FullName, "profile");
        var hitFilter = new BreakpointHitFilter(BreakpointHitMode.Exactly, 1);
        var namedFilter = new BreakpointHitFilter(BreakpointHitMode.Multiple, 3);
        const string namedCondition = "${line status} -eq 'ready'";
        var ct = TestContext.Current.CancellationToken;
        try
        {
            await File.WriteAllTextAsync(source, saved, ct);
            await using (var shell = await UiTestHost.LaunchMainWindowAsync(artifactRoot, persistBreakpoints: true))
            {
                var vm = shell.ViewModel;
                var runspace = Assert.Single(vm.Runspaces);
                await vm.OpenDocumentFromPathAsync(source, ct);
                var document = vm.SelectedDocument!;
                Assert.Null(await vm.ApplyBreakpointTracepointAsync(runspace,
                    await AddLineAsync(vm, runspace, 3), new TracepointInfo("Station health", ["station", "signal"])));
                Assert.Null(await vm.ApplyBreakpointPolicyAsync(runspace,
                    await AddLineAsync(vm, runspace, 4), "$signal -eq 24", hitFilter));
                await AddLineAsync(vm, runspace, 5);

                runspace.CommandText = "$null = Set-PSBreakpoint -Command 'Write-ConsoleOnly' -Action {}";
                await vm.RunCommandCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.Breakpoints.Count == 4);

                vm.NewDocumentCommand.Execute(null);
                vm.SelectedDocument!.Text = "'unsaved and transient'";
                await AddLineAsync(vm, runspace, 1);
                vm.SelectedDocument = document;
                document.Text = "# unsaved insertion\n" + document.Text;
                Assert.Equal(4, Assert.Single(runspace.Breakpoints, row => row.IsTracepoint).Line);

                await vm.NewRunspaceCommand.ExecuteAsync(null);
                var second = vm.SelectedRunspace!;
                var (watch, error) = await vm.AddNamedBreakpointAsync(second, BreakpointKind.Variable, "${line status}",
                    VariableBreakpointAccess.ReadWrite, sourcePath: null);
                Assert.Null(error);
                await vm.ToggleBreakpointEnabledCommand.ExecuteAsync(watch);
                Assert.False(watch!.Enabled);
                Assert.Null(await vm.ApplyBreakpointPolicyAsync(second, watch, namedCondition, namedFilter));

                await vm.FlushProfileWritesAsync();
                var store = shell.Host.Services.GetRequiredService<IBreakpointWorkspaceStore>();
                var disk = await store.LoadAsync(artifactRoot, ct);
                Assert.Equal(4, disk.Count);
                Assert.All(disk.Where(item => item.RunspaceName == runspace.Name), item => Assert.Equal(source, item.SourcePath));
                Assert.Equal(3, Assert.Single(disk, item => item.Tracepoint is not null).Line);
                Assert.Equal(hitFilter, Assert.Single(disk, item => item.Kind == BreakpointKind.Line && item.Condition is not null).HitFilter);
            }

            await File.WriteAllTextAsync(source, "# inserted externally\n" + saved.Replace("'obsolete line'", "'replacement'"), ct);
            await using var reopened = await UiTestHost.LaunchMainWindowAsync(artifactRoot, persistBreakpoints: true);
            var restoredVm = reopened.ViewModel;
            var restored = Assert.Single(restoredVm.Runspaces);
            Assert.Equal("runspace1", restored.Name);
            Assert.Equal(3, restored.Breakpoints.Count);
            Assert.Equal(4, Assert.Single(restored.Breakpoints, row => row.IsTracepoint).Line);
            var filtered = Assert.Single(restored.Breakpoints, row => row.Condition is not null);
            Assert.Equal(5, filtered.Line);
            Assert.Equal(hitFilter, filtered.HitFilter);
            Assert.Equal(0, filtered.HitCount);
            var unbound = Assert.Single(restored.Breakpoints, row => row.IsUnbound);
            Assert.False(unbound.CanNavigate);
            Assert.Equal("Saved line 5", unbound.Trigger);
            Assert.Equal(source, unbound.Path);
            Assert.Equal("Restored 3 saved breakpoints (1 unbound).", restored.BreakpointWorkspaceStatusText);

            await restoredVm.OpenDocumentFromPathAsync(source, ct);
            var reopenedDocument = restoredVm.SelectedDocument!;
            Assert.Equal(new[] { 4, 5 }, reopenedDocument.BreakpointLines.ToArray());
            Assert.Equal(new[] { 4 }, reopenedDocument.TracepointLines);
            reopened.Window.FindControl<MenuItem>("BreakpointsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var manager = Assert.Single(reopened.Window.OwnedWindows.OfType<BreakpointsWindow>());
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(manager, "debugger-restored-breakpoints.png", reopened.ContentRoot)));
            manager.Close();

            await restoredVm.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => restored.IsDebuggerStopped && reopenedDocument.CurrentExecutionLine == 5);
            Assert.Equal("Relay 07", Assert.Single(restored.TraceCaptures).Values[0].DisplayValue);
            await restoredVm.ContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !restored.IsBusy);
            Assert.Contains("replacement", restored.ResultRows);
            await restoredVm.FlushProfileWritesAsync();
            Assert.Contains(await reopened.Host.Services.GetRequiredService<IBreakpointWorkspaceStore>().LoadAsync(artifactRoot, ct),
                definition => definition.RunspaceName == "runspace2" && !definition.Enabled);

            await restoredVm.NewRunspaceCommand.ExecuteAsync(null);
            var other = restoredVm.SelectedRunspace!;
            Assert.Equal("runspace2", other.Name);
            var named = Assert.Single(other.Breakpoints);
            Assert.Equal(("${line status}", "Variable · Read/write", false), (named.Trigger, named.KindLabel, named.Enabled));
            Assert.Equal((namedCondition, namedFilter, 0), (named.Condition, named.HitFilter, named.HitCount));
            Assert.Empty(reopenedDocument.BreakpointLines);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task SavingTheScriptCheckpointsTheMovedLineAndWindowCloseFlushesIt()
    {
        var root = Directory.CreateTempSubdirectory("psa-breakpoint-flush-");
        var source = Path.Combine(root.FullName, "save-before-close.ps1");
        var ct = TestContext.Current.CancellationToken;
        var store = new GatedStore();
        try
        {
            await File.WriteAllTextAsync(source, "'checkpoint'", ct);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(root.FullName,
                services => services.AddSingleton<IBreakpointWorkspaceStore>(store), persistBreakpoints: true);
            try
            {
                var vm = shell.ViewModel;
                var runspace = Assert.Single(vm.Runspaces);
                await vm.OpenDocumentFromPathAsync(source, ct);
                await AddLineAsync(vm, runspace, 1);
                await store.WriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                vm.SelectedDocument!.Text = "# saved insertion\n" + vm.SelectedDocument.Text;
                await vm.SaveSelectedDocumentAsync(ct);
                Assert.False(vm.SelectedDocument.IsDirty);
                shell.Window.Close();
                Assert.True(shell.Window.IsVisible);
                store.AllowWrite.TrySetResult();
                await UiTestHost.WaitForAsync(() => !shell.Window.IsVisible);

                var disk = Assert.Single(await store.LoadAsync(root.FullName, ct));
                Assert.Equal(2, disk.Line);
                Assert.Equal(2, WorkspaceBreakpointAnchor.Resolve(await File.ReadAllTextAsync(source, ct), disk.Line, disk.Anchor!));
            }
            finally
            {
                store.AllowWrite.TrySetResult();
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static async Task<BreakpointViewModel> AddLineAsync(
        MainWindowViewModel vm, RunspaceTabViewModel runspace, int line)
    {
        var prior = runspace.Breakpoints.Select(row => row.Id).ToHashSet();
        vm.SelectedDocument!.CaretLine = line;
        await vm.ToggleBreakpointCommand.ExecuteAsync(null);
        return Assert.Single(runspace.Breakpoints, row => !prior.Contains(row.Id));
    }

    private sealed class GatedStore : IBreakpointWorkspaceStore
    {
        private readonly JsonBreakpointWorkspaceStore _store = new();

        public TaskCompletionSource WriteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowWrite { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<SavedWorkspaceBreakpoint>> LoadAsync(string artifactRoot, CancellationToken cancellationToken = default) =>
            _store.LoadAsync(artifactRoot, cancellationToken);

        public async Task SaveAsync(string artifactRoot, IReadOnlyList<SavedWorkspaceBreakpoint> breakpoints,
            CancellationToken cancellationToken = default)
        {
            WriteStarted.TrySetResult();
            await AllowWrite.Task.WaitAsync(cancellationToken);
            await _store.SaveAsync(artifactRoot, breakpoints, cancellationToken);
        }
    }
}
