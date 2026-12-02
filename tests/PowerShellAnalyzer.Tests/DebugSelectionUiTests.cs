using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaloniaEdit;

namespace PowerShellAnalyzer.Tests;

public sealed class DebugSelectionUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StepsOnlyTheSelectionWithOriginalSourceAndBreakpointsAndRestartsIt(bool untitled)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-debug-selection-");
        var filePath = Path.Combine(directory.FullName, "Selection.ps1");
        const string savedText = "'unchanged on disk'";
        var draft = string.Join("\r\n", "# Deliberate non-selected code", "throw 'outside selection: before'", "#region @3 Focused trace",
            "    $reading = 40", "    $reading += 2", "    $reading", "    $PSCommandPath", "#endregion", "throw 'outside selection: after'");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(directory.FullName);
            var vm = shell.ViewModel;
            var window = shell.Window;
            window.Width = 1040;
            window.Height = 680;
            if (!untitled)
            {
                await File.WriteAllTextAsync(filePath, savedText, token);
                await vm.OpenDocumentFromPathAsync(filePath, token);
            }
            var document = vm.SelectedDocument!;
            document.Text = draft;
            var session = vm.SelectedRunspace!;
            session.CommandText = "'unsubmitted console draft'";
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
            var breakpointLine = 6;
            document.CaretLine = breakpointLine;
            await vm.ToggleBreakpointCommand.ExecuteAsync(null);
            var start = draft.IndexOf("#region", StringComparison.Ordinal);
            var end = draft.IndexOf("#endregion", StringComparison.Ordinal) + "#endregion".Length;
            window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.Select(start, end - start);
            Assert.True(editor.TextArea.Focus());
            if (untitled)
                window.FindControl<MenuItem>("DebugSelectionMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            else
                Press(window, Key.F11, PhysicalKey.F11, RawInputModifiers.Control);

            await UiTestHost.WaitForAsync(() => session.IsDebuggerStopped && document.CurrentExecutionLine == 4);
            var sourcePath = untitled ? Assert.IsType<string>(document.WorkingCopyPath) : filePath;
            var entry = session.CurrentDebuggerStop!;
            Assert.Equal((sourcePath, 4, 5), (entry.ScriptPath, entry.Line, entry.Column));
            Assert.Contains(entry.CallStack, frame => frame.ScriptPath == sourcePath && frame.DataTips?.SourceText == draft);
            Assert.Equal(draft[start..end], session.LastExecutionScriptText);
            Assert.Equal("'unsubmitted console draft'", session.CommandText);

            Press(window, Key.F10, PhysicalKey.F10);
            await UiTestHost.WaitForAsync(() => session.IsDebuggerStopped && document.CurrentExecutionLine == 5);
            Assert.Contains(session.DebuggerLocals, row => row.Name == "reading" && row.DisplayValue == "40");
            if (!untitled)
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debug-selection-1040.png", shell.ContentRoot)));

            Press(window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => session.IsDebuggerStopped && document.CurrentExecutionLine == breakpointLine);
            Assert.Contains(session.CurrentDebuggerStop!.Breakpoints, item => item.Line == breakpointLine);
            var nativeStop = session.CurrentDebuggerStop.StopId;
            Assert.True(vm.RestartDebugCommand.CanExecute(null));
            await vm.RestartDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => session.CurrentDebuggerStop?.StopId > nativeStop && document.CurrentExecutionLine == 4);
            var restarted = session.CurrentDebuggerStop!.StopId;
            await vm.StartOrContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !session.IsBusy || session.CurrentDebuggerStop?.StopId > restarted);
            Assert.True(session.IsDebuggerStopped && document.CurrentExecutionLine == breakpointLine,
                $"Expected the restarted breakpoint. {session.StatusText} {session.ConsoleTranscript}");
            await vm.StartOrContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !session.IsBusy);
            Assert.Contains(42, session.ResultRows);
            Assert.Contains(sourcePath, session.ResultRows);
            Assert.DoesNotContain("outside selection", session.ConsoleTranscript, StringComparison.Ordinal);
            Assert.Equal(draft, document.Text);
            if (!untitled) Assert.Equal(savedText, await File.ReadAllTextAsync(filePath, token));
            else Assert.False(File.Exists(sourcePath));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task InvalidSelectionDoesNotSubmitAnyPartOfTheScript()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var document = vm.SelectedDocument!;
        document.Text = "Write-Output 42";
        var session = vm.SelectedRunspace!;
        var before = session.LatestExecutionRequestId;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
        editor.Select(document.Text.IndexOf("42", StringComparison.Ordinal), 2);
        Assert.True(editor.TextArea.Focus());
        Press(shell.Window, Key.F11, PhysicalKey.F11, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => vm.StatusText.StartsWith("Debug Selection requires", StringComparison.Ordinal));
        Assert.Equal(before, session.LatestExecutionRequestId);
        Assert.False(session.IsBusy);
        Assert.Null(session.CurrentDebuggerStop);
    }

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
