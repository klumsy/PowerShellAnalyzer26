using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerWatchInterruptionUiTests
{
    [AvaloniaFact]
    public async Task CancelEvalStopsTheRealRefreshBatchWithoutResumingTheScript()
    {
        var directory = Directory.CreateTempSubdirectory("psa-workbench-watch-");
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var window = shell.Window;
            window.Height = 850;
            window.SetInspectorPaneWidth(220);
            var runspace = Assert.Single(vm.Runspaces);
            var document = Assert.Single(vm.Documents);
            document.Text = "$reading = 12\n$null = $reading\n'after watch cancellation'\n";
            window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var view = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
            var first = Path.Combine(directory.FullName, "started");
            var second = Path.Combine(directory.FullName, "next-watch");
            foreach (var expression in new[] { Watch(first, "Microsoft.PowerShell.Utility\\Start-Sleep -Seconds 15;"), Watch(second, "") })
            {
                runspace.WatchExpressionInput = expression;
                await vm.EvaluateWatchExpressionCommand.ExecuteAsync(null);
            }

            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
            editor.CaretOffset = document.Text.IndexOf("$null", StringComparison.Ordinal);
            Assert.True(editor.TextArea.Focus());
            Press(Key.F9, PhysicalKey.F9);
            await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(2));
            Press(Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => runspace.CurrentDebuggerStop is { StopId: > 0 } &&
                runspace.WatchEntries.All(entry => entry.EvaluationState == DebuggerWatchEvaluationState.ManualOnly));
            var stop = runspace.CurrentDebuggerStop!;
            var commandDraft = "'not submitted'";
            runspace.CommandText = commandDraft;
            var batch = vm.RefreshDebuggerStateCommand.ExecuteAsync(null);
            var cancel = view.FindControl<Button>("CancelWatchEvaluationButton")!;
            await UiTestHost.WaitForAsync(() => File.Exists(first) && cancel.IsEffectivelyVisible && cancel.IsEffectivelyEnabled);
            cancel.BringIntoView();
            await UiTestHost.WaitForAsync(() => cancel.TranslatePoint(new Point(cancel.Bounds.Width / 2, cancel.Bounds.Height / 2), window)
                is { Y: > 0 } center && center.Y < window.ClientSize.Height);
            Press(Key.F10, PhysicalKey.F10);
            Assert.Same(stop, runspace.CurrentDebuggerStop);
            Assert.False(vm.StepOverCommand.CanExecute(null));
            Assert.False(vm.StopCommand.CanExecute(null));
            Assert.False(vm.RunCommandCommand.CanExecute(null));
            var request = runspace.PausedWatchEvaluation!;
            Assert.False(await runspace.Session.TryInterruptPausedWatchAsync(stop.StopId + 1, request.Id));
            Assert.False(await runspace.Session.TryResumeDebuggerAsync(DebugResumeActionKind.StepOver, stop.StopId));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workbench-watch-cancel-eval-220.png", shell.ContentRoot)));
            var point = cancel.TranslatePoint(new Point(cancel.Bounds.Width / 2, cancel.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            await batch.WaitAsync(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
            Assert.False(File.Exists(second));
            Assert.False(runspace.IsPausedWatchActive);
            Assert.Same(stop, runspace.CurrentDebuggerStop);
            Assert.Equal(DebuggerWatchEvaluationState.Canceled, runspace.WatchEntries[0].EvaluationState);
            Assert.Equal("<evaluation canceled>", runspace.WatchEntries[0].DisplayValue);
            Assert.Equal(DebuggerWatchEvaluationState.ManualOnly, runspace.WatchEntries[1].EvaluationState);
            Assert.Equal(commandDraft, runspace.CommandText);
            Assert.True(vm.ContinueDebugCommand.CanExecute(null));
            await vm.ContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
            Assert.Contains("after watch cancellation", runspace.ResultRows);

            void Press(Key key, PhysicalKey physical)
            {
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
            }

            static string Watch(string path, string work) =>
                $"$([System.IO.File]::WriteAllText('{path.Replace("'", "''", StringComparison.Ordinal)}', 'ran'); {work} 42)";
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
