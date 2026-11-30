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

namespace PowerShellAnalyzer.Tests;

public sealed class BreakpointMuteUiTests
{
    [AvaloniaFact]
    public async Task MenuAndManagerMuteOnlyTheirIdleRunspaceAndRetainDesiredBreakpointState()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-mute-ui-");
        var source = Path.Combine(directory.FullName, "status.ps1");
        try
        {
            await File.WriteAllTextAsync(source, "$reading = 42\n$reading\n'complete'", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(directory.FullName);
            var window = shell.Window;
            var vm = shell.ViewModel;
            var first = Assert.Single(vm.Runspaces);
            await vm.OpenDocumentFromPathAsync(source, token);
            var document = vm.SelectedDocument!;
            document.CaretLine = 2;
            await vm.ToggleBreakpointCommand.ExecuteAsync(null);
            var firstBreakpoint = Assert.Single(first.Breakpoints);

            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var second = vm.SelectedRunspace!;
            Assert.NotSame(first, second);
            document.CaretLine = 2;
            await vm.ToggleBreakpointCommand.ExecuteAsync(null);
            var secondBreakpoint = Assert.Single(second.Breakpoints);
            vm.SelectedRunspace = first;

            var menu = window.FindControl<MenuItem>("MuteWorkspaceBreakpointsMenuItem")!;
            var debugMenu = Assert.IsType<MenuItem>(menu.Parent);
            Assert.False(menu.IsChecked);
            Click(window, debugMenu);
            await UiTestHost.WaitForAsync(() => debugMenu.IsSubMenuOpen && menu.IsEffectivelyEnabled && menu.Bounds.Width > 0);
            Click(TopLevel.GetTopLevel(menu)!, menu);
            await UiTestHost.WaitForAsync(() => first.WorkspaceBreakpointsMuted && menu.IsChecked && firstBreakpoint.State == "Muted");
            Assert.True(firstBreakpoint.Enabled);
            Assert.False(firstBreakpoint.IsBoundEnabled);
            Assert.Equal("Breakpoints muted", first.DebuggerFooterStatus);
            Assert.False(second.WorkspaceBreakpointsMuted);
            Assert.Equal("Enabled", secondBreakpoint.State);

            window.FindControl<MenuItem>("BreakpointsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var manager = Assert.Single(window.OwnedWindows.OfType<BreakpointsWindow>());
            var managerToggle = manager.FindControl<ToggleButton>("MuteWorkspaceBreakpointsButton")!;
            var grid = manager.FindControl<DataGrid>("BreakpointGrid")!;
            await UiTestHost.WaitForAsync(() => managerToggle.IsChecked == true &&
                grid.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Muted"));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(manager, "workspace-breakpoints-muted.png", shell.ContentRoot)));
            manager.Close();

            await vm.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !first.IsBusy && first.ConsoleTranscript.Contains("complete", StringComparison.Ordinal));
            Assert.False(first.IsDebuggerStopped);
            Assert.Equal(0, firstBreakpoint.HitCount);

            vm.SelectedRunspace = second;
            debugMenu.Open();
            await UiTestHost.WaitForAsync(() => !menu.IsChecked && menu.IsEffectivelyEnabled);
            debugMenu.Close();
            await vm.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => second.IsDebuggerStopped && document.CurrentExecutionLine == 2);
            debugMenu.Open();
            await UiTestHost.WaitForAsync(() => !menu.IsEffectivelyEnabled);
            debugMenu.Close();
            Assert.True(first.WorkspaceBreakpointsMuted);
            Assert.Equal(1, secondBreakpoint.HitCount);
            await vm.ContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !second.IsBusy);

            vm.SelectedRunspace = first;
            window.FindControl<MenuItem>("BreakpointsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            manager = Assert.Single(window.OwnedWindows.OfType<BreakpointsWindow>());
            managerToggle = manager.FindControl<ToggleButton>("MuteWorkspaceBreakpointsButton")!;
            await UiTestHost.WaitForAsync(() => managerToggle.IsChecked == true && managerToggle.Bounds.Width > 0);
            Click(manager, managerToggle);
            await UiTestHost.WaitForAsync(() => !first.WorkspaceBreakpointsMuted && firstBreakpoint.State == "Enabled");
            Assert.Same(firstBreakpoint, Assert.Single(first.Breakpoints));
            Assert.Equal(0, firstBreakpoint.HitCount);
            manager.Close();
            debugMenu.Open();
            await UiTestHost.WaitForAsync(() => !menu.IsChecked && menu.IsEffectivelyEnabled);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void Click(TopLevel root, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
    }
}
