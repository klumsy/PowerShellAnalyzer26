using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerPauseUiTests
{
    [AvaloniaFact]
    public async Task PausingFromTheToolIsPendingThenShowsTheRealStatementAndCanResume()
    {
        using var gate = new DebuggerPauseTestGate();
        var directory = Directory.CreateTempSubdirectory("psa-pause-ui-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            var path = Path.Combine(directory.FullName, "Collect-SensorReading.ps1");
            const string script = """
                #region @1 Collect sensor reading
                $station = 'North Beacon'
                $samples = 42
                $condition = 'Collecting'
                Wait-ForSensorReading
                $condition = 'Ready'
                [pscustomobject]@{
                    Station = $station
                    Samples = $samples
                    Condition = $condition
                }
                #endregion
                """;
            await File.WriteAllTextAsync(path, script, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(directory.FullName);
            var vm = shell.ViewModel;
            var runspace = Assert.Single(vm.Runspaces);
            runspace.CommandText = $"function global:Wait-ForSensorReading {{ {gate.Call} }}; Clear-Host";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var peer = vm.SelectedRunspace!;
            vm.SelectedRunspace = runspace;
            await vm.OpenFolderAsync(directory.FullName);
            await vm.OpenDocumentFromPathAsync(path, token);
            var document = vm.SelectedDocument!;

            var debugger = shell.Window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
            var pause = debugger.FindControl<Button>("PauseDebuggerButton")!;
            var menu = shell.Window.FindControl<MenuItem>("PauseDebuggerMenuItem")!;
            Click(shell.Window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
            Assert.False(vm.PauseDebugCommand.CanExecute(null));
            Assert.Same(vm.PauseDebugCommand, menu.Command);

            await vm.DebugDocumentCommand.ExecuteAsync(null);
            try
            {
                await gate.Entered.WaitAsync(TimeSpan.FromSeconds(6), token);
                await UiTestHost.WaitForAsync(() => pause.IsEffectivelyVisible && pause.IsEffectivelyEnabled &&
                    pause.Bounds is { Width: > 0, Height: > 0 } && pause.TranslatePoint(default, shell.Window) is not null);
                var pauseHint = Assert.IsType<string>(ToolTip.GetTip(pause));
                Assert.Contains("may skip a line breakpoint's hit count or action", pauseHint, StringComparison.Ordinal);
                Assert.Equal(pauseHint, ToolTip.GetTip(menu));
                Assert.Equal(pauseHint, AutomationProperties.GetHelpText(pause));
                Assert.Equal(pauseHint, AutomationProperties.GetHelpText(menu));
                Click(pause);
                await UiTestHost.WaitForAsync(() => runspace.IsDebuggerPausePending && !vm.PauseDebugCommand.IsRunning);
                Assert.False(pause.IsEffectivelyEnabled);
                Assert.False(runspace.IsDebuggerStopped);
                Assert.Null(document.CurrentExecutionLine);
                Assert.Equal("Pause pending", runspace.DebuggerFooterStatus);
                var actions = debugger.FindControl<WrapPanel>("DebugActionBar")!;
                var restart = debugger.FindControl<Button>("RestartDebuggerButton")!;
                Assert.Equal(new[] { pause, restart }, actions.Children.OfType<Button>().Where(button => button.IsEffectivelyVisible));
                Assert.True(restart.IsEffectivelyEnabled);
                await UiTestHost.WaitForAsync(() => debugger.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                    block.IsEffectivelyVisible && block.Text == "Pause requested. Waiting for a PowerShell statement."));
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-pause-requested.png", shell.ContentRoot)));

                vm.SelectedRunspace = peer;
                Assert.False(peer.IsDebuggerPausePending);
                Assert.False(vm.PauseDebugCommand.CanExecute(null));
            }
            finally
            {
                gate.Release();
            }

            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped);
            Assert.False(runspace.IsDebuggerPausePending);
            Assert.False(peer.IsDebuggerStopped);
            Assert.Same(peer, vm.SelectedRunspace);
            Assert.Equal((path, 6), (runspace.CurrentDebuggerStop!.ScriptPath, runspace.CurrentDebuggerStop.Line));
            vm.SelectedRunspace = runspace;
            await UiTestHost.WaitForAsync(() => document.CurrentExecutionLine == 6 &&
                debugger.GetVisualDescendants().OfType<TextBlock>().Any(block => block.IsEffectivelyVisible && block.Text == "Paused on request"));
            Assert.Contains(runspace.DebuggerLocals, local => local.Name == "condition" && local.DisplayValue == "Collecting");
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-paused-on-request.png", shell.ContentRoot)));
            Assert.False(vm.PauseDebugCommand.CanExecute(null));

            Assert.True(UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor").TextArea.Focus());
            shell.Window.KeyPress(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
            await UiTestHost.WaitForAsync(() => document.CurrentExecutionLine == 7);
            Assert.Contains(runspace.DebuggerLocals, local => local.Name == "condition" && local.DisplayValue == "Ready");
            shell.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
            Assert.Single(runspace.ResultRows);
            Assert.Null(document.CurrentExecutionLine);

            void Click(Control control)
            {
                var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), shell.Window)!.Value;
                shell.Window.MouseDown(point, MouseButton.Left);
                shell.Window.MouseUp(point, MouseButton.Left);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
