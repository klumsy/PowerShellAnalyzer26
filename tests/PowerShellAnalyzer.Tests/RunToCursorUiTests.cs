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
    public async Task KeyboardRunsToTheVerifiedCallerTabWithoutAcceptingAnEditedOrUnrelatedSource()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var other = Assert.Single(vm.Documents);
        var token = TestContext.Current.CancellationToken;
        var entryPath = TestPaths.GetFixturePath("DebuggerFrameNavigation", "entry.ps1");
        var leafPath = TestPaths.GetFixturePath("DebuggerFrameNavigation", "leaf.ps1");
        var callerPath = TestPaths.GetFixturePath("DebuggerFrameNavigation", "caller.ps1");
        await vm.OpenDocumentFromPathAsync(entryPath, token);
        Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(leafPath, 2, cancellationToken: token));
        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument is { CurrentExecutionLine: 2 } leaf && leaf.SourcePath == leafPath);
        var stop = runspace.CurrentDebuggerStop!;
        vm.SelectedDocument = other;
        Assert.False(vm.RunToCursorCommand.CanExecute(null));

        runspace.SelectedCallStackFrame = Assert.Single(runspace.CallStackFrames, frame => frame.FrameInfo.ScriptPath == callerPath);
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == callerPath);
        var caller = vm.SelectedDocument!;
        Assert.True(vm.RunToCursorCommand.CanExecute(null));
        var source = caller.Text;
        caller.Text = "# not the running source\n" + source;
        caller.CaretLine = 5;
        await vm.RunToCursorCommand.ExecuteAsync(null);
        Assert.Contains("original running source", runspace.StatusText, StringComparison.Ordinal);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Empty(caller.BreakpointLines);

        caller.Text = source;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
        await UiTestHost.WaitForAsync(() => editor.Text == source);
        Assert.True(editor.TextArea.Focus());
        editor.CaretOffset = editor.Document.GetLineByNumber(4).Offset;
        shell.Window.KeyPress(Key.F10, RawInputModifiers.Control, PhysicalKey.F10, null);
        shell.Window.KeyRelease(Key.F10, RawInputModifiers.Control, PhysicalKey.F10, null);
        await UiTestHost.WaitForAsync(() => runspace.CurrentDebuggerStop is { WasRunToCursor: true, Line: 4 } next &&
            next.ScriptPath == callerPath && caller.CurrentExecutionLine == 4);
        Assert.Same(caller, vm.SelectedDocument);
        Assert.DoesNotContain("caller-finished", runspace.ResultRows);
        Assert.Empty(caller.BreakpointLines);
        var inspector = shell.Window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!;
        var point = inspector.TranslatePoint(new Point(inspector.Bounds.Width / 2, inspector.Bounds.Height / 2), shell.Window)!.Value;
        shell.Window.MouseDown(point, MouseButton.Left);
        shell.Window.MouseUp(point, MouseButton.Left);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-run-to-cursor-caller.png", shell.ContentRoot)));

        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        Assert.Contains("caller-finished", runspace.ResultRows);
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
