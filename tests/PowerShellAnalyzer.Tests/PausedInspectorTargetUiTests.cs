using System.Management.Automation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class PausedInspectorTargetUiTests
{
    [AvaloniaFact]
    public async Task PickerFollowsLiveAndCapturedTargetsWithoutBorrowingFrameAuthority()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1160;
        window.Height = 810;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var inspector = window.FindControl<InspectorToolView>("InspectorPropertiesView")!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var dock = workspace.FindControl<ToggleButton>("DockPropertiesButton")!;
        var picker = inspector.FindControl<ComboBox>("InspectorTargetPicker")!;
        var script = TestPaths.GetFixturePath("paused-inspector-targets.ps1");
        await shell.ViewModel.OpenDocumentFromPathAsync(script);
        Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(script, line: 6, cancellationToken: TestContext.Current.CancellationToken));

        Press(Key.F5, PhysicalKey.F5);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.CurrentDebuggerStop?.Line == 6 &&
            Entry("Caption")?.DisplayValue == "Captured output");
        var output = Assert.IsType<InspectorTargetViewModel>(picker.SelectedItem);
        Assert.Equal("Output", output.SourceKind);
        Assert.True(Entry("Caption")!.IsReadOnly);
        var active = runspace.SelectedCallStackFrame!;
        var caller = Assert.Single(runspace.CallStackFrames, frame => frame.FrameInfo.FunctionName == "Invoke-InspectorCaller");

        SelectLocal("activeRecord");
        await UiTestHost.WaitForAsync(() => Entry("Status") is { DisplayValue: "Active frame", IsEditable: true });
        var activeTarget = Assert.IsType<InspectorTargetViewModel>(picker.SelectedItem);
        Assert.Contains("activeRecord", activeTarget.DisplayName, StringComparison.Ordinal);
        var activeEntry = Assert.IsType<PropertyEntryViewModel>(Entry("Status"));
        SelectLocal("otherRecord");
        await UiTestHost.WaitForAsync(() => Entry("Other")?.DisplayValue == "Second active object");
        Assert.Contains("otherRecord", runspace.SelectedInspectorTarget!.DisplayName, StringComparison.Ordinal);
        await PickAsync(output);
        await UiTestHost.WaitForAsync(() => Entry("Caption") is { IsReadOnly: true });
        Assert.DoesNotContain(runspace.InspectorEntries, entry => entry.Name == "Other");

        runspace.SelectedCallStackFrame = caller;
        await UiTestHost.WaitForAsync(() => runspace.DebuggerLocals.Any(local => local.Name == "callerRecord"));
        SelectLocal("callerRecord");
        await UiTestHost.WaitForAsync(() => Entry("Owner") is { DisplayValue: "Caller frame", IsReadOnly: true });
        var callerTarget = Assert.IsType<InspectorTargetViewModel>(picker.SelectedItem);
        Assert.NotSame(activeTarget, callerTarget);
        runspace.WatchExpressionInput = "$callerRecord";
        await shell.ViewModel.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        var watch = Assert.Single(runspace.WatchEntries, entry => entry.Expression == "$callerRecord");
        Assert.Equal(DebuggerWatchEvaluationState.Ready, watch.EvaluationState);
        runspace.SelectedWatchEntry = null;
        runspace.SelectedWatchEntry = watch;
        await UiTestHost.WaitForAsync(() => runspace.SelectedInspectorTarget?.SourceKind == "Watch" &&
            Entry("Owner") is { DisplayValue: "Caller frame", IsReadOnly: true });
        var watchTarget = Assert.IsType<InspectorTargetViewModel>(picker.SelectedItem);
        await PickAsync(callerTarget);
        runspace.SelectedCallStackFrame = active;
        await UiTestHost.WaitForAsync(() => Entry("Owner") is { DisplayValue: "Caller frame", IsReadOnly: true });
        Assert.Same(callerTarget, picker.SelectedItem);
        runspace.InspectorSearchText = "Owner";
        Assert.All(runspace.InspectorEntries, entry => Assert.True(entry.IsReadOnly));
        runspace.InspectorSearchText = string.Empty;

        Click(window, dock);
        await UiTestHost.WaitForAsync(() => workspace.FindControl<Border>("OutputPropertiesPane")!.IsEffectivelyVisible);
        var restoreRail = window.FindControl<Border>("InspectorRestoreRail")!;
        var debuggerButton = Assert.Single(((StackPanel)restoreRail.Child!).Children.OfType<Button>(), button =>
            Avalonia.Automation.AutomationProperties.GetName(button) == "Show debugger");
        Click(window, debuggerButton);
        await UiTestHost.WaitForAsync(() => window.FindControl<DebuggerToolView>("InspectorDebuggerView")!.IsEffectivelyVisible);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-paused-target-picker.png", shell.ContentRoot)));

        await PickAsync(activeTarget);
        await UiTestHost.WaitForAsync(() => Entry("Status") is { IsEditable: true });
        Assert.Same(activeTarget.RawValue, runspace.CurrentInspectorRawValue);
        Assert.DoesNotContain(runspace.InspectorEntries, entry => ReferenceEquals(entry, activeEntry));
        Press(Key.F5, PhysicalKey.F5, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !runspace.IsDebuggerStopped &&
            Entry("Caption") is { IsEditable: true });
        Assert.DoesNotContain(activeTarget, runspace.InspectorTargets);
        Assert.DoesNotContain(callerTarget, runspace.InspectorTargets);
        Assert.DoesNotContain(watchTarget, runspace.InspectorTargets);
        runspace.SelectedInspectorTarget = callerTarget;
        Assert.Null(runspace.SelectedInspectorTarget);
        Assert.Empty(runspace.InspectorEntries);
        Assert.Equal("Active frame", PSObject.AsPSObject(activeTarget.RawValue).Properties["Status"].Value);

        PropertyEntryViewModel? Entry(string name) => runspace.InspectorEntries.FirstOrDefault(entry => entry.Name == name);
        void SelectLocal(string name) => runspace.SelectedDebuggerLocal = Assert.Single(runspace.DebuggerLocals, local => local.Name == name);
        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None) =>
            window.KeyPress(key, modifiers, physical, null);
        async Task PickAsync(InspectorTargetViewModel target)
        {
            var index = runspace.InspectorTargets.IndexOf(target);
            Assert.True(index >= 0);
            Click(window, picker);
            await UiTestHost.WaitForAsync(() => picker.IsDropDownOpen && picker.ContainerFromIndex(index)?.IsEffectivelyVisible == true);
            var row = picker.ContainerFromIndex(index)!;
            Click(TopLevel.GetTopLevel(row)!, row);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(picker.SelectedItem, target));
        }
    }

    private static void Click(TopLevel topLevel, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), topLevel)!.Value;
        topLevel.MouseDown(point, MouseButton.Left);
        topLevel.MouseUp(point, MouseButton.Left);
    }
}
