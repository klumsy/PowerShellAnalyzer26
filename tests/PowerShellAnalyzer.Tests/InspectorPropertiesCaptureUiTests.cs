using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorPropertiesCaptureUiTests
{
    [AvaloniaFact]
    public async Task AModelessCaptureRetainsTheExactNestedValueAcrossRunsAndRunspaces()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        var runspace = owner.SelectedRunspace!;
        var menu = LayoutButton(window);
        await RunAsync(owner, runspace, """
            $global:captureReads = 0
            $global:relayCapture = [pscustomobject]@{ Name = 'Alder relay'; Readings = [ordered]@{
                "Harbor's reading" = [pscustomobject]@{ Notes = "cabinet warm`r`nfollow up  `r`n"; Signal = 42 }
            }}
            $relayCapture | Add-Member ScriptProperty LiveProbe { $global:captureReads++; 99 }
            $relayCapture
            """, "Alder relay");
        var initialSnapshot = runspace.CurrentInspectorSnapshot;
        var native = Assert.IsType<PowerShellSession>(runspace.Session);
        var initialReads = native.NativeRunspace.SessionStateProxy.GetVariable("captureReads");
        Click(await OpenCaptureMenuAsync(menu));
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<ResultsSnapshotWindow>().Any(capture => capture.IsVisible));
        var capture = Assert.Single(window.OwnedWindows.OfType<ResultsSnapshotWindow>());
        Assert.Equal("Properties Capture", capture.Title);
        Assert.Same(initialSnapshot, runspace.CurrentInspectorSnapshot);
        Assert.Equal(initialReads, native.NativeRunspace.SessionStateProxy.GetVariable("captureReads"));

        // Use the main window's actual command button while the owned window stays open.
        var commandWorkspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        runspace.CommandText = """
            $relayCapture.Readings["Harbor's reading"].Notes = 'changed in the live object'
            [pscustomobject]@{ Name = 'Next report' }
            """;
        var run = Assert.Single(commandWorkspace.GetVisualDescendants().OfType<Button>(),
            button => AutomationProperties.GetAutomationId(button) == "PsaConsoleRun");
        await UiTestHost.WaitForAsync(() => run.IsEffectivelyEnabled && run.Bounds.Width > 0);
        Click(run);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && HasTarget(runspace, "Next report"));
        Assert.True(capture.IsVisible);
        Assert.NotSame(initialSnapshot, runspace.CurrentInspectorSnapshot);
        await owner.NewRunspaceCommand.ExecuteAsync(null);
        Assert.NotSame(runspace, owner.SelectedRunspace);

        Click(capture.FindControl<Button>("SnapshotFind")!);
        var search = capture.FindControl<TextBox>("SnapshotSearchInput")!;
        const string path = "$.Readings['Harbor''s reading'].Notes";
        capture.FindControl<ComboBox>("SnapshotSearchField")!.SelectedIndex = 1;
        search.Text = path;
        await UiTestHost.WaitForAsync(() => capture.FindControl<Button>("SnapshotFindNext")!.IsEffectivelyEnabled);
        Assert.True(search.Focus());
        capture.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        var value = capture.FindControl<TextBox>("SnapshotValue")!;
        await UiTestHost.WaitForAsync(() => value.Text == "cabinet warm\r\nfollow up  \r\n");
        Assert.True(value.IsReadOnly);
        var copy = capture.FindControl<Button>("SnapshotCopyPath")!;
        Assert.True(copy.IsEffectivelyEnabled);
        Click(copy);
        Assert.Equal(path, await capture.Clipboard!.TryGetTextAsync());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(capture, "inspector-properties-capture.png", shell.ContentRoot)));
        Assert.Equal(initialReads, native.NativeRunspace.SessionStateProxy.GetVariable("captureReads"));
        capture.Close();
    }

    [AvaloniaFact]
    public async Task AMenuFromAnotherRunspaceCannotOpenACaptureForEitherObject()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        var first = owner.SelectedRunspace!;
        await owner.NewRunspaceCommand.ExecuteAsync(null);
        var second = owner.SelectedRunspace!;
        await RunAsync(owner, second, "[pscustomobject]@{ Name = 'Second' }", "Second");
        owner.SelectedRunspace = first;
        await RunAsync(owner, first, "[pscustomobject]@{ Name = 'First' }", "First");
        var menu = LayoutButton(window);
        var action = await OpenCaptureMenuAsync(menu);
        owner.SelectedRunspace = second;
        action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Empty(window.OwnedWindows.OfType<ResultsSnapshotWindow>());
        menu.Flyout!.Hide();
    }

    private static async Task RunAsync(MainWindowViewModel owner, RunspaceTabViewModel runspace, string script, string label)
    {
        runspace.CommandText = script;
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && HasTarget(runspace, label));
    }

    private static bool HasTarget(RunspaceTabViewModel runspace, string label) =>
        runspace.CurrentInspectorSnapshot is { IsPreview: false } snapshot &&
        snapshot.SummaryEntries.Any(entry => entry.Name == "Name" && Equals(entry.RawValue, label));

    private static Button LayoutButton(MainWindow window) => window.FindControl<InspectorToolView>("InspectorPropertiesView")!
        .FindControl<Button>("InspectorPropertyLayoutButton")!;

    private static async Task<MenuItem> OpenCaptureMenuAsync(Button menu)
    {
        Click(menu);
        var action = Assert.Single(((MenuFlyout)menu.Flyout!).Items.OfType<MenuItem>(),
            item => item.Name == "OpenInspectorCaptureMenuItem");
        await UiTestHost.WaitForAsync(() => menu.Flyout!.IsOpen && action.IsEffectivelyEnabled && action.Bounds.Width > 0);
        return action;
    }

    private static void Click(Control control)
    {
        var host = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, host)!.Value;
        host.MouseDown(point, MouseButton.Left);
        host.MouseUp(point, MouseButton.Left);
    }
}
