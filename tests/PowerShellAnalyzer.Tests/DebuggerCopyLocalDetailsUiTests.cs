using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerCopyLocalDetailsUiTests
{
    [AvaloniaFact]
    public async Task LocalsCopyUsesCapturedValueAndFrameWithoutEvaluatingOrStealingTextCopy()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1100;
        window.Height = 850;
        window.SetInspectorPaneWidth(310);
        var runspace = Assert.Single(vm.Runspaces);
        var token = TestContext.Current.CancellationToken;
        var path = DebuggerLocalChangesTests.ScriptPath;
        await vm.OpenDocumentFromPathAsync(path, token);
        Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(path, DebuggerLocalChangesTests.BeforeSample,
            cancellationToken: token));
        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && Local("aReading") is not null);
        Click(window, window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
        var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var grid = debugger.FindControl<DataGrid>("DebuggerLocalsList")!;
        var filter = debugger.FindControl<TextBox>("DebuggerLocalFilterBox")!;
        var clipboard = window.Clipboard!;
        var stop = runspace.CurrentDebuggerStop!;
        var frame = runspace.SelectedCallStackFrame!;
        var transcriptCount = runspace.TranscriptBlocks.Count;
        var location = runspace.DebugLocation;

        var reading = await SelectLocalAsync("aReading");
        var caret = vm.SelectedDocument!.CaretOffset;
        var focused = window.FocusManager!.GetFocusedElement();
        window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
        var details = Assert.IsType<string>(await clipboard.TryGetTextAsync());
        Assert.Equal(string.Join(Environment.NewLine, "Name: aReading", $"Type: {reading.TypeName}",
            $"Value: {reading.DisplayValue}", "", $"Frame: #{frame.Index}", $"Function: {frame.FunctionName}",
            $"Source: {path}", $"Line: {stop.Line}", $"Column: {stop.Column}"), details);
        await clipboard.SetTextAsync("before Insert alias");
        window.KeyPress(Key.Insert, RawInputModifiers.Control, PhysicalKey.Insert, null);
        Assert.Equal(details, await clipboard.TryGetTextAsync());
        Assert.Same(focused, window.FocusManager.GetFocusedElement());
        Assert.Same(reading, runspace.SelectedDebuggerLocal);
        Assert.Equal(caret, vm.SelectedDocument.CaretOffset);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-copy-local-details.png", shell.ContentRoot)));

        var trapped = await SelectLocalAsync("cSensor");
        var trap = Assert.IsType<DebuggerDataTipTrap>(trapped.RawValue);
        window.KeyPress(Key.C, RawInputModifiers.Meta, PhysicalKey.C, null);
        var trappedDetails = Assert.IsType<string>(await clipboard.TryGetTextAsync());
        Assert.StartsWith($"Name: cSensor{Environment.NewLine}Type: {trapped.TypeName}{Environment.NewLine}Value: {trapped.DisplayValue}",
            trappedDetails, StringComparison.Ordinal);
        Assert.Equal(0, trap.Calls);

        Assert.True(filter.Focus());
        filter.Text = "aReading";
        filter.SelectAll();
        var gesture = Assert.Single(window.GetPlatformSettings()!.HotkeyConfiguration.Copy, gesture => gesture.Key == Key.C);
        var modifier = gesture.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
        window.KeyPress(Key.C, modifier, PhysicalKey.C, null);
        Assert.Equal("aReading", await clipboard.TryGetTextAsync());
        Assert.True(filter.IsFocused);
        Assert.Null(runspace.SelectedDebuggerLocal);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Same(frame, runspace.SelectedCallStackFrame);
        Assert.Equal(transcriptCount, runspace.TranscriptBlocks.Count);
        Assert.Equal(location, runspace.DebugLocation);
        Assert.Equal(0, trap.Calls);

        await vm.StopCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);

        DebuggerVariableViewModel? Local(string name) => runspace.DebuggerLocals.SingleOrDefault(row => row.Name == name);

        async Task<DebuggerVariableViewModel> SelectLocalAsync(string name)
        {
            var local = Assert.IsType<DebuggerVariableViewModel>(Local(name));
            await UiTestHost.WaitForAsync(() => Row() is { Bounds.Height: > 0 });
            Click(window, Row()!);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedDebuggerLocal, local) && grid.IsKeyboardFocusWithin);
            return local;

            DataGridRow? Row() => grid.GetVisualDescendants().OfType<DataGridRow>()
                .FirstOrDefault(row => ReferenceEquals(row.DataContext, local));
        }
    }

    private static void Click(Window topLevel, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), topLevel)!.Value;
        topLevel.MouseDown(point, MouseButton.Left);
        topLevel.MouseUp(point, MouseButton.Left);
    }
}
