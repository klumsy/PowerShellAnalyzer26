using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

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
            Assert.True(shell.Window.FindControl<DebuggerToolView>("InspectorDebuggerView")!.IsEffectivelyVisible);
            await shell.ViewModel.StepOverCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => controller.CurrentDebuggerStop is { IsAttachedRunspace: true } next && next.StopId != stopped.StopId);
            shell.Window.Width = 1040;
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "local-process-attached-stop.png", shell.ContentRoot)));
            shell.Window.FindControl<MenuItem>("DetachDebuggerMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await UiTestHost.WaitForAsync(() => !controller.IsDebuggerStopped && !controller.IsBusy);
            Assert.False(target.HasExited);
            await target.FinishAsync(token);
        }
        finally
        {
            target.Release();
            if (controller.IsBusy) await controller.Session.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
    }
}
