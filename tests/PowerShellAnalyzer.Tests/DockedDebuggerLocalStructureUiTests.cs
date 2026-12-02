using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class DockedDebuggerLocalStructureUiTests
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CapturedLocalsFollowTheSelectedFrameAndCanSeedAnExactWatch(bool pin)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1100;
        window.Height = 820;
        window.SetInspectorPaneWidth(220);
        var runspace = vm.SelectedRunspace!;
        var path = Path.Combine(TestPaths.FindRepoRoot(), "scripts", "92b-Debugger-Structured-Locals-Demo.ps1");
        var token = TestContext.Current.CancellationToken;
        await vm.OpenDocumentFromPathAsync(path, token);
        var lines = await File.ReadAllLinesAsync(path, token);
        var stopLine = Array.FindIndex(lines, line => line.Contains("# Set breakpoint here", StringComparison.Ordinal)) + 1;
        Assert.True(stopLine > 0);
        Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(path, stopLine, cancellationToken: token));
        await vm.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.CurrentDebuggerStop?.Line == stopLine && runspace.SelectedCallStackFrame is not null);
        var stop = runspace.CurrentDebuggerStop!;
        var leaf = runspace.SelectedCallStackFrame!;
        var caller = Assert.Single(runspace.VisibleCallStackFrames, frame => frame.FunctionName == "Invoke-RelaySurvey");
        Click(window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!);
        var debugger = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var filter = debugger.FindControl<TextBox>("DebuggerLocalFilterBox")!;
        var grid = debugger.FindControl<DataGrid>("DebuggerLocalsList")!;
        var stack = debugger.FindControl<ListBox>("CallStackList")!;
        var viewer = debugger.FindControl<Button>("ViewLocalValueButton")!;
        var flyout = Assert.IsType<Flyout>(viewer.Flyout);
        var content = Assert.IsType<StackPanel>(flyout.Content);
        var tree = content.GetVisualDescendants().OfType<TreeView>().Single();
        var transfer = UiTestHost.FindRequiredDescendant<Button>(content, pin ? "PinLocalMemberWatch" : "AddLocalMemberWatch");
        runspace.WatchExpressionInput = "$unfinishedDraft";
        var transcript = runspace.ConsoleTranscript;

        var local = await OpenLocalAsync(keyboard: true);
        Assert.Same(local, content.DataContext);
        Assert.IsAssignableFrom<System.Management.Automation.PSObject>(local.RawValue);
        Assert.Equal("North relay", Member(local.Structure!.Members, "Station").Value);
        var probe = Member(local.Structure.Members, "Probe");
        await SelectAsync(probe);
        Assert.Equal("Not read", probe.Value);
        Assert.False(transfer.IsEnabled);
        var status = await SelectStatusAsync(local);
        Assert.False(vm.CanWatchCapturedLocalMember(runspace, local, status with { }));
        var popup = TopLevel.GetTopLevel(tree)!;
        popup.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
        Assert.Equal("Checking", await window.Clipboard!.TryGetTextAsync());
        Assert.Same(stop, runspace.CurrentDebuggerStop);

        var presenter = Assert.IsType<FlyoutPresenter>(tree.FindAncestorOfType<FlyoutPresenter>());
        var origin = window.PointToClient(presenter.PointToScreen(default));
        Assert.True(new Rect(window.ClientSize).Inflate(1).Contains(new Rect(origin, presenter.Bounds.Size)));
        if (pin)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-structured-locals-1100.png", shell.ContentRoot)));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(popup, "debugger-structured-local-popup.png", shell.ContentRoot)));
        }

        // Change the selected frame before the popup receives light-dismiss input.
        runspace.SelectedCallStackFrame = caller;
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && ReferenceEquals(runspace.SelectedCallStackFrame, caller));
        Assert.Null(content.DataContext);
        transfer.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Empty(runspace.WatchEntries);
        var callerLocal = await OpenLocalAsync(keyboard: false);
        Assert.Equal("Survey controller", Member(callerLocal.Structure!.Members, "['Station']").Value);
        Assert.DoesNotContain(callerLocal.Structure.Members, member => member.Name == "Probe");
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Equal(stopLine, vm.SelectedDocument!.CurrentExecutionLine);
        TopLevel.GetTopLevel(tree)!.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen);

        Click(stack.GetVisualDescendants().OfType<ListBoxItem>().Single(row => ReferenceEquals(row.DataContext, leaf)));
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedCallStackFrame, leaf));
        local = await OpenLocalAsync(keyboard: true);
        await SelectStatusAsync(local);
        Click(transfer);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && runspace.WatchEntries.Count == 1);
        var watch = Assert.Single(runspace.WatchEntries);
        Assert.Equal(("$snapshot.Samples[1]['O''Brien status']", "Checking", pin), (watch.Expression, watch.DisplayValue, watch.IsPinned));
        Assert.Equal(pin ? 1 : 0, runspace.PinnedWatchEntries.Count);
        Assert.Equal("$unfinishedDraft", runspace.WatchExpressionInput);
        Assert.Equal(transcript, runspace.ConsoleTranscript);
        Assert.Same(stop, runspace.CurrentDebuggerStop);

        window.KeyPress(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && !ReferenceEquals(runspace.CurrentDebuggerStop, stop) &&
            watch.DisplayValue == "Stable");
        Assert.Equal("Checking", status.Value);
        if (pin)
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-structured-local-pin.png", shell.ContentRoot)));
        window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ConsoleTranscript.Contains("Getter calls: 0", StringComparison.Ordinal));
        if (pin) Assert.Equal("Stable", watch.DisplayValue);

        async Task<DebuggerVariableViewModel> OpenLocalAsync(bool keyboard)
        {
            filter.Text = "snapshot";
            var item = Assert.Single(runspace.DebuggerLocalRows, row => row.Name == "snapshot");
            DataGridRow? row = null;
            await UiTestHost.WaitForAsync(() => (row = grid.GetVisualDescendants().OfType<DataGridRow>()
                .FirstOrDefault(container => ReferenceEquals(container.DataContext, item))) is { Bounds.Height: > 0 });
            Click(row!);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedDebuggerLocal, item));
            if (keyboard) window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            else Click(viewer);
            await UiTestHost.WaitForAsync(() => flyout.IsOpen && tree.IsKeyboardFocusWithin);
            return item;
        }

        async Task<DebugCapturedLocalMember> SelectStatusAsync(DebuggerVariableViewModel item)
        {
            var samples = Member(item.Structure!.Members, "Samples");
            await ExpandAsync(samples);
            var map = Member(samples.Children, "[1]");
            await ExpandAsync(map);
            var selected = Member(map.Children, "['O''Brien status']");
            await SelectAsync(selected);
            await UiTestHost.WaitForAsync(() => transfer.IsEffectivelyEnabled);
            return selected;
        }

        async Task ExpandAsync(DebugCapturedLocalMember member)
        {
            await SelectAsync(member);
            var row = await FindRowAsync(member);
            if (row.IsExpanded) return;
            TopLevel.GetTopLevel(row)!.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            await UiTestHost.WaitForAsync(() => row.IsExpanded);
        }

        async Task SelectAsync(DebugCapturedLocalMember member)
        {
            Click(await FindRowAsync(member));
            await UiTestHost.WaitForAsync(() => ReferenceEquals(tree.SelectedItem, member));
        }

        async Task<TreeViewItem> FindRowAsync(DebugCapturedLocalMember member)
        {
            TreeViewItem? row = null;
            await UiTestHost.WaitForAsync(() => (row = tree.GetVisualDescendants().OfType<TreeViewItem>()
                .FirstOrDefault(item => ReferenceEquals(item.DataContext, member))) is { Bounds.Height: > 0 });
            return row!;
        }
    }

    private static DebugCapturedLocalMember Member(IEnumerable<DebugCapturedLocalMember> members, string name) =>
        Assert.Single(members, member => member.Name == name);

    private static void Click(Control control)
    {
        var root = TopLevel.GetTopLevel(control)!;
        var position = control.TranslatePoint(new Point(control.Bounds.Width / 2, Math.Min(10, control.Bounds.Height / 2)), root)!.Value;
        root.MouseDown(position, MouseButton.Left);
        root.MouseUp(position, MouseButton.Left);
    }
}
