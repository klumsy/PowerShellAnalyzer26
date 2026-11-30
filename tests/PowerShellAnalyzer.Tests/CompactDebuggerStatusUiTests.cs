using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class CompactDebuggerStatusUiTests
{
    [AvaloniaFact]
    public async Task EvalKeepsThePausedDebuggerFooterToOneLineWithoutChangingItsScrollGeometry()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        const int breakpointLine = 7;
        await shell.ViewModel.OpenDocumentFromPathAsync(TestPaths.GetFixturePath("step-debug-script.ps1"),
            TestContext.Current.CancellationToken);
        var document = shell.ViewModel.SelectedDocument!;
        window.Width = 900;
        window.Height = 700;
        window.SetInspectorPaneWidth(220);
        document.CaretLine = breakpointLine;
        document.CaretColumn = 1;
        document.CaretOffset = document.Text.LastIndexOf("Invoke-Inner", StringComparison.Ordinal);
        window.Focus();
        window.KeyPress(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
        await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(breakpointLine));
        window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == breakpointLine);
        var stop = runspace.CurrentDebuggerStop;
        Assert.NotNull(stop);
        var frame = runspace.SelectedCallStackFrame;

        window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var inspector = window.FindControl<Border>("InspectorPane")!;
        var mainStatusBar = window.FindControl<Border>("MainStatusBar")!;
        var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var scroll = debugger.FindControl<ScrollViewer>("DebuggerDetailsScrollViewer")!;
        await UiTestHost.WaitForAsync(() => Math.Abs(inspector.Bounds.Width - 220) <= 1 &&
            FindStatus() is { IsEffectivelyVisible: true, Bounds.Height: > 0 } && scroll.Viewport.Height > 0);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-operation-status-220-before-eval.png", shell.ContentRoot)));
        var pausedStatus = FindStatus()!;
        var pausedText = pausedStatus.Text;
        var before = (Height: pausedStatus.Bounds.Height, scroll.Extent, scroll.Viewport, scroll.Offset);
        var mainStatusHeight = mainStatusBar.Bounds.Height;

        const string firstOutput = "Compact debugger status regression: preserve every character of the first console output line.";
        const string secondOutput = "Compact debugger status regression: preserve every character of the second console output line.";
        const string command = $"$Host.UI.WriteLine('{firstOutput}')\n$Host.UI.WriteLine('{secondOutput}')";
        const string completedStatus = $"Debugger command completed: {command}";
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var commandBox = workspace.FindControl<TextBox>("CommandBox")!;
        var eval = Assert.Single(workspace.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Eval"));
        commandBox.Text = command;
        var evalPoint = eval.TranslatePoint(new Point(eval.Bounds.Width / 2, eval.Bounds.Height / 2), window)!.Value;
        window.MouseDown(evalPoint, MouseButton.Left);
        window.MouseUp(evalPoint, MouseButton.Left);

        await UiTestHost.WaitForAsync(() => runspace.StatusText == completedStatus &&
            FindStatus() is { IsEffectivelyVisible: true, Bounds.Height: > 0 } status && status.Text != pausedText &&
            runspace.TranscriptBlocks.Any(block => block.CommandText == command && !string.IsNullOrEmpty(block.CompletionPromptText)));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        var completed = FindStatus()!;
        var after = (Height: completed.Bounds.Height, scroll.Extent, scroll.Viewport, scroll.Offset);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-operation-status-220.png", shell.ContentRoot)));

        var transcript = Assert.Single(runspace.TranscriptBlocks, block => block.CommandText == command);
        Assert.Equal(string.Join(Environment.NewLine, firstOutput, secondOutput), transcript.OutputTranscriptText);
        Assert.True(runspace.IsDebuggerStopped);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Same(frame, runspace.SelectedCallStackFrame);
        Assert.Equal(breakpointLine, document.CurrentExecutionLine);

        Assert.True(Math.Abs(after.Height - before.Height) <= 1,
            $"Debugger footer at 220 DIP changed from {before.Height} to {after.Height} DIP after Eval " +
            $"(scroll extent: {before.Extent} -> {after.Extent}).");
        Assert.Equal(mainStatusHeight, mainStatusBar.Bounds.Height);
        Assert.Equal(before.Extent, after.Extent);
        Assert.Equal(before.Viewport, after.Viewport);
        Assert.Equal(before.Offset, after.Offset);
        Assert.Equal("DebuggerOperationStatus", completed.Name);
        AssertStatusContract(completed);
        AssertStatusContract(window.FindControl<TextBlock>("WorkbenchStatusText")!);

        static void AssertStatusContract(TextBlock status)
        {
            Assert.Equal(1, status.MaxLines);
            Assert.Equal(TextTrimming.CharacterEllipsis, status.TextTrimming);
            var tooltip = Assert.IsType<TextBlock>(ToolTip.GetTip(status));
            Assert.Equal(completedStatus, tooltip.Text);
        }

        TextBlock? FindStatus() => debugger.FindControl<TextBlock>("DebuggerOperationStatus") ??
            debugger.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(text => text.Text == runspace.StatusText);
    }
}
