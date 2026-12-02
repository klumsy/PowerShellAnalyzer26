using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerSessionsUiTests
{
    [AvaloniaFact]
    public async Task LiveOverviewRevealsTheExactPausedOwnerWithoutMovingEitherStop()
    {
        var folder = Directory.CreateTempSubdirectory("psa-debug-sessions-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            var relayPath = Path.Combine(folder.FullName, "Read-Relay.ps1");
            var pierPath = Path.Combine(folder.FullName, "Measure-Pier.ps1");
            await File.WriteAllTextAsync(relayPath, "$relay = 'North Beacon'\n$reading = 42\n$reading\n", token);
            await File.WriteAllTextAsync(pierPath, "$pier = 'East Quay'\n$depth = 18\n$depth\n", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(folder.FullName);
            var vm = shell.ViewModel;
            var window = shell.Window;
            var relay = Assert.Single(vm.Runspaces);
            Assert.True(vm.TryRenameRunspace(relay, "Relay telemetry"));
            await vm.OpenDocumentFromPathAsync(relayPath, token);
            Assert.NotNull(await relay.Session.ToggleLineBreakpointAsync(relayPath, 2, cancellationToken: token));
            await vm.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => relay.IsDebuggerStopped);
            var relayStop = relay.CurrentDebuggerStop;
            Assert.Equal((relayPath, 2), (relayStop!.ScriptPath, relayStop.Line));

            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var pier = Assert.IsType<RunspaceTabViewModel>(vm.SelectedRunspace);
            await vm.OpenDocumentFromPathAsync(pierPath, token);
            var pierDocument = vm.SelectedDocument;
            var sessions = OpenSessions(window);
            var model = Assert.IsType<DebuggerSessionsViewModel>(sessions.DataContext);
            var list = sessions.FindControl<ListBox>("DebugSessionsList")!;
            var summary = sessions.FindControl<TextBlock>("DebugSessionsSummary")!;
            var reveal = sessions.FindControl<Button>("DebugSessionsReveal")!;
            var relayRow = Assert.Single(model.Sessions, row => ReferenceEquals(row.Runspace, relay));
            var pierRow = Assert.Single(model.Sessions, row => ReferenceEquals(row.Runspace, pier));
            Assert.Same(pierRow, model.SelectedSession);
            Assert.False(reveal.IsEnabled);
            Assert.Equal("1 paused / 2 sessions", summary.Text);
            Assert.True(vm.TryRenameRunspace(pier, "Pier survey"));
            Assert.Same(pierRow, model.SelectedSession);
            Assert.Equal("Pier survey", pierRow.Name);

            Assert.NotNull(await pier.Session.ToggleLineBreakpointAsync(pierPath, 3, cancellationToken: token));
            await vm.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => summary.Text == "2 paused / 2 sessions" && reveal.IsEnabled);
            var pierStop = pier.CurrentDebuggerStop;
            Assert.Equal((pierPath, 3), (pierStop!.ScriptPath, pierStop.Line));
            Assert.Same(pierDocument, vm.SelectedDocument);
            Assert.Same(pierRow, model.SelectedSession);
            Assert.Equal("Read-Relay.ps1:2:1", relayRow.Location);
            Assert.Equal("Measure-Pier.ps1:3:1", pierRow.Location);

            var badges = window.GetVisualDescendants().OfType<PathIcon>().Where(badge => badge.Name == "RunspacePausedBadge").ToArray();
            Assert.Equal(2, badges.Count(badge => badge.IsEffectivelyVisible));
            await UiTestHost.WaitForAsync(() => list.ContainerFromItem(relayRow) is { Bounds.Height: > 0 });
            Click(sessions, Assert.IsType<ListBoxItem>(list.ContainerFromItem(relayRow)));
            Assert.Same(pier, vm.SelectedRunspace);
            Assert.Same(relayRow, model.SelectedSession);
            Assert.True(reveal.IsEnabled);
            sessions.Width = sessions.MinWidth;
            sessions.Height = sessions.MinHeight;
            await UiTestHost.WaitForAsync(() => sessions.ClientSize == new Size(sessions.MinWidth, sessions.MinHeight));
            Assert.True(new Rect(sessions.ClientSize).Contains(new Rect(reveal.TranslatePoint(default, sessions)!.Value, reveal.Bounds.Size)));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(sessions, "debug-sessions-two-paused.png", shell.ContentRoot)));

            Click(sessions, reveal);
            await UiTestHost.WaitForAsync(() => !sessions.IsVisible && ReferenceEquals(vm.SelectedRunspace, relay) &&
                vm.SelectedDocument?.SourcePath == relayPath && vm.SelectedDocument.CurrentExecutionLine == 2);
            Assert.Same(relayStop, relay.CurrentDebuggerStop);
            Assert.Same(pierStop, pier.CurrentDebuggerStop);
            Assert.True(window.FindControl<DebuggerToolView>("InspectorDebuggerView")!.IsEffectivelyVisible);

            sessions = OpenSessions(window);
            summary = sessions.FindControl<TextBlock>("DebugSessionsSummary")!;
            await vm.ContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !relay.IsBusy && summary.Text == "1 paused / 2 sessions");
            Assert.Same(pierStop, pier.CurrentDebuggerStop);
            Assert.Single(badges, badge => badge.IsEffectivelyVisible);
            Assert.True(await vm.RemoveRunspaceAsync(relay, reset: false, relay.ExecutionRevision, relay.CommandTextRevision));
            model = Assert.IsType<DebuggerSessionsViewModel>(sessions.DataContext);
            Assert.Equal("1 paused / 1 session", summary.Text);
            var remaining = Assert.Single(model.Sessions);
            Assert.Same(pier, remaining.Runspace);
            Assert.Same(remaining, model.SelectedSession);
            list = sessions.FindControl<ListBox>("DebugSessionsList")!;
            await UiTestHost.WaitForAsync(() => list.ContainerFromItem(remaining) is { Bounds.Height: > 0 });
            Assert.True(Assert.IsType<ListBoxItem>(list.ContainerFromItem(remaining)).Focus());
            sessions.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await UiTestHost.WaitForAsync(() => !sessions.IsVisible && ReferenceEquals(vm.SelectedRunspace, pier));
            Assert.Same(pierStop, pier.CurrentDebuggerStop);
            await vm.ContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !pier.IsBusy);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task OpenDebuggerRestoresTheExistingPrivateDebuggerWithoutTouchingWorkbench()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(files.CallerPath, "$sample = 23\n$sample\n", token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await shell.ViewModel.OpenDocumentFromPathAsync(files.CallerPath, token);
        var current = Assert.Single(shell.ViewModel.Runspaces);
        current.CommandText = "not yet executed";

        var sessions = OpenSessions(shell.Window);
        var model = Assert.IsType<DebuggerSessionsViewModel>(sessions.DataContext);
        var privateDebugger = Assert.IsType<OwnedScriptDebuggerViewModel>(shell.ViewModel.PrepareOwnedScriptDebugger());
        privateDebugger.CopyWorkspaceBreakpoints = false;
        privateDebugger.Launch();
        await UiTestHost.WaitForAsync(() => privateDebugger.CanResume && model.Summary == "1 paused / 2 sessions");
        var stopId = privateDebugger.StopId;
        var list = sessions.FindControl<ListBox>("DebugSessionsList")!;
        var row = Assert.Single(model.Sessions, row => ReferenceEquals(row.PrivateDebugger, privateDebugger));
        Assert.False(row.CanRevealSource);
        await UiTestHost.WaitForAsync(() => list.ContainerFromItem(row) is { Bounds.Height: > 0 });
        Click(sessions, list.ContainerFromItem(row)!);
        Click(sessions, sessions.FindControl<Button>("DebugSessionsOpen")!);
        var owned = Assert.Single(shell.Window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
        Assert.True(owned.IsVisible);
        Assert.Same(privateDebugger, owned.DataContext);
        Assert.Equal(stopId, privateDebugger.StopId);
        Assert.False(sessions.IsVisible);
        Assert.Same(current, shell.ViewModel.SelectedRunspace);
        Assert.Equal("not yet executed", current.CommandText);
        Assert.False(current.IsBusy);
    }

    private static DebuggerSessionsWindow OpenSessions(MainWindow window)
    {
        window.FindControl<MenuItem>("DebuggerSessionsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return Assert.Single(window.OwnedWindows.OfType<DebuggerSessionsWindow>());
    }

    private static void Click(Window window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }
}
