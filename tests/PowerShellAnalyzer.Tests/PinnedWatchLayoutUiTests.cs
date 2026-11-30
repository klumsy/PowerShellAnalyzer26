using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class PinnedWatchLayoutUiTests
{
    [AvaloniaFact]
    public async Task CompactPinnedRowsReorderAndUnpinWithoutLosingSelectionOrOwningRunspace()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 850;
        window.Height = 800;
        window.SetInspectorPaneWidth(220);
        window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var view = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var section = view.FindControl<StackPanel>("PinnedWatchSection")!;
        var list = view.FindControl<ListBox>("PinnedWatchList")!;
        var grid = view.FindControl<DataGrid>("WatchList")!;
        var scroll = view.FindControl<ScrollViewer>("DebuggerDetailsScrollViewer")!;
        var first = shell.ViewModel.SelectedRunspace!;
        Assert.False(section.IsEffectivelyVisible);

        var north = Add(first, "$north", "Station online");
        var south = Add(first, "$south", "Waiting for telemetry");
        shell.ViewModel.TogglePinWatchEntryCommand.Execute(north);
        shell.ViewModel.TogglePinWatchEntryCommand.Execute(south);
        await UiTestHost.WaitForAsync(() => section.IsEffectivelyVisible && Action(south) is { Bounds.Width: > 0 });
        list.BringIntoView();
        await UiTestHost.WaitForAsync(() => Bounds(list, scroll).Bottom <= scroll.Bounds.Height + 1);
        Assert.InRange(list.Bounds.Height, 65, 116);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-compact-pinned-watches-220.png", shell.ContentRoot)));

        var actions = await OpenAsync(south);
        Assert.False(Item(actions, "MovePinnedWatchDownAction").IsEffectivelyEnabled);
        Assert.True(Item(actions, "MovePinnedWatchUpAction").IsEffectivelyEnabled);
        ClickMenu(actions, "MovePinnedWatchUpAction");
        await UiTestHost.WaitForAsync(() => !actions.IsOpen);
        Assert.Equal([south, north], first.PinnedWatchEntries);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(list.SelectedItem, south) && ReferenceEquals(grid.SelectedItem, south));
        Assert.Same(south, first.SelectedWatchEntry);
        Assert.Equal("Waiting for telemetry", south.DisplayValue);

        actions = await OpenAsync(south);
        Assert.False(Item(actions, "MovePinnedWatchUpAction").IsEffectivelyEnabled);
        ClickMenu(actions, "PinWatchAction");
        await UiTestHost.WaitForAsync(() => !actions.IsOpen && first.PinnedWatchEntries.SequenceEqual([north]));
        Assert.False(south.IsPinned);
        Assert.Contains(south, first.WatchEntries);
        Assert.Same(south, first.SelectedWatchEntry);
        Assert.Same(south, grid.SelectedItem);
        Assert.Null(list.SelectedItem);

        actions = await OpenAsync(north);
        var retiredAction = Item(actions, "PinWatchAction");
        await shell.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
        var second = shell.ViewModel.SelectedRunspace!;
        var peer = Add(second, "$peer", "Peer runspace");
        second.SelectedWatchEntry = peer;
        await UiTestHost.WaitForAsync(() => !actions.IsOpen && !section.IsEffectivelyVisible);
        retiredAction.Command!.Execute(retiredAction.CommandParameter);
        shell.ViewModel.RemoveWatchEntryCommand.Execute(north);
        Assert.True(north.IsPinned);
        Assert.Same(north, Assert.Single(first.PinnedWatchEntries));
        Assert.Same(peer, second.SelectedWatchEntry);
        Assert.Same(peer, Assert.Single(second.WatchEntries));

        shell.ViewModel.SelectedRunspace = first;
        await UiTestHost.WaitForAsync(() => section.IsEffectivelyVisible && ReferenceEquals(grid.SelectedItem, south));
        Assert.Same(south, first.SelectedWatchEntry);
        Assert.Null(list.SelectedItem);

        Button? Action(DebuggerWatchEntryViewModel entry) =>
            list.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                button.Name == "PinnedWatchActionsButton" && ReferenceEquals(button.DataContext, entry));

        async Task<MenuFlyout> OpenAsync(DebuggerWatchEntryViewModel entry)
        {
            await UiTestHost.WaitForAsync(() => Action(entry) is { IsEffectivelyVisible: true, Bounds.Width: > 0 });
            var button = Action(entry)!;
            Assert.True(button.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            var flyout = Assert.IsType<MenuFlyout>(button.Flyout);
            await UiTestHost.WaitForAsync(() => flyout.IsOpen && Item(flyout, "PinWatchAction").Bounds.Width > 0);
            Assert.All(flyout.Items.OfType<MenuItem>(), item => Assert.Same(entry, item.CommandParameter));
            return flyout;
        }
    }

    private static DebuggerWatchEntryViewModel Add(RunspaceTabViewModel runspace, string expression, string value)
    {
        var entry = new DebuggerWatchEntryViewModel(expression)
        {
            DisplayValue = value,
            EvaluationState = DebuggerWatchEvaluationState.Ready,
            EvaluationSource = DebuggerWatchEvaluationSource.LiveRunspace
        };
        runspace.WatchEntries.Add(entry);
        return entry;
    }

    private static MenuItem Item(MenuFlyout flyout, string name) =>
        Assert.Single(flyout.Items.OfType<MenuItem>(), item => item.Name == name);

    private static void ClickMenu(MenuFlyout flyout, string name)
    {
        var item = Item(flyout, name);
        var popup = TopLevel.GetTopLevel(item)!;
        var point = Bounds(item, popup).Center;
        popup.MouseDown(point, MouseButton.Left);
        popup.MouseUp(point, MouseButton.Left);
    }

    private static Rect Bounds(Control control, Control relativeTo) =>
        new(control.TranslatePoint(default, relativeTo)!.Value, control.Bounds.Size);
}
