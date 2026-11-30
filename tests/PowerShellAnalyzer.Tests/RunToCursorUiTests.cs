using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class RunToCursorUiTests
{
    [AvaloniaFact]
    public async Task KeyboardTargetsAnUntitledRunningSnapshotAndRejectsAnEditWithoutMovingTheStop()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var document = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
        var menuItem = shell.Window.FindControl<MenuItem>("RunToCursorMenuItem")!;
        Assert.Same(vm.RunToCursorCommand, menuItem.Command);
        Assert.True(menuItem.Command!.CanExecute(null));
        document.Text = RunToCursorIntegrationTests.Source;
        Assert.Null(document.SourcePath);
        await vm.StepIntoCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 1);
        Assert.True(menuItem.Command.CanExecute(null));
        var stop = runspace.CurrentDebuggerStop;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window);
        Assert.True(editor.TextArea.Focus());
        document.CaretLine = 5;
        document.Text += "\n# edited after launch";
        await vm.RunToCursorCommand.ExecuteAsync(null);
        Assert.Contains("original running source", runspace.StatusText, StringComparison.Ordinal);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Equal(1, document.CurrentExecutionLine);
        Assert.Empty(document.BreakpointLines);

        document.Text = RunToCursorIntegrationTests.Source;
        document.CaretLine = 5;
        shell.Window.KeyPress(Key.F10, RawInputModifiers.Control, PhysicalKey.F10, null);
        await UiTestHost.WaitForAsync(() => runspace.CurrentDebuggerStop?.WasRunToCursor == true && document.CurrentExecutionLine == 5);
        Assert.Equal("Run to cursor", runspace.DebuggerStopReason);
        Assert.Empty(document.BreakpointLines);
        Assert.Empty(runspace.Breakpoints);
        var debugger = shell.Window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!;
        var click = debugger.TranslatePoint(new Point(debugger.Bounds.Width / 2, debugger.Bounds.Height / 2), shell.Window)!.Value;
        shell.Window.MouseDown(click, MouseButton.Left);
        shell.Window.MouseUp(click, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => !vm.RunToCursorCommand.IsRunning &&
            shell.Window.FindControl<DebuggerToolView>("InspectorDebuggerView")!.IsEffectivelyVisible);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-run-to-cursor.png", shell.ContentRoot)));

        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !runspace.IsDebuggerStopped);
        Assert.True(menuItem.Command.CanExecute(null));
        Assert.Equal(10, Assert.Single(runspace.ResultRows));
    }

    [AvaloniaFact]
    public async Task KeyboardStartsTheIdleUntitledDocumentAtTheSelectedStatement()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var document = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
        var runspace = Assert.Single(vm.Runspaces);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window);
        document.Text = RunToCursorIntegrationTests.Source;
        Assert.True(editor.TextArea.Focus());
        document.CaretLine = 4;
        shell.Window.KeyPress(Key.F10, RawInputModifiers.Control, PhysicalKey.F10, null);
        await UiTestHost.WaitForAsync(() => runspace.CurrentDebuggerStop?.WasRunToCursor == true && document.CurrentExecutionLine == 4);
        Assert.Equal(3, Assert.Single(runspace.DebuggerLocals, variable => variable.Name == "value").RawValue);
        Assert.Empty(document.BreakpointLines);
        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        Assert.Equal(10, Assert.Single(runspace.ResultRows));
    }
}
