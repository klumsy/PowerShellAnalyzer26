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
