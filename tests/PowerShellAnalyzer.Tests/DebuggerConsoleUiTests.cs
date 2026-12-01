using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerConsoleUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelEvalPreservesTheBreakpointTranscriptAndDraft(bool keyboard)
    {
        var directory = Directory.CreateTempSubdirectory("psa-debug-console-eval-");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(directory.FullName);
            var vm = shell.ViewModel;
            var window = shell.Window;
            window.Width = window.MinWidth;
            window.Height = 700;
            window.SetInspectorPaneWidth(220);
            var token = TestContext.Current.CancellationToken;
            var runspace = Assert.Single(vm.Runspaces);
            var document = Assert.Single(vm.Documents);
            document.Text = await File.ReadAllTextAsync(TestPaths.GetFixturePath("debug-console.ps1"), token);
            vm.ToggleFileExplorerCommand.Execute(null);
            document.CaretLine = 7;
            await vm.ToggleBreakpointCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(7));
            await vm.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 7);
            window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var stop = runspace.CurrentDebuggerStop;
            var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            var commandBox = workspace.FindControl<TextBox>("CommandBox")!;
            var cancel = workspace.FindControl<Button>("CommandStopButton")!;
            Assert.Equal("Stop", cancel.Content);
            var initialWidth = cancel.Bounds.Width;
            const string expression = "$sharedValue; $Host.UI.WriteLine('Measuring...'); Start-Sleep -Seconds 15; 'unexpected tail'";
            Assert.True(commandBox.Focus());
            window.KeyTextInput(expression);
            Press(Key.Enter, PhysicalKey.Enter);
            var command = vm.RunCommandCommand.ExecutionTask!;
            await UiTestHost.WaitForAsync(() => runspace.ConsoleEntries.Any(entry => entry.Text == "Measuring...") &&
                Equals(cancel.Content, "Cancel Eval") &&
                cancel.IsEffectivelyEnabled && string.IsNullOrEmpty(commandBox.Text));
            Assert.False(vm.StepOverCommand.CanExecute(null));
            Assert.False(vm.ContinueDebugCommand.CanExecute(null));
            Assert.False(vm.RunToCursorCommand.CanExecute(null));
            var pending = runspace.PendingDebuggerCommand!;
            Assert.False(await runspace.Session.TryResumeDebuggerAsync(DebugResumeActionKind.StepOver, pending.StopId, token));

            const string draft = "Get-Variable sharedValue";
            window.KeyTextInput(draft);
            Assert.Equal(draft, commandBox.Text);
            if (keyboard)
            {
                Press(Key.F5, PhysicalKey.F5, RawInputModifiers.Shift);
            }
            else
            {
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debug-console-cancel-eval-compact.png", shell.ContentRoot)));
                var point = cancel.TranslatePoint(new Point(cancel.Bounds.Width / 2, cancel.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }
            await command.WaitAsync(TimeSpan.FromSeconds(4), token);
            Assert.Equal("Debug Console evaluation canceled. Script remains paused.", runspace.StatusText);
            Assert.Equal(draft, commandBox.Text);
            Assert.Equal(initialWidth, cancel.Bounds.Width);
            Assert.Equal("Stop", cancel.Content);
            Assert.Same(stop, runspace.CurrentDebuggerStop);
            Assert.Equal(7, document.CurrentExecutionLine);
            Assert.True(vm.ContinueDebugCommand.CanExecute(null));
            var block = Assert.Single(runspace.TranscriptBlocks, row => row.CommandText == expression);
            Assert.Contains("Measuring...", block.OutputTranscriptText, StringComparison.Ordinal);
            Assert.Contains("leaf-value", block.OutputTranscriptText, StringComparison.Ordinal);
            Assert.Contains("[Debug Console evaluation canceled]", block.OutputTranscriptText, StringComparison.Ordinal);
            Assert.DoesNotContain("unexpected tail", block.OutputTranscriptText, StringComparison.Ordinal);
            Assert.False(string.IsNullOrEmpty(block.CompletionPromptText));
            Assert.DoesNotContain(runspace.ConsoleEntries, item => item.Category == "error");
            if (!keyboard)
            {
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debug-console-canceled-compact.png", shell.ContentRoot)));
            }
            await vm.ContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Contains("after"));

            void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPress(key, modifiers, physical, null);
                window.KeyRelease(key, modifiers, physical, null);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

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
