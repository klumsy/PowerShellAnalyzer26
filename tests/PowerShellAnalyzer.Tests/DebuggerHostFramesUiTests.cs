using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerHostFramesUiTests
{
    [AvaloniaFact]
    public async Task RevealingHostFramesPreservesNativeIndicesAndUserSelection()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        window.SetInspectorPaneWidth(250);
        var scripts = Path.Combine(shell.ContentRoot, "scripts");
        await vm.OpenFolderAsync(scripts);
        await vm.OpenDocumentFromPathAsync(Path.Combine(scripts, "98-Debugger-Locals-Demo.ps1"), TestContext.Current.CancellationToken);
        var document = vm.SelectedDocument!;
        var lines = document.Text.Split('\n');
        var stopLine = Array.FindIndex(lines, line => line.Contains("# Breakpoint 1: starting values", StringComparison.Ordinal)) + 1;
        var callerLine = Array.FindIndex(lines, line => line.StartsWith("Invoke-StationReading -Station 'Harbor'", StringComparison.Ordinal)) + 1;
        Assert.True(stopLine > 0 && callerLine > stopLine);
        document.CaretLine = stopLine;
        await vm.ToggleBreakpointCommand.ExecuteAsync(null);
        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == stopLine);
        Click(window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
        var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var toggle = debugger.FindControl<Button>("ToggleHostFramesButton")!;
        var stack = debugger.FindControl<ListBox>("CallStackList")!;
        var snapshot = runspace.CurrentDebuggerStop!;
        var hosts = runspace.CallStackFrames.Where(frame => frame.IsHostInfrastructure).ToArray();
        Assert.Equal(2, hosts.Length);
        Assert.Equal([0, 1], runspace.VisibleCallStackFrames.Select(frame => frame.Index));
        Assert.Same(runspace.VisibleCallStackFrames, stack.ItemsSource);
        await UiTestHost.WaitForAsync(() => toggle.IsEffectivelyVisible && Equals(toggle.Content, "Show 2 host frames") &&
            document.ParseSummary == "Parse succeeded.");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-call-stack-user-frames.png", shell.ContentRoot)));
        var caller = runspace.VisibleCallStackFrames[1];
        stack.SelectedItem = caller;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedCallStackFrame, caller) && document.CaretLine == callerLine);
        var callerCaret = document.CaretOffset;
        Click(toggle);
        await UiTestHost.WaitForAsync(() => Equals(toggle.Content, "Hide 2 host frames") &&
            stack.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "PowerShell Analyzer host"));
        Assert.Equal(runspace.CallStackFrames.Select(frame => frame.Index), runspace.VisibleCallStackFrames.Select(frame => frame.Index));
        Assert.Same(caller, runspace.SelectedCallStackFrame);
        Assert.Equal(callerCaret, document.CaretOffset);
        Assert.Equal(stopLine, document.CurrentExecutionLine);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-call-stack-host-frames.png", shell.ContentRoot)));

        stack.SelectedItem = hosts[0];
        Assert.Same(hosts[0], runspace.SelectedCallStackFrame);
        Click(toggle);
        await UiTestHost.WaitForAsync(() => runspace.SelectedCallStackFrame?.Index == snapshot.ActiveFrameIndex);
        Assert.Equal([0, 1], runspace.VisibleCallStackFrames.Select(frame => frame.Index));
        Assert.Contains(runspace.DebuggerLocals, local => local.Name == "state" && local.DisplayValue == "Sampling");
        Assert.Same(snapshot, runspace.CurrentDebuggerStop);
        await vm.StopCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleCallStackFrames.Count == 0);

        void Click(Control control)
        {
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }
    }
}
