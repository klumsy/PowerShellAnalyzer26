using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class WatchEnableUiTests
{
    [AvaloniaFact]
    public async Task DisablingAWatchedValueRetainsItsCaptureAndSkipsRefreshesUntilEnabled()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var document = Assert.Single(vm.Documents);
        var window = shell.Window;
        window.Width = 1050;
        window.Height = 850;
        window.SetInspectorPaneWidth(220);
        window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var view = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var grid = view.FindControl<DataGrid>("WatchList")!;
        var pins = view.FindControl<ListBox>("PinnedWatchList")!;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        const string probe = "(++$global:psaWatchProbe)";
        document.Text = """
            $global:psaWatchProbe = 0
            $reading = 17
            $reading = 31
            Write-Output "probe count: $global:psaWatchProbe"
            """;
        foreach (var expression in new[] { "$reading", probe })
        {
            runspace.WatchExpressionInput = expression;
            await vm.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        }
        var reading = runspace.WatchEntries[0];
        var manual = runspace.WatchEntries[1];
        vm.TogglePinWatchEntryCommand.Execute(reading);
        editor.CaretOffset = document.Text.IndexOf("$reading = 31", StringComparison.Ordinal);
        Assert.True(editor.TextArea.Focus());
        Press(window, Key.F9, PhysicalKey.F9);
        await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(3));
        Press(window, Key.F5, PhysicalKey.F5);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && reading.DisplayValue == "17" &&
            manual.EvaluationState == DebuggerWatchEvaluationState.ManualOnly);
        var stop = runspace.CurrentDebuggerStop;

        var menu = await OpenAsync(pins, "PinnedWatchActionsButton", reading);
        var action = FindAction(menu, "ToggleWatchEnabledAction");
        Assert.Equal("Disable Watch", action.Header);
        ClickMenu(action);
        await UiTestHost.WaitForAsync(() => !menu.IsOpen);
        Assert.Equal("Disabled", reading.StateText);
        Assert.Equal("17", reading.DisplayValue);
        Assert.True(reading.IsPinned && reading.IsStale);
        Assert.Null(reading.RawValue);
        Assert.Same(stop, runspace.CurrentDebuggerStop);

        menu = await OpenAsync(grid, "WatchRowActionsButton", manual);
        ClickMenu(FindAction(menu, "ToggleWatchEnabledAction"));
        await UiTestHost.WaitForAsync(() => !menu.IsOpen);
        Assert.Equal("Disabled", manual.StateText);
        Assert.False(vm.RefreshWatchEntryCommand.CanExecute(manual));
        await vm.RefreshWatchEntryCommand.ExecuteAsync(manual);
        await vm.RefreshDebuggerStateCommand.ExecuteAsync(null);

        vm.EditWatchEntryCommand.Execute(manual);
        const string revisedProbe = "(++$global:psaWatchProbe + 10)";
        runspace.WatchExpressionInput = revisedProbe;
        await vm.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        Assert.Equal(revisedProbe, manual.Expression);
        Assert.False(manual.IsEnabled);
        Assert.Null(manual.RawValue);

        Assert.True(editor.TextArea.Focus());
        Press(window, Key.F10, PhysicalKey.F10);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 4);
        Assert.Equal("17", reading.DisplayValue);
        Assert.Equal("Disabled", reading.StateText);
        Assert.Equal(("17", null), reading.GetCapturedCopyText());

        menu = await OpenAsync(pins, "PinnedWatchActionsButton", reading);
        Assert.False(FindAction(menu, "RefreshWatchAction").IsEffectivelyEnabled);
        Assert.Equal("Enable Watch", FindAction(menu, "ToggleWatchEnabledAction").Header);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-disabled-watch-220.png", shell.ContentRoot)));
        ClickMenu(FindAction(menu, "ToggleWatchEnabledAction"));
        await UiTestHost.WaitForAsync(() => !menu.IsOpen);
        Assert.True(reading.IsEnabled && reading.IsStale);
        Assert.Equal("17", reading.DisplayValue);
        await vm.RefreshWatchEntryCommand.ExecuteAsync(reading);
        Assert.Equal("31", reading.DisplayValue);
        Assert.False(reading.IsStale);

        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ConsoleTranscript.Contains("probe count: 0", StringComparison.Ordinal));
        Assert.False(runspace.IsDebuggerStopped);
        Assert.False(manual.IsEnabled);
        runspace.SelectedWatchEntry = manual;
        Assert.False(vm.EvaluateWatchNowCommand.CanExecute(null));
        runspace.WatchExpressionInput = manual.Expression;
        Assert.False(vm.EvaluateWatchNowCommand.CanExecute(null));
        runspace.WatchExpressionInput = string.Empty;

        menu = await OpenAsync(pins, "PinnedWatchActionsButton", reading);
        var retired = FindAction(menu, "ToggleWatchEnabledAction");
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !menu.IsOpen);
        vm.SelectedRunspace = runspace;
        retired.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.True(reading.IsEnabled);

        async Task<MenuFlyout> OpenAsync(Control list, string name, DebuggerWatchEntryViewModel row)
        {
            Button? button = null;
            await UiTestHost.WaitForAsync(() => (button = list.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                button.Name == name && ReferenceEquals(button.DataContext, row))) is { IsEffectivelyVisible: true, Bounds.Width: > 0 });
            var target = Assert.IsType<Button>(button);
            target.BringIntoView();
            Assert.True(target.Focus(NavigationMethod.Tab));
            Press(window, Key.Enter, PhysicalKey.Enter);
            var flyout = Assert.IsType<MenuFlyout>(target.Flyout);
            await UiTestHost.WaitForAsync(() => flyout.IsOpen && flyout.Items.OfType<MenuItem>().First().Bounds.Height > 0);
            return flyout;
        }
    }

    private static MenuItem FindAction(MenuFlyout menu, string name) =>
        Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == name);

    private static void ClickMenu(MenuItem item)
    {
        var popup = TopLevel.GetTopLevel(item)!;
        var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)!.Value;
        popup.MouseDown(point, MouseButton.Left);
        popup.MouseUp(point, MouseButton.Left);
    }

    private static void Press(Window window, Key key, PhysicalKey physical)
    {
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        window.KeyRelease(key, RawInputModifiers.None, physical, null);
    }
}
