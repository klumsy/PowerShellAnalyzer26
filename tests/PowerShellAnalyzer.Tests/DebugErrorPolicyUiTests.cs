using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class DebugErrorPolicyUiTests
{
    [AvaloniaFact]
    public async Task MenuEnablesOnlyTheSelectedRunspaceAndF5AndRestartPauseOnTheError()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("psa-debug-errors-ui-");
        try
        {
            var path = Path.Combine(folder.FullName, "Survey.ps1");
            await File.WriteAllTextAsync(path, """
                $station = 'North Ridge'
                Write-Error "No reading available for $station"
                "Survey resumed"
                """, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(folder.FullName);
            var (window, vm) = (shell.Window, shell.ViewModel);
            var original = Assert.Single(vm.Runspaces);
            var menu = window.FindControl<MenuItem>("DebugMenu")!;
            var option = window.FindControl<MenuItem>("BreakOnErrorsMenuItem")!;
            await vm.OpenDocumentFromPathAsync(path, token);
            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var peer = Assert.IsType<RunspaceTabViewModel>(vm.SelectedRunspace);
            vm.SelectedRunspace = original;
            Assert.False(original.BreakOnErrors);
            Click(menu);
            await UiTestHost.WaitForAsync(() => option.IsEffectivelyVisible && option.Bounds.Width > 0);
            Click(option);
            Assert.True(original.BreakOnErrors);
            Assert.False(peer.BreakOnErrors);

            Press(window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => original.IsDebuggerStopped && vm.RestartDebugCommand.CanExecute(null));
            var first = original.CurrentDebuggerStop!;
            Assert.Equal((path, 2), (first.ScriptPath, first.Line));
            Assert.Empty(first.Breakpoints);
            Assert.False(option.IsEnabled);
            Assert.Contains(first.Locals, local => local.Name == "station");
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debug-break-on-errors.png", shell.ContentRoot)));

            await vm.RestartDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => original.CurrentDebuggerStop?.StopId > first.StopId);
            Assert.Equal(2, original.CurrentDebuggerStop?.Line);
            Press(window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => !original.IsBusy && original.ConsoleTranscript.Contains("Survey resumed", StringComparison.Ordinal));
            Assert.Contains("No reading available for North Ridge", original.ConsoleTranscript, StringComparison.Ordinal);
            Assert.True(option.IsEnabled);
            vm.SelectedRunspace = peer;
            Assert.False(option.IsChecked);
        }
        finally { folder.Delete(recursive: true); }
    }

    private static void Click(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseDown(point, MouseButton.Left);
        top.MouseUp(point, MouseButton.Left);
    }

    private static void Press(Window window, Key key, PhysicalKey physical)
    {
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        window.KeyRelease(key, RawInputModifiers.None, physical, null);
    }
}
