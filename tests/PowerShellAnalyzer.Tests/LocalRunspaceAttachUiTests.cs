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
    public async Task AttachButtonInspectsTheExactChildStepsAndDetachesWithoutStoppingIt()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        using var child = new AttachedRunspaceFixture { Name = "Relay worker" };
        using var decoy = new AttachedRunspaceFixture { Name = child.Name };
        await child.AttachGate.WaitForEntryAsync(token);
        await decoy.AttachGate.WaitForEntryAsync(token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var peer = Assert.Single(vm.Runspaces);
        peer.CommandText = "'peer draft'";
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var controller = vm.SelectedRunspace!;
        const string shadow = "function global:Get-Runspace { throw 'shadow lookup' }; function global:Debug-Runspace { throw 'shadow attach' }";
        controller.CommandText = shadow;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !controller.IsBusy);
        controller.CommandText = "'controller draft'";
        controller.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        vm.IsPropertyPaneVisible = false;
        var window = Open(shell.Window);
        var model = Assert.IsType<LocalRunspacesViewModel>(window.DataContext);
        var grid = window.FindControl<DataGrid>("LocalRunspacesGrid")!;
        var attach = window.FindControl<Button>("AttachLocalRunspaceButton")!;
        await UiTestHost.WaitForAsync(() => model.Rows.Any(row => row.InstanceId == child.InstanceId));
        var targetRow = Assert.Single(model.Rows, row => row.InstanceId == child.InstanceId);
        Assert.Equal(child.Name, Assert.Single(model.Rows, row => row.InstanceId == decoy.InstanceId).Name);
        Assert.True(targetRow.CanAttach);
        Assert.False(attach.IsEffectivelyEnabled); // The workbench owner is initially selected.
        grid.SelectedItem = targetRow;
        grid.ScrollIntoView(targetRow, column: null);
        window.Width = window.MinWidth;
        await UiTestHost.WaitForAsync(() => attach.IsEffectivelyEnabled && attach.Bounds.Width > 0 && window.ClientSize.Width == window.MinWidth);
        Assert.False(child.IsAttached);
        Assert.False(decoy.IsAttached);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "local-runspaces-attach-picker.png", shell.ContentRoot)));

        try
        {
            Click(window, attach);
            await child.WaitForAttachAsync(token);
            await UiTestHost.WaitForAsync(() => !window.IsVisible && controller.IsBusy &&
                controller.ConsoleTranscript.Contains("Waiting for the next PowerShell statement", StringComparison.Ordinal));
            Assert.Equal(RunspaceWorkspaceTab.Console, controller.SelectedWorkspaceTab);
            Assert.True(shell.Window.FindControl<DebuggerToolView>("InspectorDebuggerView")!.IsEffectivelyVisible);
            Assert.Same(controller, vm.SelectedRunspace);
            Assert.Equal("'controller draft'", controller.CommandText);
            Assert.False(decoy.IsAttached);
            Assert.Equal("'peer draft'", peer.CommandText);
            Assert.False(peer.IsBusy);

            child.AttachGate.Release();
            await UiTestHost.WaitForAsync(() => controller.CurrentDebuggerStop is { IsAttachedRunspace: true, Line: 6 });
            Assert.Equal(child.ScriptPath, controller.CurrentDebuggerStop!.ScriptPath);
            Assert.Contains(controller.CallStackFrames, frame => frame.FrameInfo.FunctionName == "Invoke-AttachChildProbe");
            Assert.Contains(controller.DebuggerLocals, local => local.Name == "childValue" && local.DisplayValue == "41");
            await vm.StepOverCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => controller.CurrentDebuggerStop is { IsAttachedRunspace: true, Line: 7 });
            Assert.Contains(controller.DebuggerLocals, local => local.Name == "childValue" && local.DisplayValue == "42");
            shell.Window.Width = 1040;
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "local-runspaces-attached-stop.png", shell.ContentRoot)));
            shell.Window.FindControl<MenuItem>("DetachDebuggerMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await child.TailGate.WaitForEntryAsync(token);
            await UiTestHost.WaitForAsync(() => !controller.IsBusy && !controller.IsDebuggerStopped);
            Assert.False(child.IsAttached);
            Assert.False(child.Invocation.IsCompleted);
            child.TailGate.Release();
            await child.Invocation.WaitAsync(token);
            Assert.Equal("child-tail", Assert.Single(child.Output).BaseObject);
            Assert.False(decoy.TailGate.HasEntered);
            Assert.False(decoy.IsAttached);
            Assert.True(controller.TryMoveHistory(-1));
            Assert.Equal(shadow, controller.CommandText);
        }
        finally
        {
            child.ReleaseGates();
            decoy.ReleaseGates();
            if (controller.IsBusy)
            {
                await controller.Session.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
        }

        static void Click(Window owner, Button button)
        {
            var point = button.TranslatePoint(button.Bounds.Center - button.Bounds.Position, owner)!.Value;
            owner.MouseDown(point, MouseButton.Left);
            if (owner.IsVisible)
            {
                owner.MouseUp(point, MouseButton.Left);
            }
        }
    }
}
