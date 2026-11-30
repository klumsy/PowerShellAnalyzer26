using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class BreakpointManagerMutationUiTests
{
    [AvaloniaFact]
    public async Task ManagerDisableAndRemoveFollowTheirOriginalPauseRatherThanTheNextStop()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-manager-stale-action-");
        try
        {
            var path = Path.Combine(directory.FullName, "manager-stale.ps1");
            await File.WriteAllTextAsync(path, "'first'\n'second'\n'after'", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(directory.FullName);
            using var consoleGate = new DebuggerPauseTestGate();
            var vm = shell.ViewModel;
            var owner = vm.SelectedRunspace!;
            await vm.OpenDocumentFromPathAsync(path, token);
            var document = vm.SelectedDocument!;
            document.CaretLine = 1;
            await vm.ToggleBreakpointCommand.ExecuteAsync(null);
            var entry = Assert.Single(owner.Breakpoints);
            document.CaretLine = 3;
            await vm.ToggleBreakpointCommand.ExecuteAsync(null);
            var target = Assert.Single(owner.Breakpoints, row => row.Id != entry.Id);

            await vm.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => owner.IsDebuggerStopped && document.CurrentExecutionLine == 1);
            var first = owner.CurrentDebuggerStop!;
            var console = owner.Session.ExecuteDebuggerCommandAsync(consoleGate.Call, first.ActiveFrameIndex, token);
            await consoleGate.Entered.WaitAsync(token);

            shell.Window.FindControl<MenuItem>("BreakpointsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var manager = Assert.Single(shell.Window.OwnedWindows.OfType<BreakpointsWindow>());
            var grid = manager.FindControl<DataGrid>("BreakpointGrid")!;
            var toggle = manager.FindControl<Button>("ToggleBreakpointEnabledButton")!;
            var remove = manager.FindControl<Button>("RemoveBreakpointButton")!;
            grid.SelectedItem = target;
            Invoke(toggle);
            await UiTestHost.WaitForAsync(() => vm.ToggleBreakpointEnabledCommand.IsRunning);
            Invoke(remove);
            await UiTestHost.WaitForAsync(() => vm.RemoveBreakpointCommand.IsRunning);

            await vm.StepOverCommand.ExecuteAsync(null);
            consoleGate.Release();
            await console;
            await UiTestHost.WaitForAsync(() => owner.IsDebuggerStopped && owner.CurrentDebuggerStop?.StopId > first.StopId &&
                !vm.ToggleBreakpointEnabledCommand.IsRunning && !vm.RemoveBreakpointCommand.IsRunning);
            Assert.Equal(2, owner.CurrentDebuggerStop!.Line);
            Assert.Same(target, Assert.Single(owner.Breakpoints, row => row.Id != entry.Id));
            Assert.True(target.Enabled);

            grid.SelectedItem = target;
            Invoke(toggle);
            await UiTestHost.WaitForAsync(() => !target.Enabled && !vm.ToggleBreakpointEnabledCommand.IsRunning);
            Invoke(remove);
            await UiTestHost.WaitForAsync(() => owner.Breakpoints.Count == 1 && !vm.RemoveBreakpointCommand.IsRunning);
            Assert.DoesNotContain(owner.Session.GetBreakpointSnapshot(), row => row.Id == target.Id);
            manager.Close();
            await vm.ContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !owner.IsBusy && owner.ResultRows.Contains("after"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void Invoke(Button button)
    {
        Assert.True(button.IsEffectivelyEnabled);
        Assert.IsAssignableFrom<IInvokeProvider>(ControlAutomationPeer.CreatePeerForElement(button)).Invoke();
    }
}
