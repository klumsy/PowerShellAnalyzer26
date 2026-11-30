using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerConsoleUiTests
{
    [AvaloniaFact]
    public async Task EnterStepsFromTheSelectedCallerAndQuitReturnsToTheCommandPrompt()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(TestPaths.GetFixturePath("debug-console.ps1"), TestContext.Current.CancellationToken);
        var document = vm.SelectedDocument!;
        document.CaretLine = 7;
        await vm.ToggleBreakpointCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(7));
        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 7);

        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var commandBox = workspace.FindControl<TextBox>("CommandBox")!;
        Click(shell.Window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
        var stack = shell.Window.FindControl<DebuggerToolView>("InspectorDebuggerView")!.FindControl<ListBox>("CallStackList")!;
        Assert.Equal("Debug Console", commandBox.PlaceholderText);
        await SelectCallerAsync();
        var originalStop = runspace.CurrentDebuggerStop;
        const string consoleCommand = "$Host.UI.WriteLine('Console output at this stop')";
        Submit(consoleCommand);
        await UiTestHost.WaitForAsync(() => string.IsNullOrEmpty(commandBox.Text) &&
            runspace.TranscriptBlocks.Any(block => block.CommandText == consoleCommand &&
                block.OutputTranscriptText.Contains("Console output at this stop", StringComparison.Ordinal) &&
                !string.IsNullOrWhiteSpace(block.CompletionPromptText)));
        Assert.Same(originalStop, runspace.CurrentDebuggerStop);
        Assert.Equal(7, document.CurrentExecutionLine);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debug-console-stop-bound-history.png", shell.ContentRoot)));

        Submit("s");
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 1 &&
            string.IsNullOrEmpty(commandBox.Text));

        Assert.Equal("Invoke-DebugConsoleNested", runspace.SelectedCallStackFrame?.FrameInfo.FunctionName);
        Assert.StartsWith("Paused at ", runspace.StatusText, StringComparison.Ordinal);
        Assert.DoesNotContain(" via .", runspace.StatusText, StringComparison.Ordinal);
        Assert.Single(runspace.TranscriptBlocks, block => block.CommandText == "s");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debug-console-stepped.png", shell.ContentRoot)));

        await SelectCallerAsync();
        Submit("quit");
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !runspace.IsDebuggerStopped &&
            string.IsNullOrEmpty(commandBox.Text) &&
            runspace.TranscriptBlocks.Any(block => block.CommandText == "quit" && !string.IsNullOrWhiteSpace(block.CompletionPromptText)));

        Assert.Equal("Command", commandBox.PlaceholderText);
        Assert.Null(document.CurrentExecutionLine);
        Assert.Empty(runspace.CallStackFrames);
        Assert.Equal("Execution stopped.", runspace.StatusText);
        Assert.DoesNotContain("nested-output", runspace.ResultRows);
        Assert.DoesNotContain("after", runspace.ResultRows);
        Assert.DoesNotContain(runspace.ConsoleEntries, item => item.Category == "error");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debug-console-quit.png", shell.ContentRoot)));
        return;

        async Task SelectCallerAsync()
        {
            var caller = Assert.Single(runspace.CallStackFrames,
                frame => frame.FrameInfo.FunctionName == "Invoke-DebugConsoleCaller");
            ListBoxItem? FindRow() => stack.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(row =>
                ReferenceEquals(row.DataContext, caller) && row.IsEffectivelyVisible && row.Bounds.Height > 0);
            await UiTestHost.WaitForAsync(() => FindRow() is not null);
            Click(FindRow()!);
            Assert.Same(caller, runspace.SelectedCallStackFrame);
        }

        void Click(Control control)
        {
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), shell.Window)!.Value;
            shell.Window.MouseDown(point, MouseButton.Left);
            shell.Window.MouseUp(point, MouseButton.Left);
        }

        void Submit(string command)
        {
            Assert.True(commandBox.Focus());
            shell.Window.KeyTextInput(command);
            Assert.Equal(command, commandBox.Text);
            shell.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        }
    }
}
