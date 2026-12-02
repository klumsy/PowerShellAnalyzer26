using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed partial class LocalRunspacesUiTests
{
    [AvaloniaFact]
    public async Task ProcessRunspaceAttachPickerSelectsASeparatePowerShellProcessAndDetaches()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(24));
        var token = deadline.Token;
        await using var target = new ProcessAttachFixture();
        await target.WaitForReadyAsync(token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1120;
        shell.Window.Height = 830;
        shell.Window.SetInspectorPaneWidth(340);
        var controller = shell.ViewModel.SelectedRunspace!;
        controller.CommandText = "'unchanged local draft'";
        var picker = Open(shell.Window);
        var model = Assert.IsType<LocalRunspacesViewModel>(picker.DataContext);
        var processes = picker.FindControl<ComboBox>("PowerShellHostPicker")!;
        try
        {
            await UiTestHost.WaitForAsync(() => processes.IsEffectivelyEnabled && model.Hosts.Any(item => item.Process?.ProcessId == target.ProcessId));
        }
        catch (TimeoutException error)
        {
            throw new InvalidOperationException($"Process picker: {model.Status}; enabled={processes.IsEffectivelyEnabled}; model enabled={model.CanSelectHost}; " +
                $"expected PID {target.ProcessId}; listed: {string.Join(", ", model.Hosts.Select(item => item.Label))}", error);
        }
        var host = Assert.Single(model.Hosts, row => row.Process?.ProcessId == target.ProcessId);
        processes.SelectedItem = host;
        var attach = picker.FindControl<Button>("AttachLocalRunspaceButton")!;
        var grid = picker.FindControl<DataGrid>("LocalRunspacesGrid")!;
        await UiTestHost.WaitForAsync(() => model.CanSelectHost && model.Rows.Any(row => row.Owner == $"PID {target.ProcessId}"));
        var selected = Assert.Single(model.Rows);
        Assert.False(selected.HasOwner);
        grid.SelectedItem = selected;
        await UiTestHost.WaitForAsync(() => attach.IsEffectivelyEnabled && attach.Bounds.Width > 0);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(picker, "local-process-attach-picker.png", shell.ContentRoot)));
        try
        {
            var point = attach.TranslatePoint(attach.Bounds.Center - attach.Bounds.Position, picker)!.Value;
            picker.MouseDown(point, MouseButton.Left);
            if (picker.IsVisible) picker.MouseUp(point, MouseButton.Left);
            await UiTestHost.WaitForAsync(() => !picker.IsVisible && controller.CurrentDebuggerStop is { IsAttachedRunspace: true });
            var stopped = controller.CurrentDebuggerStop!;
            Assert.Equal(target.ScriptPath, stopped.ScriptPath);
            Assert.Contains(controller.CallStackFrames, frame => frame.FrameInfo.FunctionName == "Invoke-ProcessAttachFixture");
            Assert.Contains(controller.DebuggerLocals, local => local.Name == "probeValue");
            Assert.Equal("'unchanged local draft'", controller.CommandText);
            var debugger = shell.Window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
            Assert.True(debugger.IsEffectivelyVisible);
            var stack = debugger.FindControl<ListBox>("CallStackList")!;
            var filter = debugger.FindControl<TextBox>("DebuggerLocalFilterBox")!;
            var locals = debugger.FindControl<DataGrid>("DebuggerLocalsList")!;
            var viewer = debugger.FindControl<Button>("ViewLocalValueButton")!;
            var flyout = Assert.IsType<Flyout>(viewer.Flyout);
            var body = Assert.IsType<StackPanel>(flyout.Content);
            var tree = body.GetVisualDescendants().OfType<TreeView>().Single();
            var watch = UiTestHost.FindRequiredDescendant<Button>(body, "AddLocalMemberWatch");
            var caller = Assert.Single(controller.VisibleCallStackFrames, frame => frame.FunctionName == "Invoke-AttachCaller");
            filter.Text = "probeMap";
            var active = await OpenMapAsync("North");
            var detail = Assert.Single(active.Structure!.Members, member => member.Name == "['Details']");
            await ExpandAsync(detail);
            var observation = Assert.Single(detail.Children, member => member.Name == "Observations");
            await ExpandAsync(observation);
            Assert.False(watch.IsEnabled);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(TopLevel.GetTopLevel(tree)!, "local-process-attached-values.png", shell.ContentRoot)));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "local-process-attached-inspection.png", shell.ContentRoot)));
            TopLevel.GetTopLevel(tree)!.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await UiTestHost.WaitForAsync(() => !flyout.IsOpen);
            Click(stack.GetVisualDescendants().OfType<ListBoxItem>().Single(row => ReferenceEquals(row.DataContext, caller)));
            await UiTestHost.WaitForAsync(() => ReferenceEquals(controller.SelectedCallStackFrame, caller));
            var outer = await OpenMapAsync("Control");
            Assert.NotSame(active, outer);
            Assert.Same(stopped, controller.CurrentDebuggerStop);
            Assert.False(File.Exists(target.PassiveProbePath));
            await shell.ViewModel.StepOverCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !flyout.IsOpen &&
                controller.CurrentDebuggerStop is { IsAttachedRunspace: true } next && next.StopId != stopped.StopId);
            shell.Window.Width = 1040;
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "local-process-attached-stop.png", shell.ContentRoot)));
            shell.Window.FindControl<MenuItem>("DetachDebuggerMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await UiTestHost.WaitForAsync(() => !controller.IsDebuggerStopped && !controller.IsBusy);
            Assert.False(target.HasExited);
            await target.FinishAsync(token);

            async Task<DebuggerVariableViewModel> OpenMapAsync(string relay)
            {
                var item = Assert.Single(controller.DebuggerLocalRows, row => row.Name == "probeMap");
                Assert.Null(item.RawValue);
                Assert.False(item.CanSetValue);
                Assert.Equal(relay, Assert.Single(item.Structure!.Members, member => member.Name == "['Relay']").Value);
                DataGridRow? row = null;
                await UiTestHost.WaitForAsync(() => (row = locals.GetVisualDescendants().OfType<DataGridRow>()
                    .FirstOrDefault(candidate => ReferenceEquals(candidate.DataContext, item))) is { Bounds.Height: > 0 });
                Click(row!);
                await UiTestHost.WaitForAsync(() => ReferenceEquals(controller.SelectedDebuggerLocal, item));
                Click(viewer);
                await UiTestHost.WaitForAsync(() => flyout.IsOpen && tree.IsKeyboardFocusWithin);
                return item;
            }

            async Task ExpandAsync(DebugCapturedLocalMember member)
            {
                TreeViewItem? row = null;
                await UiTestHost.WaitForAsync(() => (row = tree.GetVisualDescendants().OfType<TreeViewItem>()
                    .FirstOrDefault(candidate => ReferenceEquals(candidate.DataContext, member))) is { Bounds.Height: > 0 });
                Click(row!);
                await UiTestHost.WaitForAsync(() => ReferenceEquals(tree.SelectedItem, member));
                TopLevel.GetTopLevel(tree)!.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
                await UiTestHost.WaitForAsync(() => row!.IsExpanded);
            }

            static void Click(Control control)
            {
                var top = TopLevel.GetTopLevel(control)!;
                var point = control.TranslatePoint(control.Bounds.Center - control.Bounds.Position, top)!.Value;
                top.MouseDown(point, MouseButton.Left);
                top.MouseUp(point, MouseButton.Left);
            }
        }
        finally
        {
            target.Release();
            if (controller.IsBusy) await controller.Session.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
    }
}
