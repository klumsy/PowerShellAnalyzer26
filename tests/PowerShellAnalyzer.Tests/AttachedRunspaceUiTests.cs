using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class AttachedRunspaceUiTests
{
    [AvaloniaFact]
    public async Task ChildSourceAndLocalsAppearAndDebugMenuDetachesWithoutStoppingChild()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        using var child = new AttachedRunspaceFixture();
        var token = TestContext.Current.CancellationToken;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var menuItem = shell.Window.FindControl<MenuItem>("DetachDebuggerMenuItem")!;
        var debugMenu = Assert.IsType<MenuItem>(menuItem.Parent);
        var debugger = shell.Window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var modeButton = shell.Window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!;
        var command = UiTestHost.FindRequiredDescendant<TextBox>(shell.Window, "CommandBox");
        shell.Window.Width = 1060;
        shell.Window.Height = 740;
        shell.Window.SetInspectorPaneWidth(280);
        Assert.False(shell.ViewModel.DetachDebuggerCommand.CanExecute(null));
        try
        {
            await UiTestHost.WaitForAsync(() => child.AttachGate.HasEntered);
            command.Focus();
            command.Text = child.AttachCommand;
            command.CaretIndex = command.Text.Length;
            shell.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await UiTestHost.WaitForAsync(() => child.IsAttached);
            child.AttachGate.Release();

            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.CurrentDebuggerStop is not null &&
                shell.ViewModel.SelectedDocument?.SourcePath == child.ScriptPath && shell.ViewModel.SelectedDocument.CurrentExecutionLine == 6);
            Assert.Equal("Attached runspace", runspace.DebuggerStopReason);
            Assert.Equal("Invoke-AttachChildProbe", runspace.SelectedCallStackFrame!.FrameInfo.FunctionName);
            Assert.Contains(runspace.DebuggerLocals, row => row.Name == "childValue" && row.DisplayValue == "41");
            Assert.False(shell.ViewModel.CanOpenQuickWatch);
            Assert.False(shell.ViewModel.ToggleBreakpointCommand.CanExecute(null));
            Assert.False(shell.ViewModel.ShowNextStatementCommand.CanExecute(null));
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
            Assert.True(editor.TextArea.Focus());
            editor.CaretOffset = editor.Document.GetLineByNumber(7).Offset;
            shell.Window.KeyPress(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
            shell.Window.KeyRelease(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
            Assert.Empty(runspace.Session.GetBreakpointSnapshot());
            Assert.Equal(0, child.NativeBreakpointCount);
            command.Focus();
            command.Text = "Get-";
            command.CaretIndex = command.Text.Length;
            shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
            await UiTestHost.WaitForAsync(() => runspace.StatusText == "Completion is unavailable in an attached runspace.");
            Click(shell.Window, modeButton);
            await UiTestHost.WaitForAsync(() => debugger.IsEffectivelyVisible && debugger.Bounds.Width > 0);
            Assert.False(debugger.FindControl<Button>("ShowNextStatementButton")!.IsEffectivelyEnabled);
            shell.Window.KeyPress(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped &&
                shell.ViewModel.SelectedDocument?.CurrentExecutionLine == 7 &&
                runspace.DebuggerLocals.Any(row => row.Name == "childValue" && row.DisplayValue == "42"));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-attached-runspace.png", shell.ContentRoot)));

            command.Text = "'draft stays here'";
            Click(shell.Window, debugMenu);
            await UiTestHost.WaitForAsync(() => debugMenu.IsSubMenuOpen && menuItem.IsEffectivelyEnabled && menuItem.Bounds.Width > 0);
            Assert.False(shell.Window.FindControl<MenuItem>("ShowNextStatementMenuItem")!.IsEffectivelyEnabled);
            Click(TopLevel.GetTopLevel(menuItem)!, menuItem);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !runspace.IsDebuggerStopped && !child.IsAttached && child.TailGate.HasEntered);
            Assert.False(child.Invocation.IsCompleted);
            Assert.False(shell.ViewModel.DetachDebuggerCommand.CanExecute(null));
            Assert.Null(shell.ViewModel.SelectedDocument!.CurrentExecutionLine);
            Assert.Equal("'draft stays here'", command.Text);
            child.TailGate.Release();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            await child.Invocation.WaitAsync(deadline.Token);
            Assert.Equal("child-tail", Assert.Single(child.Output).BaseObject);
        }
        finally
        {
            child.ReleaseGates();
            await runspace.Session.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    private static void Click(TopLevel topLevel, Control control)
    {
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), topLevel)!.Value;
        topLevel.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
        topLevel.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
    }
}
