using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class AutomaticWatchUiTests
{
    [AvaloniaFact]
    public async Task PinnedLiteralArrayElementRefreshesAcrossStepsWithoutManualEvaluation()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
        var window = shell.Window;
        document.Text = """
            #region @1 Calibrate the station
            $readings = @(12, 99)
            $readings[0] = 34
            $null = $readings[0]
            #endregion
            """;
        foreach (var expression in new[] { "$readings[0]", "$readings[-1]", "$readings[(0 + 0)]" })
        {
            runspace.WatchExpressionInput = expression;
            await shell.ViewModel.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        }
        var first = runspace.WatchEntries[0];
        var last = runspace.WatchEntries[1];
        var computed = runspace.WatchEntries[2];
        shell.ViewModel.TogglePinWatchEntryCommand.Execute(first);
        window.Width = 1150;
        window.Height = 820;
        window.SetInspectorPaneWidth(455);
        window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        editor.CaretOffset = document.Text.IndexOf("$readings[0] =", StringComparison.Ordinal);
        Assert.True(editor.TextArea.Focus());
        Press(Key.F9, PhysicalKey.F9);
        await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(3));
        Press(Key.F5, PhysicalKey.F5);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped &&
            first.EvaluationState is DebuggerWatchEvaluationState.Ready or DebuggerWatchEvaluationState.ManualOnly &&
            last.EvaluationState is DebuggerWatchEvaluationState.Ready or DebuggerWatchEvaluationState.ManualOnly &&
            computed.EvaluationState == DebuggerWatchEvaluationState.ManualOnly);
        Assert.Equal((DebuggerWatchEvaluationState.Ready, "12"), (first.EvaluationState, first.DisplayValue));
        Assert.Equal((DebuggerWatchEvaluationState.Ready, "99"), (last.EvaluationState, last.DisplayValue));
        Assert.True(first.IsPinned);

        Assert.True(editor.TextArea.Focus());
        Press(Key.F10, PhysicalKey.F10);
        await UiTestHost.WaitForAsync(() => document.CurrentExecutionLine == 4 &&
            first is { EvaluationState: DebuggerWatchEvaluationState.Ready, DisplayValue: "34" } &&
            last is { EvaluationState: DebuggerWatchEvaluationState.Ready, DisplayValue: "99" } &&
            computed.EvaluationState == DebuggerWatchEvaluationState.ManualOnly);
        Assert.True(first.IsPinned);
        var pinned = UiTestHost.FindRequiredDescendant<ListBox>(window, "PinnedWatchList");
        await UiTestHost.WaitForAsync(() => pinned.IsEffectivelyVisible && pinned.GetVisualDescendants().OfType<TextBlock>()
            .Any(block => block is { IsEffectivelyVisible: true, Text: "34" }));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-pinned-literal-array-watch.png", shell.ContentRoot)));

        Press(Key.F5, PhysicalKey.F5, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !runspace.IsDebuggerStopped);

        void Press(Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physicalKey, null);
            window.KeyRelease(key, modifiers, physicalKey, null);
        }
    }

    [AvaloniaFact]
    public async Task PausedWatchReadsNestedNotesAndDefersGetterUntilRefresh()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
        const string stopLine = "Write-Output $reading.Reactor.Status";
        document.Text = """
            #region @1 Inspect live pipeline data
            $reading = [pscustomobject]@{
                Station = 'North Ridge'
                Reactor = [pscustomobject]@{
                    Status = 'Nominal'
                    Temperature = 68.4
                }
            }
            $reading | Add-Member ScriptProperty LiveProbe {
                $Host.UI.WriteLine('Probe evaluated explicitly')
                72.1
            }

            Write-Output $reading.Reactor.Status
            'Telemetry cycle complete'
            #endregion
            """;

        foreach (var expression in new[] { "$reading.Reactor.Status", "$reading.LiveProbe" })
        {
            runspace.WatchExpressionInput = expression;
            await shell.ViewModel.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        }

        var note = runspace.WatchEntries[0];
        var getter = runspace.WatchEntries[1];
        shell.Window.Height = 900;
        shell.Window.SetInspectorPaneWidth(510);
        shell.Window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.CaretOffset = document.Text.IndexOf(stopLine, StringComparison.Ordinal);
        Assert.True(editor.TextArea.Focus());
        shell.Window.KeyPress(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
        await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(14));
        shell.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() =>
            runspace.IsDebuggerStopped && note is { EvaluationState: DebuggerWatchEvaluationState.Ready, DisplayValue: "Nominal" } &&
            getter.EvaluationState == DebuggerWatchEvaluationState.ManualOnly);

        var debugger = shell.Window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var grid = debugger.FindControl<DataGrid>("WatchList")!;
        await UiTestHost.WaitForAsync(() => grid.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == "Manual only"));
        Assert.DoesNotContain("Probe evaluated explicitly", runspace.ConsoleTranscript, StringComparison.Ordinal);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-passive-watch.png", shell.ContentRoot)));

        await shell.ViewModel.RefreshWatchEntryCommand.ExecuteAsync(getter);
        await UiTestHost.WaitForAsync(() => getter is { EvaluationState: DebuggerWatchEvaluationState.Ready, DisplayValue: "72.1" });
        Assert.DoesNotContain("Probe evaluated explicitly", runspace.ConsoleTranscript, StringComparison.Ordinal);

        Assert.True(editor.TextArea.Focus());
        shell.Window.KeyPress(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
        await UiTestHost.WaitForAsync(() => document.CurrentExecutionLine == 15 &&
            getter.EvaluationState == DebuggerWatchEvaluationState.ManualOnly);
        shell.Window.KeyPress(Key.F5, RawInputModifiers.Shift, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !runspace.IsDebuggerStopped);
    }
}
