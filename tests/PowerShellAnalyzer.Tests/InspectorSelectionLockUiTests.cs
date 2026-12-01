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

public sealed class InspectorSelectionLockUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LockRetainsTheExactCapturedObjectAndUnlockFollowsTheCurrentResult(bool docked)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = docked ? 1050 : window.MinWidth;
        window.Height = docked ? 660 : window.MinHeight;
        window.SetInspectorPaneWidth(220);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        runspace.PreferredOutputPropertiesWidth = 220;
        var inspector = window.FindControl<InspectorToolView>("InspectorPropertiesView")!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var picker = inspector.FindControl<ComboBox>("InspectorTargetPicker")!;
        var button = inspector.FindControl<ToggleButton>("InspectorSelectionLock")!;
        await PopulateAsync(shell, runspace);
        if (docked)
        {
            var dock = workspace.FindControl<ToggleButton>("DockPropertiesButton")!;
            await UiTestHost.WaitForAsync(() => dock.Bounds.Width > 0);
            Click(dock);
            await UiTestHost.WaitForAsync(() => workspace.FindControl<Border>("OutputPropertiesPane")!.IsEffectivelyVisible &&
                button.IsEffectivelyVisible);
        }
        runspace.SelectedResultGrouping = RunspaceTabViewModel.NoResultGrouping;
        var source = runspace.GroupedResultsTreeSource!;
        source.RowSelection!.SelectedIndex = new IndexPath(0);
        await UiTestHost.WaitForAsync(() => IsReading(runspace, 0, "Harbor") && button.IsEffectivelyEnabled);
        var original = runspace.SelectedInspectorTarget;
        var originalSnapshot = runspace.CurrentInspectorSnapshot;
        Assert.Equal("Lock Properties selection", AutomationProperties.GetName(button));
        if (docked)
        {
            Click(button);
        }
        else
        {
            Assert.True(button.Focus());
            Press(window, Key.Space, PhysicalKey.Space);
        }
        Assert.True(runspace.IsInspectorSelectionLocked);
        Assert.True(button.IsChecked);
        Assert.Equal("Unlock Properties selection", AutomationProperties.GetName(button));
        if (docked)
        {
            var dock = workspace.FindControl<ToggleButton>("DockPropertiesButton")!;
            var pane = workspace.FindControl<Border>("OutputPropertiesPane")!;
            Click(dock);
            await UiTestHost.WaitForAsync(() => !pane.IsEffectivelyVisible && button.IsEffectivelyVisible);
            Assert.True(button.IsChecked);
            Click(dock);
            await UiTestHost.WaitForAsync(() => pane.IsEffectivelyVisible && button.IsEffectivelyVisible);
            Assert.True(button.IsChecked);
        }

        source.RowSelection.SelectedIndex = new IndexPath(1);
        await UiTestHost.WaitForAsync(() => runspace.SelectedResultRow?.OutputIndex == 1);
        Assert.True(IsReading(runspace, 0, "Harbor"));
        Assert.Same(original, picker.SelectedItem);
        Assert.Same(originalSnapshot, runspace.CurrentInspectorSnapshot);
        var type = inspector.FindControl<TextBlock>("InspectorTypeName")!;
        Assert.True(button.TranslatePoint(default, inspector) is { } action && type.TranslatePoint(default, inspector) is { } typeOrigin &&
            action.X >= typeOrigin.X + type.Bounds.Width && action.X + button.Bounds.Width <= inspector.Bounds.Width);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window,
            docked ? "inspector-selection-locked-docked.png" : "inspector-selection-locked-700.png", shell.ContentRoot)));
        Click(button);
        await UiTestHost.WaitForAsync(() => IsReading(runspace, 1, "Hilltop"));
        Assert.False(runspace.IsInspectorSelectionLocked);
        Assert.False(button.IsChecked);

        Click(button);
        Assert.True(runspace.IsInspectorSelectionLocked);
        Assert.True(picker.Focus());
        window.KeyTextInput("harbor");
        await UiTestHost.WaitForAsync(() => IsReading(runspace, 0, "Harbor"));
        Assert.False(runspace.IsInspectorSelectionLocked);
        Assert.False(button.IsChecked);
        Assert.Equal(1, runspace.SelectedResultRow?.OutputIndex);
    }

    [AvaloniaFact]
    public async Task ConsoleSelectionDoesNotReplaceTheHeldTargetUntilUnlock()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var inspector = shell.Window.FindControl<InspectorToolView>("InspectorPropertiesView")!;
        var button = inspector.FindControl<ToggleButton>("InspectorSelectionLock")!;
        await PopulateAsync(shell, runspace);
        await UiTestHost.WaitForAsync(() => IsReading(runspace, 0, "Harbor") && button.IsEffectivelyEnabled);
        Click(button);
        Assert.True(runspace.IsInspectorSelectionLocked);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Console;
        runspace.SelectedOutput = new OutputEntryViewModel("output", "Hilltop", runspace.ResultRows[1], DateTimeOffset.UtcNow);
        Assert.True(IsReading(runspace, 0, "Harbor"));
        Assert.True(button.IsChecked);
        Click(button);
        await UiTestHost.WaitForAsync(() => IsReading(runspace, 1, "Hilltop"));
        Assert.False(button.IsChecked);
    }

    [AvaloniaFact]
    public async Task LockBelongsToItsRunspaceAndDoesNotSurviveANewCapture()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var inspector = shell.Window.FindControl<InspectorToolView>("InspectorPropertiesView")!;
        var button = inspector.FindControl<ToggleButton>("InspectorSelectionLock")!;
        await PopulateAsync(shell, runspace);
        await UiTestHost.WaitForAsync(() => IsReading(runspace, 0, "Harbor") && button.IsEffectivelyEnabled);
        Click(button);
        Assert.True(runspace.IsInspectorSelectionLocked);
        var target = runspace.SelectedInspectorTarget!;
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var other = vm.SelectedRunspace!;
        Assert.NotSame(runspace, other);
        Assert.False(other.IsInspectorSelectionLocked);
        Assert.False(button.IsEffectivelyEnabled);
        await PopulateAsync(shell, other);
        await UiTestHost.WaitForAsync(() => IsReading(other, 0, "Harbor") && button.IsEffectivelyEnabled);
        Click(button);
        Assert.True(other.IsInspectorSelectionLocked);
        vm.SelectedRunspace = runspace;
        await UiTestHost.WaitForAsync(() => button.IsChecked == true && ReferenceEquals(runspace.SelectedInspectorTarget, target));
        Assert.NotSame(target.RawValue, other.CurrentInspectorRawValue);

        runspace.CommandText = "[pscustomobject]@{ Name = 'Replacement'; Reading = 42 }";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => IsReading(runspace, 0, "Replacement"));
        Assert.False(runspace.IsInspectorSelectionLocked);
        Assert.False(button.IsChecked);
        Assert.DoesNotContain(target, runspace.InspectorTargets);
        Assert.True(other.IsInspectorSelectionLocked);

        vm.SelectedRunspace = other;
        await UiTestHost.WaitForAsync(() => button.IsChecked == true);
        other.InspectorTargets.Clear();
        Assert.False(other.IsInspectorSelectionLocked);
        Assert.False(button.IsChecked);
        Assert.False(button.IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public async Task BreakpointRetiresAStreamingOutputLockWithoutBorrowingThePreviousTarget()
    {
        using var barrier = new PipelineTestBarrier();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var inspector = shell.Window.FindControl<InspectorToolView>("InspectorPropertiesView")!;
        var button = inspector.FindControl<ToggleButton>("InspectorSelectionLock")!;
        var document = Assert.Single(vm.Documents);
        document.Text = $"[pscustomobject]@{{ Name = 'Before breakpoint' }}\n{barrier.WaitScript}\n'after stop'\n";
        document.CaretLine = 4;
        await vm.ToggleBreakpointCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(4));
        Press(shell.Window, Key.F5, PhysicalKey.F5);
        try
        {
            await UiTestHost.WaitForAsync(() => barrier.IsReached && runspace.IsBusy && !runspace.IsDebuggerStopped &&
                IsReading(runspace, 0, "Before breakpoint") && button.IsEffectivelyEnabled);
            Click(button);
            Assert.True(runspace.IsInspectorSelectionLocked);
        }
        finally
        {
            barrier.Release();
        }
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 4);
        Assert.False(runspace.IsInspectorSelectionLocked);
        Assert.False(button.IsChecked);
        Assert.False(button.IsEffectivelyEnabled);
        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
    }

    private static async Task PopulateAsync(UiShellHandle shell, RunspaceTabViewModel runspace)
    {
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = """
            [pscustomobject]@{ Name = 'Harbor'; Reading = 23; Status = 'Stable'; Owner = 'Coastal Operations' }
            [pscustomobject]@{ Name = 'Hilltop'; Reading = 31; Status = 'Review'; Owner = 'North Operations' }
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 2 &&
            runspace.InspectorTargets.Count == 2);
    }

    private static bool IsReading(RunspaceTabViewModel runspace, int index, string name) =>
        runspace.ResultRows.Count > index && ReferenceEquals(runspace.CurrentInspectorRawValue, runspace.ResultRows[index]) &&
        runspace.InspectorEntries.Any(entry => entry.Name == "Name" && entry.DisplayValue == name);

    private static void Click(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseDown(point, MouseButton.Left);
        top.MouseUp(point, MouseButton.Left);
    }

    private static void Press(TopLevel top, Key key, PhysicalKey physical)
    {
        top.KeyPress(key, RawInputModifiers.None, physical, null);
        top.KeyRelease(key, RawInputModifiers.None, physical, null);
    }
}
