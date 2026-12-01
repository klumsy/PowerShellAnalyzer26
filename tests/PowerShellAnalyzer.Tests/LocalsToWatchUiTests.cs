using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class LocalsToWatchUiTests
{
    [AvaloniaTheory]
    [InlineData("signal level", "${signal level}")]
    [InlineData("signal {level}", "${signal `{level`}}")]
    public async Task AddToWatchSeedsTheSelectedFrameAndLaterStopsRefreshPassively(string name, string expression)
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("psa-locals-watch-");
        try
        {
            var path = Path.Combine(folder.FullName, "sensor-reading.ps1");
            await File.WriteAllTextAsync(path, $$"""
                {{expression}} = 11
                function Read-Sensor {
                    {{expression}} = 17
                    $sensor = [PowerShellAnalyzer.Tests.DebuggerDataTipTrap]::new()
                    $null = {{expression}}
                    {{expression}} = 31
                    $null = {{expression}}
                }
                Read-Sensor
                """, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(artifactRoot: folder.FullName);
            var (window, vm) = (shell.Window, shell.ViewModel);
            window.Width = 1080;
            window.SetInspectorPaneWidth(220);
            var runspace = Assert.Single(vm.Runspaces);
            await vm.OpenDocumentFromPathAsync(path, token);
            foreach (var line in new[] { 5, 7 })
            {
                Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(path, line, cancellationToken: token));
            }
            runspace.WatchExpressionInput = "Get-Date";
            await vm.EvaluateWatchExpressionCommand.ExecuteAsync(null);
            var draft = Assert.Single(runspace.WatchEntries);

            await vm.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.CurrentExecutionLine == 5 &&
                draft.EvaluationState == DebuggerWatchEvaluationState.ManualOnly);
            var stop = runspace.CurrentDebuggerStop!;
            var active = runspace.SelectedCallStackFrame!;
            var caller = Assert.Single(runspace.CallStackFrames, frame => frame.Index != active.Index && frame.FrameInfo.ScriptPath == path);
            var trap = Assert.IsType<DebuggerDataTipTrap>(Assert.Single(runspace.DebuggerLocals, local => local.Name == "sensor").RawValue);
            Click(window, window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
            var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
            var locals = debugger.FindControl<DataGrid>("DebuggerLocalsList")!;
            var watch = debugger.FindControl<DataGrid>("WatchList")!;
            var add = debugger.FindControl<Button>("AddLocalToWatchButton")!;
            runspace.SelectedCallStackFrame = caller;
            var callerLocal = await SelectLocalAsync(name);
            Assert.Equal("11", callerLocal.DisplayValue);
            Assert.Equal("Add selected local to Watch", AutomationProperties.GetName(add));
            vm.EditWatchEntryCommand.Execute(draft);
            runspace.WatchExpressionInput = "Get- unfinished";
            var revision = runspace.DebuggerCommandContextVersion;
            var transcript = runspace.ConsoleTranscript;
            var caret = vm.SelectedDocument!.CaretOffset;
            await UiTestHost.WaitForAsync(() => add.IsEffectivelyEnabled && add.Bounds.Width > 0);

            runspace.IsDebuggerWatchExpanded = false;
            await UiTestHost.WaitForAsync(() => !watch.IsEffectivelyVisible);
            Click(window, add);
            await UiTestHost.WaitForAsync(() => watch.IsEffectivelyVisible);
            var entry = Assert.Single(runspace.WatchEntries, row => row.Expression == expression);
            Assert.Equal(("11", "System.Int32", caller.Index), (entry.DisplayValue, entry.TypeName, entry.LastUpdatedFrameIndex));
            Assert.Null(entry.RawValue);
            Assert.Equal(DebuggerWatchEvaluationState.Ready, entry.EvaluationState);
            Assert.Same(draft, runspace.EditingWatchEntry);
            Assert.Same(draft, runspace.SelectedWatchEntry);
            Assert.Equal("Get- unfinished", runspace.WatchExpressionInput);
            Assert.Equal(revision, runspace.DebuggerCommandContextVersion);
            Assert.Same(stop, runspace.CurrentDebuggerStop);
            Assert.Same(caller, runspace.SelectedCallStackFrame);
            Assert.Equal(caret, vm.SelectedDocument.CaretOffset);
            Assert.True(vm.CancelWatchEdit());
            Click(window, add);
            Assert.Same(entry, Assert.Single(runspace.WatchEntries, row => row.Expression == expression));
            Assert.Same(entry, runspace.SelectedWatchEntry);

            runspace.SelectedCallStackFrame = active;
            await UiTestHost.WaitForAsync(() => entry.DisplayValue == "17" && entry.LastUpdatedFrameIndex == active.Index);
            Assert.False(vm.AddLocalToWatchCommand.CanExecute(callerLocal));
            var oldSensor = await SelectLocalAsync("sensor");
            Click(window, add);
            var sensor = Assert.Single(runspace.WatchEntries, row => row.Expression == "$sensor");
            Assert.Equal($"<{oldSensor.TypeName}>", sensor.DisplayValue);
            Assert.Null(sensor.RawValue);
            Assert.Equal(0, trap.Calls);
            Assert.Equal(transcript, runspace.ConsoleTranscript);
            await UiTestHost.WaitForAsync(() => watch.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == expression));
            var buttonBounds = new Rect(add.TranslatePoint(default, debugger)!.Value, add.Bounds.Size);
            Assert.True(new Rect(debugger.Bounds.Size).Contains(buttonBounds));
            if (name == "signal level")
            {
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-add-local-to-watch.png", shell.ContentRoot)));
            }

            await vm.ContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.CurrentExecutionLine == 7 && entry.DisplayValue == "31");
            Assert.NotEqual(stop.StopId, runspace.CurrentDebuggerStop?.StopId);
            Assert.False(vm.AddLocalToWatchCommand.CanExecute(oldSensor));
            var requestVersion = sensor.WatchRequestVersion;
            vm.AddLocalToWatchCommand.Execute(oldSensor);
            Assert.Equal(requestVersion, sensor.WatchRequestVersion);
            Assert.Equal(3, runspace.WatchEntries.Count);
            Assert.Equal(0, trap.Calls);
            await vm.ContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);

            async Task<DebuggerVariableViewModel> SelectLocalAsync(string name)
            {
                var local = Assert.Single(runspace.DebuggerLocals, row => row.Name == name);
                locals.ScrollIntoView(local, column: null);
                await UiTestHost.WaitForAsync(() => Row() is { Bounds.Height: > 0 });
                Click(window, Row()!);
                await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedDebuggerLocal, local) && add.IsEffectivelyEnabled);
                return local;

                DataGridRow? Row() => locals.GetVisualDescendants().OfType<DataGridRow>()
                    .FirstOrDefault(row => ReferenceEquals(row.DataContext, local));
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static void Click(Window window, Control control)
    {
        var position = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(position, MouseButton.Left);
        window.MouseUp(position, MouseButton.Left);
    }
}
