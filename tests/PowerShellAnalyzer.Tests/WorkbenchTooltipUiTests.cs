using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkbenchTooltipUiTests
{
    [AvaloniaFact]
    public async Task FloatingDebuggerDoesNotInheritOrShowAnInactiveWorkbenchTooltip()
    {
        var root = Directory.CreateTempSubdirectory("psa-tooltip-");
        try
        {
            var script = Path.Combine(root.FullName, "preview.ps1");
            await File.WriteAllTextAsync(script, "'unchanged'", TestContext.Current.CancellationToken);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var window = shell.Window;
            await shell.ViewModel.OpenDocumentFromPathAsync(script, TestContext.Current.CancellationToken);
            window.Activate();
            await UiTestHost.WaitForAsync(() => window.IsActive);
            var command = window.FindControl<Button>("RunCommandToolbarButton")!;
            ToolTip.SetShowDelay(command, 0);
            var hover = command.TranslatePoint(new Point(command.Bounds.Width / 2, command.Bounds.Height / 2), window)!.Value;
            window.MouseMove(hover);
            await UiTestHost.WaitForAsync(() => ToolTip.GetIsOpen(command));

            window.FindControl<MenuItem>("StartOwnedScriptDebuggerMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var debugger = Assert.Single(window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
            // The headless platform does not deactivate a previous root when showing a new window.
            var platform = window.PlatformImpl!;
            Assert.IsType<Action>(platform.GetType().GetProperty("Deactivated")?.GetValue(platform))();
            await UiTestHost.WaitForAsync(() => debugger.IsActive && !window.IsActive);
            Assert.False(ToolTip.GetIsOpen(command));
            Assert.False(ToolTip.GetServiceEnabled(command));
            Assert.True(ToolTip.GetServiceEnabled(debugger));

            window.MouseMove(new Point(5, 5));
            window.MouseMove(hover);
            Assert.False(ToolTip.GetIsOpen(command));

            window.Activate();
            await UiTestHost.WaitForAsync(() => window.IsActive);
            window.MouseMove(new Point(5, 5));
            window.MouseMove(hover);
            await UiTestHost.WaitForAsync(() => ToolTip.GetIsOpen(command));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
