using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ScriptLocalEditingUiTests
{
    [AvaloniaFact]
    public async Task EditsASavedScriptLocalInPlaceAndDiscardsTheDialogOnRunspaceSwitch()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var token = TestContext.Current.CancellationToken;
        window.SetInspectorPaneWidth(300);
        var runspace = vm.SelectedRunspace!;
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var peer = vm.SelectedRunspace!;
        vm.SelectedRunspace = runspace;
        var script = ScriptLocalEditingIntegrationTests.ScriptPath;
        await vm.OpenDocumentFromPathAsync(script, token);
        Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(script, ScriptLocalEditingIntegrationTests.StopLine,
            cancellationToken: token));
        window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        window.KeyRelease(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.SelectedCallStackFrame is { Index: 0 });
        var stop = runspace.CurrentDebuggerStop;
        var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var grid = debugger.FindControl<DataGrid>("DebuggerLocalsList")!;
        var filter = debugger.FindControl<TextBox>("DebuggerLocalFilterBox")!;
        var viewer = debugger.FindControl<Button>("ViewLocalValueButton")!;
        var flyout = Assert.IsType<Flyout>(viewer.Flyout);
        runspace.WatchExpressionInput = "$rate";
        await vm.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        var watch = Assert.Single(runspace.WatchEntries);
        await UiTestHost.WaitForAsync(() => watch.DisplayValue == "7");

        var retired = await OpenEditorAsync("rate");
        Assert.Equal("7", retired.FindControl<TextBox>("VariableInput")!.SelectedText);
        retired.KeyTextInput("999");
        vm.SelectedRunspace = peer;
        await UiTestHost.WaitForAsync(() => !retired.IsVisible);
        Assert.Equal("7", watch.DisplayValue);
        Assert.False(peer.IsDebuggerStopped);
        Assert.Same(stop, runspace.CurrentDebuggerStop);

        vm.SelectedRunspace = runspace;
        var timestamp = await OpenEditorAsync("stamp");
        Assert.Contains("debugger-edit-script-locals.ps1:8", timestamp.FindControl<TextBlock>("VariableContext")!.Text);
        Assert.Contains("ISO 8601", timestamp.FindControl<TextBlock>("VariableFormat")!.Text);
        Assert.Contains("-08:00", timestamp.FindControl<TextBox>("VariableInput")!.SelectedText);
        timestamp.KeyTextInput("2026-12-02T20:30:00.0000000+00:00");
        await UiTestHost.CaptureAsync(timestamp, "debugger-edit-script-timestamp.png", shell.ContentRoot);
        Click(timestamp.FindControl<Button>("ApplyLocalValueButton")!);
        await UiTestHost.WaitForAsync(() => !timestamp.IsVisible &&
            runspace.SelectedDebuggerLocal?.DisplayValue.EndsWith("+00:00", StringComparison.Ordinal) == true);
        Assert.Same(stop, runspace.CurrentDebuggerStop);

        var scalar = await OpenEditorAsync("rate");
        scalar.KeyTextInput("42");
        Click(scalar.FindControl<Button>("ApplyLocalValueButton")!);
        await UiTestHost.WaitForAsync(() => !scalar.IsVisible && watch.DisplayValue == "42");
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        await vm.StartOrContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Contains(42));

        async Task<DebuggerLocalValueWindow> OpenEditorAsync(string variable)
        {
            filter.Text = variable;
            DataGridRow? row = null;
            await UiTestHost.WaitForAsync(() =>
                (row = grid.GetVisualDescendants().OfType<DataGridRow>().FirstOrDefault(candidate =>
                    candidate.IsEffectivelyVisible && candidate.DataContext is DebuggerVariableViewModel local && local.Name == variable))
                    is { Bounds.Height: > 0 });
            Click(row!);
            Click(viewer);
            var edit = Assert.Single(((Control)flyout.Content!).GetVisualDescendants().OfType<Button>(),
                button => button.Name == "EditDebuggerLocalValueButton");
            await UiTestHost.WaitForAsync(() => flyout.IsOpen && edit.IsEffectivelyVisible && edit.Bounds.Height > 0);
            Click(edit);
            DebuggerLocalValueWindow? dialog = null;
            await UiTestHost.WaitForAsync(() =>
                (dialog = window.OwnedWindows.OfType<DebuggerLocalValueWindow>().SingleOrDefault())?
                    .FindControl<TextBox>("VariableInput") is { IsFocused: true });
            return dialog!;
        }
    }

    private static void Click(Control control)
    {
        var root = TopLevel.GetTopLevel(control)!;
        var position = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseDown(position, MouseButton.Left);
        root.MouseUp(position, MouseButton.Left);
    }
}
