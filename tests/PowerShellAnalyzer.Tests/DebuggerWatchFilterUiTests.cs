using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerWatchFilterUiTests
{
    [AvaloniaFact]
    public async Task FiltersOnlyTheWatchGridAndRetainsTheExactDraftAndRunspace()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        window.Width = 1050;
        window.Height = 850;
        window.SetInspectorPaneWidth(220);
        window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var view = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var search = Assert.IsType<Button>(view.FindControl<Button>("WatchFilterButton"));
        var input = view.FindControl<TextBox>("WatchFilterInput")!;
        var grid = view.FindControl<DataGrid>("WatchList")!;
        var pins = view.FindControl<ListBox>("PinnedWatchList")!;
        var summary = view.FindControl<TextBlock>("DebuggerWatchCount")!;

        foreach (var expression in new[] { "$station", "$relayCount", "$relayStatus" })
        {
            runspace.WatchExpressionInput = expression;
            await vm.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        }
        var station = runspace.WatchEntries[0];
        var relayCount = runspace.WatchEntries[1];
        var relayStatus = runspace.WatchEntries[2];
        vm.TogglePinWatchEntryCommand.Execute(station);
        runspace.EditingWatchEntry = station;
        runspace.WatchExpressionInput = "$station.Name";
        runspace.SelectedWatchEntry = relayStatus;
        var transcriptCount = runspace.TranscriptBlocks.Count;
        await UiTestHost.WaitForAsync(() => grid.IsEffectivelyVisible && ReferenceEquals(grid.SelectedItem, relayStatus));
        Assert.False(input.IsEffectivelyVisible);
        Assert.True(grid.Focus());
        KeyPress(window, Key.F, PhysicalKey.F, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => input.IsFocused);
        window.KeyTextInput("RELAY");
        await UiTestHost.WaitForAsync(() => summary.Text == "2 of 3");
        Assert.Same(relayStatus, grid.SelectedItem);
        Assert.Same(station, Assert.Single(pins.Items.Cast<object>()));
        Assert.Same(station, runspace.EditingWatchEntry);
        Assert.Equal("$station.Name", runspace.WatchExpressionInput);
        Assert.Equal(transcriptCount, runspace.TranscriptBlocks.Count);

        if (Environment.GetEnvironmentVariable("PSA_WATCH_FILTER_ARTIFACT_ROOT") is { Length: > 0 } artifactRoot)
        {
            await UiTestHost.CaptureAsync(window, "debugger-watch-filter-220dip.png", artifactRoot);
        }

        KeyPress(window, Key.A, PhysicalKey.A, RawInputModifiers.Control);
        window.KeyTextInput("count");
        await UiTestHost.WaitForAsync(() => summary.Text == "1 of 3" && grid.SelectedItem is null);
        Assert.Null(runspace.SelectedWatchEntry);
        Assert.False(vm.RemoveWatchExpressionCommand.CanExecute(null));
        KeyPress(window, Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => grid.IsKeyboardFocusWithin && ReferenceEquals(grid.SelectedItem, relayCount));
        Assert.Same(relayCount, runspace.SelectedWatchEntry);

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !ReferenceEquals(vm.SelectedRunspace, runspace) && !input.IsEffectivelyVisible);
        vm.SelectedRunspace = runspace;
        await UiTestHost.WaitForAsync(() => input.IsEffectivelyVisible && input.Text == "count");
        Assert.Same(relayCount, grid.SelectedItem);
        Assert.True(input.Focus());
        KeyPress(window, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => grid.ItemsSource?.Cast<object>().Count() == 3 && input.IsFocused);
        KeyPress(window, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !input.IsEffectivelyVisible && search.IsFocused);
        Assert.Same(relayCount, grid.SelectedItem);
    }

    [AvaloniaFact]
    public async Task EditingAWatchOutOfTheFilterDoesNotRetargetItsActions()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var view = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var search = view.FindControl<Button>("WatchFilterButton")!;
        var input = view.FindControl<TextBox>("WatchFilterInput")!;
        var grid = view.FindControl<DataGrid>("WatchList")!;
        var noMatches = view.FindControl<TextBlock>("NoMatchingWatches")!;
        foreach (var expression in new[] { "$matches", "$pinned" })
        {
            runspace.WatchExpressionInput = expression;
            await vm.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        }
        var match = runspace.WatchEntries[0];
        var pinned = runspace.WatchEntries[1];
        vm.TogglePinWatchEntryCommand.Execute(pinned);
        runspace.SelectedWatchEntry = match;
        search.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UiTestHost.WaitForAsync(() => input.IsFocused);
        window.KeyTextInput("match");
        await UiTestHost.WaitForAsync(() => grid.ItemsSource?.Cast<object>().SequenceEqual([match]) == true);
        vm.EditWatchEntryCommand.Execute(match);
        runspace.WatchExpressionInput = "$renamed";
        await vm.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !grid.IsEffectivelyVisible && noMatches.IsEffectivelyVisible);
        Assert.Null(runspace.SelectedWatchEntry);
        Assert.False(vm.RemoveWatchExpressionCommand.CanExecute(null));
        Assert.False(vm.EvaluateWatchNowCommand.CanExecute(null));
        Assert.Same(pinned, Assert.Single(runspace.PinnedWatchEntries));
        Assert.Equal("$renamed", match.Expression);
        search.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UiTestHost.WaitForAsync(() => grid.IsEffectivelyVisible && !input.IsEffectivelyVisible);
        Assert.Same(runspace.WatchEntries, grid.ItemsSource);
        Assert.Null(grid.SelectedItem);
    }

    private static void KeyPress(Window window, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physicalKey, null);
        window.KeyRelease(key, modifiers, physicalKey, null);
    }
}
