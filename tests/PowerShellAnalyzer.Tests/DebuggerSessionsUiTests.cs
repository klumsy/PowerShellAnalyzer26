using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerSessionsUiTests
{
    [AvaloniaFact]
    public async Task InspectsAndStopsOnlyTheReviewedBackgroundExecution()
    {
        var folder = Directory.CreateTempSubdirectory("psa-debug-snapshot-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            var relayPath = Path.Combine(folder.FullName, "Read-Relay.ps1");
            var pierPath = Path.Combine(folder.FullName, "Read-Pier.ps1");
            await File.WriteAllTextAsync(relayPath, """
                function Read-RelayPacket {
                    $packet = [pscustomobject]@{ Station = 'North relay'; Reading = 42 }
                    $status = 'Checking'
                    $packet.Reading++
                    $status = 'Ready'
                    'background should not reach this statement'
                }
                $survey = 'Coastal network'
                Read-RelayPacket
                """, token);
            await File.WriteAllTextAsync(pierPath, "$pier = 'East quay'\n$pier\n", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(folder.FullName);
            var vm = shell.ViewModel;
            var relay = Assert.Single(vm.Runspaces);
            Assert.True(vm.TryRenameRunspace(relay, "Relay telemetry"));
            await PauseAsync(relay, relayPath, 3);
            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var pier = vm.SelectedRunspace!;
            await PauseAsync(pier, pierPath, 2);
            var foregroundStop = pier.CurrentDebuggerStop;
            var foregroundFrame = pier.SelectedCallStackFrame;
            var foregroundDocument = vm.SelectedDocument!;
            var foregroundCaret = foregroundDocument.CaretOffset;
            relay.CommandText = "'background draft'";
            pier.CommandText = "'foreground draft'";

            var sessions = OpenSessions(shell.Window);
            var model = Assert.IsType<DebuggerSessionsViewModel>(sessions.DataContext);
            model.SelectedSession = Assert.Single(model.Sessions, row => ReferenceEquals(row.Runspace, relay));
            var old = Assert.IsType<DebuggerSessionsViewModel.ResumeTicket>(model.CaptureSelectedStop());
            var oldSnapshot = Assert.IsType<DebuggerSessionsViewModel.SnapshotTicket>(model.CaptureSelectedSnapshot());
            var syntheticAttach = old with { WorkbenchStop = old.WorkbenchStop! with { IsAttachedRunspace = true } };
            Assert.False(DebuggerSessionsViewModel.AllowsStop(syntheticAttach));
            await ChooseActionAsync(sessions, "Inspect Stop...");
            var snapshotWindow = Assert.Single(sessions.OwnedWindows.OfType<DebuggerStopHistoryWindow>());
            var history = Assert.IsType<DebuggerStopHistoryViewModel>(snapshotWindow.DataContext);
            Assert.True(history.IsSingleSnapshot);
            Assert.Same(oldSnapshot.Recording, history.SelectedStop);
            Assert.Null(history.Navigate);
            Assert.Equal(3, history.SelectedFrame!.Source!.MarkedLine);
            Assert.False(snapshotWindow.FindControl<ListBox>("StopHistoryList")!.IsEffectivelyVisible);
            Assert.False(snapshotWindow.FindControl<Button>("StopHistoryGoToSource")!.IsEffectivelyVisible);
            var packet = Assert.Single(history.SelectedFrame.Locals, row => row.Name == "packet");
            history.SelectedLocal = packet;
            var members = snapshotWindow.FindControl<Button>("StopHistoryViewMembers")!;
            await UiTestHost.WaitForAsync(() => members.IsEffectivelyEnabled && members.Bounds.Width > 0);
            Click(snapshotWindow, members);
            await UiTestHost.WaitForAsync(() => history.ShowMembers && snapshotWindow.FindControl<TreeView>("StopHistoryMembers")!.IsEffectivelyVisible);
            Assert.Contains(history.ViewedStructure!.Members, row => row.Name == "Reading" && row.Value == "42");
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(snapshotWindow, "debug-sessions-background-snapshot.png", shell.ContentRoot)));
            Assert.Same(foregroundStop, pier.CurrentDebuggerStop);
            Assert.Same(old.WorkbenchStop, relay.CurrentDebuggerStop);

            Assert.True(await model.TryResumeAsync(old, DebugResumeActionKind.StepOver));
            await UiTestHost.WaitForAsync(() => relay.CurrentDebuggerStop?.Line == 4 && model.CanControlSelected);
            Assert.Same(oldSnapshot.Recording, history.SelectedStop);
            Assert.Equal(3, history.SelectedFrame!.Source!.MarkedLine);
            snapshotWindow.Close();
            Assert.Null(model.OpenSnapshot(oldSnapshot));
            Assert.False(await model.TryStopReviewedAsync(old));

            await ChooseActionAsync(sessions, "Stop Execution...");
            var review = Assert.Single(sessions.OwnedWindows.OfType<DebuggerSessionStopReviewWindow>());
            Assert.Equal("Relay telemetry", review.FindControl<TextBlock>("StopReviewSession")!.Text);
            Assert.Equal("Workbench runspace", review.FindControl<TextBlock>("StopReviewKind")!.Text);
            Assert.EndsWith("Read-Relay.ps1:4:5", review.FindControl<TextBlock>("StopReviewLocation")!.Text, StringComparison.Ordinal);
            var confirm = review.FindControl<Button>("StopReviewConfirm")!;
            var reviewed = Assert.IsType<DebuggerSessionsViewModel.ResumeTicket>(model.CaptureSelectedStop());
            Assert.True(confirm.IsEnabled);
            Assert.True(await model.TryResumeAsync(reviewed, DebugResumeActionKind.StepOver));
            await UiTestHost.WaitForAsync(() => relay.CurrentDebuggerStop?.Line == 5 && !confirm.IsEnabled);
            Assert.False(await model.TryStopReviewedAsync(reviewed));
            Click(review, review.FindControl<Button>("StopReviewCancel")!);
            await UiTestHost.WaitForAsync(() => !review.IsVisible);
            Assert.True(relay.IsBusy);

            await ChooseActionAsync(sessions, "Stop Execution...");
            review = Assert.Single(sessions.OwnedWindows.OfType<DebuggerSessionStopReviewWindow>());
            confirm = review.FindControl<Button>("StopReviewConfirm")!;
            await UiTestHost.WaitForAsync(() => confirm.IsEffectivelyEnabled && confirm.Bounds.Width > 0);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(review, "debug-sessions-stop-review.png", shell.ContentRoot)));
            Click(review, confirm);
            await UiTestHost.WaitForAsync(() => !relay.IsBusy && relay.StatusText == "Execution stopped.");
            Assert.DoesNotContain(relay.ResultRows, row => row is string text && text.Contains("should not reach", StringComparison.Ordinal));
            Assert.Same(pier, vm.SelectedRunspace);
            Assert.Same(foregroundStop, pier.CurrentDebuggerStop);
            Assert.Same(foregroundFrame, pier.SelectedCallStackFrame);
            Assert.Same(foregroundDocument, vm.SelectedDocument);
            Assert.Equal(foregroundCaret, foregroundDocument.CaretOffset);
            Assert.Equal("'background draft'", relay.CommandText);
            Assert.Equal("'foreground draft'", pier.CommandText);
            Assert.True(sessions.IsVisible);

            async Task PauseAsync(RunspaceTabViewModel runspace, string path, int line)
            {
                await vm.OpenDocumentFromPathAsync(path, token);
                Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(path, line, cancellationToken: token));
                await vm.DebugDocumentCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => runspace.CurrentDebuggerStop?.Line == line && runspace.CaptureCurrentDebuggerSnapshot() is not null);
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task StepsAndContinuesAnExactBackgroundStopWithoutSwitchingTheActiveWorkbench()
    {
        var folder = Directory.CreateTempSubdirectory("psa-background-step-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            var firstPath = Path.Combine(folder.FullName, "Read-Relay.ps1");
            var secondPath = Path.Combine(folder.FullName, "Measure-Pier.ps1");
            await File.WriteAllTextAsync(firstPath, "$site = 'Relay'\n$watts = 42\n$watts + 1\n", token);
            await File.WriteAllTextAsync(secondPath, "$site = 'Pier'\n$depth = 18\n$depth\n", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var first = Assert.Single(vm.Runspaces);
            Assert.True(vm.TryRenameRunspace(first, "Relay telemetry"));
            await PauseAsync(first, firstPath);
            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var second = vm.SelectedRunspace!;
            Assert.True(vm.TryRenameRunspace(second, "Pier survey"));
            await PauseAsync(second, secondPath);
            var foregroundStop = second.CurrentDebuggerStop;
            var foregroundFrame = second.SelectedCallStackFrame;
            var foregroundDocument = vm.SelectedDocument!;
            var caret = foregroundDocument.CaretOffset;
            second.CommandText = "'pending foreground input'";
            first.CommandText = "'pending background input'";
            var sessions = OpenSessions(shell.Window);
            sessions.Width = sessions.MinWidth;
            var model = Assert.IsType<DebuggerSessionsViewModel>(sessions.DataContext);
            var list = sessions.FindControl<ListBox>("DebugSessionsList")!;
            var relayRow = Assert.Single(model.Sessions, item => ReferenceEquals(item.Runspace, first));
            await UiTestHost.WaitForAsync(() => list.ContainerFromItem(relayRow) is { Bounds.Height: > 0 });
            Click(sessions, list.ContainerFromItem(relayRow)!);
            Assert.Same(relayRow, model.SelectedSession);
            var old = Assert.IsType<DebuggerSessionsViewModel.ResumeTicket>(model.CaptureSelectedStop());
            var canceledMenu = await OpenActionsMenuAsync(sessions);
            var actionsButton = sessions.FindControl<Button>("DebugSessionsActions")!;
            sessions.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await UiTestHost.WaitForAsync(() => !canceledMenu.IsOpen && actionsButton.ContextMenu is null);
            Assert.True(sessions.IsVisible);
            Assert.Same(old.WorkbenchStop, first.CurrentDebuggerStop);
            await ChooseActionAsync(sessions, "Step Over");
            await UiTestHost.WaitForAsync(() => first.CurrentDebuggerStop is { Line: 3 } stop && stop.StopId != old.WorkbenchStop!.StopId &&
                model.CanControlSelected && model.Feedback.StartsWith("Step Over requested", StringComparison.Ordinal));
            var stepped = first.CurrentDebuggerStop;
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(sessions, "debug-sessions-background-step.png", shell.ContentRoot)));
            Assert.False(await model.TryResumeAsync(old, DebugResumeActionKind.Continue));
            Assert.Same(stepped, first.CurrentDebuggerStop);
            Assert.Equal("Read-Relay.ps1:3:1", relayRow.Location);
            Assert.Same(second, vm.SelectedRunspace);
            Assert.Same(foregroundDocument, vm.SelectedDocument);
            Assert.Equal(caret, foregroundDocument.CaretOffset);
            Assert.Same(foregroundStop, second.CurrentDebuggerStop);
            Assert.Same(foregroundFrame, second.SelectedCallStackFrame);
            Assert.Equal("'pending foreground input'", second.CommandText);
            Assert.Equal("'pending background input'", first.CommandText);
            Assert.True(sessions.IsVisible);
            Assert.Same(relayRow, model.SelectedSession);

            await ChooseActionAsync(sessions, "Continue");
            await UiTestHost.WaitForAsync(() => !first.IsBusy && !model.CanControlSelected && model.Summary == "1 paused / 2 sessions");
            Assert.Contains("43", first.ConsoleTranscript, StringComparison.Ordinal);
            Assert.Same(foregroundStop, second.CurrentDebuggerStop);
            Assert.Same(relayRow, model.SelectedSession);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(sessions, "debug-sessions-background-continue.png", shell.ContentRoot)));

            async Task PauseAsync(RunspaceTabViewModel runspace, string path)
            {
                await vm.OpenDocumentFromPathAsync(path, token);
                Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(path, 2, cancellationToken: token));
                await vm.DebugDocumentCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => runspace.CurrentDebuggerStop is { Line: 2 } && !runspace.IsApplyingDebuggerStop);
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task PrivateSessionControlRejectsATicketFromBeforeRestart()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(files.CallerPath, "$sample = 23\n$sample + 1\n", token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        await vm.OpenDocumentFromPathAsync(files.CallerPath, token);
        var current = vm.SelectedRunspace!;
        var sessions = OpenSessions(shell.Window);
        var model = Assert.IsType<DebuggerSessionsViewModel>(sessions.DataContext);
        var debugger = Assert.IsType<OwnedScriptDebuggerViewModel>(vm.PrepareOwnedScriptDebugger());
        debugger.CopyWorkspaceBreakpoints = false;
        debugger.Launch();
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        model.SelectedSession = Assert.Single(model.Sessions, item => ReferenceEquals(item.PrivateDebugger, debugger));
        var old = Assert.IsType<DebuggerSessionsViewModel.ResumeTicket>(model.CaptureSelectedStop());
        await ChooseActionAsync(sessions, "Step Over");
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.SourceExcerpt?.MarkedLine == 2);
        await debugger.RestartAsync();
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.SourceExcerpt?.MarkedLine == 1);
        var fresh = Assert.IsType<DebuggerSessionsViewModel.ResumeTicket>(model.CaptureSelectedStop());
        Assert.NotEqual(old.PrivateStop!.Value.Generation, fresh.PrivateStop!.Value.Generation);
        Assert.False(await model.TryResumeAsync(old, DebugResumeActionKind.Continue));
        Assert.False(await model.TryStopReviewedAsync(old));
        Assert.Equal(fresh.PrivateStop.Value.Id, debugger.StopId);
        await ChooseActionAsync(sessions, "Inspect Stop...");
        var snapshot = Assert.Single(sessions.OwnedWindows.OfType<DebuggerStopHistoryWindow>());
        var history = Assert.IsType<DebuggerStopHistoryViewModel>(snapshot.DataContext);
        Assert.True(history.IsSingleSnapshot);
        Assert.Equal(1, history.SelectedFrame!.Source!.MarkedLine);
        snapshot.Close();
        await ChooseActionAsync(sessions, "Stop Execution...");
        var review = Assert.Single(sessions.OwnedWindows.OfType<DebuggerSessionStopReviewWindow>());
        var confirm = review.FindControl<Button>("StopReviewConfirm")!;
        await UiTestHost.WaitForAsync(() => confirm.IsEffectivelyEnabled && confirm.Bounds.Width > 0);
        Click(review, confirm);
        await UiTestHost.WaitForAsync(() => debugger.Status == "Stopped" && !model.CanUseSelectedActions);
        Assert.Same(current, vm.SelectedRunspace);
        Assert.False(current.IsBusy);
        Assert.True(sessions.IsVisible);
        Assert.Empty(shell.Window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
    }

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

    private static async Task ChooseActionAsync(DebuggerSessionsWindow sessions, string label)
    {
        var menu = await OpenActionsMenuAsync(sessions);
        var item = Assert.Single(menu.Items.OfType<MenuItem>(), menuItem => Equals(menuItem.Header, label));
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    private static async Task<ContextMenu> OpenActionsMenuAsync(DebuggerSessionsWindow sessions)
    {
        var button = sessions.FindControl<Button>("DebugSessionsActions")!;
        await UiTestHost.WaitForAsync(() => button.IsEffectivelyEnabled && button.Bounds.Width > 0);
        Click(sessions, button);
        await UiTestHost.WaitForAsync(() => button.ContextMenu?.IsOpen == true);
        return button.ContextMenu!;
    }

    private static void Click(Window window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }
}
