using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerLocalEditingUiTests
{
    [AvaloniaFact]
    public async Task SetsASelectedLocalAndRefreshesWatchWithoutLeavingTheStop()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1150;
        window.Height = 900;
        window.SetInspectorPaneWidth(260);
        var runspace = Assert.Single(vm.Runspaces);
        var token = TestContext.Current.CancellationToken;
        var path = DebuggerLocalEditingIntegrationTests.ScriptPath;
        await vm.OpenDocumentFromPathAsync(path, token);
        Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(path, DebuggerLocalEditingIntegrationTests.StopLine,
            cancellationToken: token));
        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.SelectedCallStackFrame is not null);
        Click(window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
        var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var grid = debugger.FindControl<DataGrid>("DebuggerLocalsList")!;
        var filter = debugger.FindControl<TextBox>("DebuggerLocalFilterBox")!;
        var viewer = debugger.FindControl<Button>("ViewLocalValueButton")!;
        var flyout = Assert.IsType<Flyout>(viewer.Flyout);
        var stop = runspace.CurrentDebuggerStop!;
        var frame = runspace.SelectedCallStackFrame!;
        var caret = vm.SelectedDocument!.CaretOffset;
        var transcript = runspace.ConsoleTranscript;

        await SelectLocalAsync("typedValue");
        Click(viewer);
        await UiTestHost.WaitForAsync(() => flyout.IsOpen);
        Assert.False(EditButton().IsVisible);
        flyout.Hide();

        await SelectLocalAsync("count");
        Click(debugger.FindControl<Button>("AddLocalToWatchButton")!);
        var watch = Assert.Single(runspace.WatchEntries);
        Assert.Equal("7", watch.DisplayValue);

        var dialog = await OpenEditorAsync();
        var input = dialog.FindControl<TextBox>("VariableInput")!;
        Assert.Equal("$count", dialog.FindControl<TextBlock>("VariableName")!.Text);
        Assert.Equal("7", input.SelectedText);
        dialog.KeyTextInput("1 + 2");
        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => dialog.FindControl<TextBlock>("VariableError")!.IsVisible);
        Assert.Equal("7", runspace.SelectedDebuggerLocal?.DisplayValue);
        Assert.Equal("7", watch.DisplayValue);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "debugger-set-local-invalid-literal.png", shell.ContentRoot)));
        dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible);

        dialog = await OpenEditorAsync();
        input = dialog.FindControl<TextBox>("VariableInput")!;
        Assert.Equal("7", input.SelectedText);
        dialog.KeyTextInput("42");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "debugger-set-local-value.png", shell.ContentRoot)));
        Click(dialog.FindControl<Button>("ApplyLocalValueButton")!);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && watch.DisplayValue == "42");
        Assert.Equal(("count", "42"), (runspace.SelectedDebuggerLocal?.Name, runspace.SelectedDebuggerLocal?.DisplayValue));
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Same(frame, runspace.SelectedCallStackFrame);
        Assert.Equal(caret, vm.SelectedDocument.CaretOffset);
        Assert.Equal(transcript, runspace.ConsoleTranscript);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-set-local-watch-refreshed.png", shell.ContentRoot)));

        await vm.StopCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);

        Button EditButton() => Assert.Single(((Control)flyout.Content!).GetVisualDescendants()
            .OfType<Button>(), button => button.Name == "EditDebuggerLocalValueButton");

        async Task<DebuggerLocalValueWindow> OpenEditorAsync()
        {
            Click(viewer);
            await UiTestHost.WaitForAsync(() => flyout.IsOpen && EditButton() is { Bounds.Height: > 0, IsEffectivelyVisible: true });
            Click(EditButton());
            DebuggerLocalValueWindow? editor = null;
            await UiTestHost.WaitForAsync(() =>
                (editor = window.OwnedWindows.OfType<DebuggerLocalValueWindow>().SingleOrDefault())?
                    .FindControl<TextBox>("VariableInput")?.IsFocused == true);
            return editor!;
        }

        async Task SelectLocalAsync(string name)
        {
            filter.Text = name;
            await UiTestHost.WaitForAsync(() => Row() is { Bounds.Height: > 0 });
            Click(Row()!);
            await UiTestHost.WaitForAsync(() => runspace.SelectedDebuggerLocal?.Name == name);

            DataGridRow? Row() => grid.GetVisualDescendants().OfType<DataGridRow>()
                .FirstOrDefault(row => row.DataContext is DebuggerVariableViewModel local && local.Name == name);
        }
    }

    private static void Click(Control control)
    {
        var root = TopLevel.GetTopLevel(control)!;
        var position = control.TranslatePoint(control.Bounds.Center - control.Bounds.Position, root)!.Value;
        root.MouseDown(position, MouseButton.Left);
        root.MouseUp(position, MouseButton.Left);
    }
}
