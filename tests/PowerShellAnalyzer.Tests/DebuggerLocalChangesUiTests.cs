using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerLocalChangesUiTests
{
    [AvaloniaFact]
    public async Task StepHistoryHighlightsChangedLocalsAndShowsThePriorCapture()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1160;
        window.Height = 840;
        window.SetInspectorPaneWidth(315);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var path = DebuggerLocalChangesTests.ScriptPath;
        await shell.ViewModel.OpenDocumentFromPathAsync(path, TestContext.Current.CancellationToken);
        foreach (var line in new[] { DebuggerLocalChangesTests.BeforeSample, DebuggerLocalChangesTests.AfterSample })
        {
            Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(path, line,
                cancellationToken: TestContext.Current.CancellationToken));
        }

        window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && Local("aReading")?.DisplayValue == "Warming up: 1/1");
        Click(window, window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
        var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var stack = debugger.FindControl<ListBox>("CallStackList")!;
        var grid = debugger.FindControl<DataGrid>("DebuggerLocalsList")!;
        var button = debugger.FindControl<Button>("ViewLocalValueButton")!;
        await UiTestHost.WaitForAsync(() => Indicator("aReading") is not null);
        Assert.False(Indicator("aReading")!.IsVisible);

        window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() => Local("aReading")?.DisplayValue == "Warming up: 1/0");
        var inner = runspace.SelectedCallStackFrame!;
        var caller = Assert.Single(runspace.CallStackFrames, frame => frame.Index > inner.Index && frame.FunctionName == "Invoke-SensorCheck");
        Click(window, stack.GetVisualDescendants().OfType<ListBoxItem>().Single(row => ReferenceEquals(row.DataContext, caller)));
        await UiTestHost.WaitForAsync(() => Local("aReading")?.DisplayValue == "Online: 1/1" && Indicator("aReading")?.IsEffectivelyVisible == true);
        Assert.Equal(DebuggerLocalChangesTests.BeforeSample, shell.ViewModel.SelectedDocument?.CurrentExecutionLine);
        Assert.False(Indicator("bLimit")!.IsVisible);
        Assert.False(Indicator("cSensor")!.IsVisible);
        Assert.Equal("Changed since previous stop", AutomationProperties.GetHelpText(Row("aReading")!.GetVisualDescendants()
            .OfType<TextBlock>().Single(label => label.Name == "LocalCellValue")));

        window.SetInspectorPaneWidth(220);
        await UiTestHost.WaitForAsync(() => grid.Bounds.Width is > 0 and <= 220 && Indicator("aReading")?.IsEffectivelyVisible == true);
        var indicator = Indicator("aReading")!;
        var valueCell = Row("aReading")!.GetVisualDescendants().OfType<DataGridCell>()
            .Single(cell => cell.GetVisualDescendants().Contains(indicator));
        var indicatorPosition = indicator.TranslatePoint(default, valueCell)!.Value;
        Assert.True(indicatorPosition.X >= 0 && indicatorPosition.X + indicator.Bounds.Width <= valueCell.Bounds.Width);

        window.SetInspectorPaneWidth(315);
        await UiTestHost.WaitForAsync(() => grid.Bounds.Width > 280);
        Click(window, Row("aReading")!);
        await UiTestHost.WaitForAsync(() => runspace.SelectedDebuggerLocal?.Name == "aReading" && button.IsEnabled);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-scalar-local-changes.png", shell.ContentRoot)));

        Assert.True(button.Focus());
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        var flyout = Assert.IsType<Flyout>(button.Flyout);
        var contents = Assert.IsType<StackPanel>(flyout.Content);
        await UiTestHost.WaitForAsync(() => flyout.IsOpen && contents.IsEffectivelyVisible);
        var previous = contents.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PreviousLocalValueBox");
        Assert.Equal("Warming up: 1/1", previous.Text);
        Assert.True(previous.IsReadOnly && previous.IsEffectivelyVisible);
        var popup = TopLevel.GetTopLevel(previous)!;
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(popup, "debugger-previous-local-value.png", shell.ContentRoot)));

        await shell.ViewModel.StopCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsDebuggerStopped && !flyout.IsOpen);

        DebuggerVariableViewModel? Local(string name) => runspace.DebuggerLocals.SingleOrDefault(local => local.Name == name);
        DataGridRow? Row(string name) => grid.GetVisualDescendants().OfType<DataGridRow>()
            .FirstOrDefault(row => row.DataContext is DebuggerVariableViewModel local && local.Name == name && row.Bounds.Height > 0);
        Ellipse? Indicator(string name) => Row(name)?.GetVisualDescendants().OfType<Ellipse>()
            .SingleOrDefault(ellipse => ellipse.Name == "LocalChangeIndicator");
    }

    private static void Click(Window window, Control target)
    {
        var position = target.TranslatePoint(target.Bounds.Center - target.Bounds.Position, window)!.Value;
        window.MouseDown(position, MouseButton.Left);
        window.MouseUp(position, MouseButton.Left);
    }
}
