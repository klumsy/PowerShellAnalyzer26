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

public sealed class DebuggerCopyCallStackUiTests
{
    [AvaloniaFact]
    public async Task CopyUsesTheWholeCurrentStoppedStackWithoutNavigating()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var first = Assert.Single(vm.Runspaces);
        var path = TestPaths.GetFixturePath("DebuggerFrameNavigation",
            "stopped-with-a-long-script-name-and-long-function-names.ps1");
        var ct = TestContext.Current.CancellationToken;
        window.Width = 1080;
        window.Height = 820;
        window.SetInspectorPaneWidth(220);
        await vm.OpenDocumentFromPathAsync(path, ct);
        var document = vm.SelectedDocument!;

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = Assert.IsType<RunspaceTabViewModel>(vm.SelectedRunspace);
        Assert.NotSame(first, second);
        await StopAtAsync(first, 3);
        Click(window, window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
        var view = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var stack = view.FindControl<ListBox>("CallStackList")!;
        var button = view.FindControl<Button>("CallStackActionsButton")!;
        var flyout = Assert.IsType<MenuFlyout>(button.Flyout);
        var copy = Assert.Single(flyout.Items.OfType<MenuItem>(), item => Equals(item.Header, "Copy Call Stack"));
        var copyFrame = Assert.Single(flyout.Items.OfType<MenuItem>(), item => Equals(item.Header, "Copy Frame Details"));

        var active = first.CallStackFrames[0];
        var caller = first.CallStackFrames[1];
        await UiTestHost.WaitForAsync(() => Row(active) is { Bounds.Height: > 0 } && Row(caller) is { Bounds.Height: > 0 });
        Assert.True(Assert.Single(Row(active)!.GetVisualDescendants().OfType<TextBlock>().First().TextLayout.TextLines).HasCollapsed);
        Click(window, Row(caller)!);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(first.SelectedCallStackFrame, caller) && document.CaretLine == 9);

        var originalStop = first.CurrentDebuggerStop;
        var originalCaret = document.CaretOffset;
        var originalLocation = first.DebugLocation;
        var originalTranscriptCount = first.TranscriptBlocks.Count;
        var clipboard = window.Clipboard!;
        await clipboard.SetTextAsync("clipboard before copy");
        Assert.True(stack.IsKeyboardFocusWithin);
        var focused = window.FocusManager!.GetFocusedElement();
        window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
        var selectedDetails = Assert.IsType<string>(await clipboard.TryGetTextAsync());
        Assert.Equal(string.Join(Environment.NewLine, $"Frame: #{caller.Index}", $"Function: {caller.FunctionName}",
            $"Source: {path}", "Line: 9", $"Column: {caller.Source?.Column}"), selectedDetails);
        Assert.Same(focused, window.FocusManager.GetFocusedElement());

        await clipboard.SetTextAsync("before menu copy");
        var framePopup = await OpenMenuAsync();
        Assert.True(copyFrame.IsEffectivelyEnabled);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-copy-frame-details.png", shell.ContentRoot)));
        if (!ReferenceEquals(framePopup, window))
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(framePopup, "debugger-copy-frame-menu.png", shell.ContentRoot)));
        }
        Click(framePopup, copyFrame);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen);
        Assert.Equal(selectedDetails, await clipboard.TryGetTextAsync());

        var popup = await OpenMenuAsync();
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-copy-call-stack-inspector.png", shell.ContentRoot)));
        if (!ReferenceEquals(popup, window))
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(popup, "debugger-copy-call-stack-menu.png", shell.ContentRoot)));
        }

        Click(popup, copy);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen);
        var firstCopy = Assert.IsType<string>(await clipboard.TryGetTextAsync());
        var lines = firstCopy.Split(Environment.NewLine);
        Assert.Equal(first.CallStackFrames.Count, lines.Length);
        Assert.StartsWith($"#0 Invoke-LongNamedLeafForTheNarrowDebuggerInspector at {path}:3:", lines[0], StringComparison.Ordinal);
        Assert.StartsWith($"#1 Invoke-LongNamedCallerForTheNarrowDebuggerInspector at {path}:9:", lines[1], StringComparison.Ordinal);
        Assert.All(first.CallStackFrames, frame => Assert.StartsWith($"#{frame.Index} {frame.FunctionName} at ", lines[frame.Index], StringComparison.Ordinal));
        Assert.Same(originalStop, first.CurrentDebuggerStop);
        Assert.Same(caller, first.SelectedCallStackFrame);
        Assert.Same(document, vm.SelectedDocument);
        Assert.Equal(originalCaret, document.CaretOffset);
        Assert.Equal(3, document.CurrentExecutionLine);
        Assert.Equal(originalLocation, first.DebugLocation);
        Assert.Equal(originalTranscriptCount, first.TranscriptBlocks.Count);

        var staleFrameMenu = await OpenMenuAsync();
        first.SelectedCallStackFrame = active;
        Click(staleFrameMenu, copyFrame);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen);
        Assert.Equal(firstCopy, await clipboard.TryGetTextAsync());

        await StopAtAsync(second, 2);
        vm.SelectedRunspace = first;
        await OpenMenuAsync();
        vm.SelectedRunspace = second;
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && button.IsEffectivelyVisible);
        Assert.Equal(firstCopy, await clipboard.TryGetTextAsync());

        Click(await OpenMenuAsync(), copy);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen);
        var secondCopy = Assert.IsType<string>(await clipboard.TryGetTextAsync());
        Assert.StartsWith($"#0 Invoke-LongNamedLeafForTheNarrowDebuggerInspector at {path}:2:", secondCopy, StringComparison.Ordinal);

        await OpenMenuAsync();
        await vm.StepOverCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && second.IsDebuggerStopped && document.CurrentExecutionLine == 3);
        Assert.Equal(secondCopy, await clipboard.TryGetTextAsync());
        Click(await OpenMenuAsync(), copy);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen);
        var steppedCopy = Assert.IsType<string>(await clipboard.TryGetTextAsync());
        Assert.StartsWith($"#0 Invoke-LongNamedLeafForTheNarrowDebuggerInspector at {path}:3:", steppedCopy, StringComparison.Ordinal);

        await OpenMenuAsync();
        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && !second.IsBusy && !button.IsEffectivelyVisible);
        Assert.Equal(steppedCopy, await clipboard.TryGetTextAsync());
        vm.SelectedRunspace = first;
        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !first.IsBusy && document.CurrentExecutionLine is null);

        ListBoxItem? Row(DebuggerCallStackFrameViewModel frame) => stack.GetVisualDescendants().OfType<ListBoxItem>()
            .SingleOrDefault(item => ReferenceEquals(item.DataContext, frame));

        async Task StopAtAsync(RunspaceTabViewModel runspace, int line)
        {
            vm.SelectedRunspace = runspace;
            vm.SelectedDocument = document;
            Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(path, line, cancellationToken: ct));
            await vm.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == line);
        }

        async Task<TopLevel> OpenMenuAsync()
        {
            await UiTestHost.WaitForAsync(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width > 0);
            Assert.True(button.Focus());
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await UiTestHost.WaitForAsync(() => flyout.IsOpen && copy.Bounds.Width > 0 && TopLevel.GetTopLevel(copy) is not null);
            return TopLevel.GetTopLevel(copy)!;
        }
    }

    private static void Click(TopLevel topLevel, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), topLevel)!.Value;
        topLevel.MouseDown(point, MouseButton.Left);
        topLevel.MouseUp(point, MouseButton.Left);
    }
}
