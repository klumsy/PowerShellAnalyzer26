using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerWatchCopyUiTests
{
    [AvaloniaFact]
    public async Task WatchErrorUsesCapturedErrorTextAndClosesWhenTheDebuggerIsHidden()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var window = shell.Window;
        var toggle = window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!;
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var view = window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var grid = view.FindControl<DataGrid>("WatchList")!;
        runspace.WatchExpressionInput = "$(throw 'Station not available')";
        await shell.ViewModel.EvaluateWatchNowCommand.ExecuteAsync(null);
        var entry = Assert.Single(runspace.WatchEntries);
        Assert.Equal(DebuggerWatchEvaluationState.Error, entry.EvaluationState);
        Assert.Contains("Station not available", entry.DisplayValue, StringComparison.Ordinal);
        var menu = await OpenMenuAsync(grid, "WatchRowActionsButton", entry, window);
        Assert.False(FindAction(menu, "CopyWatchValueAction").IsEffectivelyEnabled);
        Assert.False(FindAction(menu, "WatchHistoryAction").IsEffectivelyEnabled);
        var viewAction = FindAction(menu, "ViewWatchValueAction");
        Assert.Equal("View Error", viewAction.Header);
        ClickMenu(viewAction);
        var flyout = Assert.IsType<Flyout>(view.Resources["WatchValueFlyout"]);
        var content = Assert.IsAssignableFrom<Control>(flyout.Content);
        var box = Assert.Single(content.GetLogicalDescendants().OfType<TextBox>());
        await UiTestHost.WaitForAsync(() => flyout.IsOpen && box.IsFocused);
        Assert.Equal(entry.DisplayValue, box.Text);
        Assert.Equal("Error", content.GetLogicalDescendants().OfType<TextBlock>().Single(text => text.Name == "WatchValueCaption").Text);
        window.FindControl<ToggleButton>("InspectorPropertiesModeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UiTestHost.WaitForAsync(() => !view.IsEffectivelyVisible && !flyout.IsOpen);
        Assert.Null(box.Text);
    }

    [AvaloniaFact]
    public async Task MultilineWatchStaysCompactAndOpensTheExactCaptureWithoutEvaluation()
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
        var value = string.Join("\n", Enumerable.Range(1, 12).Select(i => $"  Station reading {i:D2}  "));
        document.Text = "$signal = @'\n" + value + "\n'@\n$null = $signal\n$signal = 'Changed after resume'\n";

        foreach (var expression in new[] { "$signal", "$signal.ToUpperInvariant()" })
        {
            runspace.WatchExpressionInput = expression;
            await vm.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        }
        var captured = runspace.WatchEntries[0];
        var manual = runspace.WatchEntries[1];
        vm.TogglePinWatchEntryCommand.Execute(captured);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        editor.CaretOffset = document.Text.IndexOf("$null", StringComparison.Ordinal);
        Assert.True(editor.TextArea.Focus());
        Press(window, Key.F9, PhysicalKey.F9);
        await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(15));
        Press(window, Key.F5, PhysicalKey.F5);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && captured.EvaluationState == DebuggerWatchEvaluationState.Ready);
        Assert.Equal(value, captured.DisplayValue);
        var stop = runspace.CurrentDebuggerStop;
        var transcriptCount = runspace.TranscriptBlocks.Count;
        var clipboard = window.Clipboard!;
        await clipboard.SetTextAsync("unchanged clipboard");

        runspace.SelectedWatchEntry = captured;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(grid.SelectedItem, captured) && ReferenceEquals(pins.SelectedItem, captured) &&
            FindRowButton(grid, "WatchRowActionsButton", captured) is { Bounds.Width: > 0 });
        var row = Assert.IsType<DataGridRow>(FindRowButton(grid, "WatchRowActionsButton", captured)!.FindAncestorOfType<DataGridRow>());
        Assert.InRange(row.Bounds.Height, 26, 68);
        var pin = Assert.IsType<ListBoxItem>(pins.ContainerFromIndex(0));
        Assert.InRange(pin.Bounds.Height, 26, 68);
        Assert.True(grid.Focus());
        Press(window, Key.Enter, PhysicalKey.Enter);
        var flyout = Assert.IsType<Flyout>(view.Resources["WatchValueFlyout"]);
        var box = await FocusedCaptureAsync();
        Assert.Equal(value, box.Text);
        Assert.True(box.IsReadOnly);
        Assert.Equal("Value", CaptureLabel());
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Equal(transcriptCount, runspace.TranscriptBlocks.Count);
        Assert.Equal("unchanged clipboard", await clipboard.TryGetTextAsync());
        var popup = TopLevel.GetTopLevel(box)!;
        popup.KeyTextInput("must not change the value");
        Assert.Equal(value, box.Text);
        if (Environment.GetEnvironmentVariable("PSA_WATCH_VALUE_ARTIFACT_ROOT") is { Length: > 0 } root)
        {
            await UiTestHost.CaptureAsync(window, "debugger-watch-value-workbench.png", root);
            if (!ReferenceEquals(popup, window))
            {
                await UiTestHost.CaptureAsync(popup, "debugger-watch-value-popup.png", root);
            }
        }
        Press(popup, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && grid.IsKeyboardFocusWithin);

        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal(value, (await FocusedCaptureAsync()).Text);
        runspace.SelectedWatchEntry = manual;
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && ReferenceEquals(grid.SelectedItem, manual));
        Assert.True(grid.Focus());
        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.False(flyout.IsOpen);
        var manualMenu = await OpenMenuAsync(grid, "WatchRowActionsButton", manual, window);
        Assert.False(FindAction(manualMenu, "ViewWatchValueAction").IsEffectivelyEnabled);
        manualMenu.Hide();

        var menu = await OpenMenuAsync(pins, "PinnedWatchActionsButton", captured, window);
        var action = FindAction(menu, "ViewWatchValueAction");
        ClickMenu(action);
        Assert.Equal(value, (await FocusedCaptureAsync()).Text);
        Assert.Same(manual, runspace.SelectedWatchEntry);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && !ReferenceEquals(vm.SelectedRunspace, runspace));
        vm.SelectedRunspace = runspace;
        action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.False(flyout.IsOpen);

        await UiTestHost.WaitForAsync(() => ReferenceEquals(grid.ItemsSource, runspace.WatchEntries) &&
            ReferenceEquals(pins.ItemsSource, runspace.PinnedWatchEntries) && pins.ContainerFromIndex(0) is ListBoxItem);
        pin = Assert.IsType<ListBoxItem>(pins.ContainerFromIndex(0));
        pin.BringIntoView();
        await UiTestHost.WaitForAsync(() => pin.TranslatePoint(new Point(30, pin.Bounds.Height / 2), window) is { Y: > 0 } pt &&
            pt.Y < window.ClientSize.Height);
        var pinPoint = pin.TranslatePoint(new Point(30, pin.Bounds.Height / 2), window)!.Value;
        window.MouseDown(pinPoint, MouseButton.Left);
        window.MouseUp(pinPoint, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(pins.SelectedItem, captured) && pins.IsKeyboardFocusWithin);
        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal(value, (await FocusedCaptureAsync()).Text);
        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && !runspace.IsBusy && captured.IsStale);
        menu = await OpenMenuAsync(pins, "PinnedWatchActionsButton", captured, window);
        action = FindAction(menu, "ViewWatchValueAction");
        Assert.Equal("View Last Value", action.Header);
        ClickMenu(action);
        Assert.Equal(value, (await FocusedCaptureAsync()).Text);
        Assert.Equal("Last value", CaptureLabel());
        Assert.Equal("unchanged clipboard", await clipboard.TryGetTextAsync());
        runspace.IsDebuggerPinnedWatchesExpanded = false;
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen);

        async Task<TextBox> FocusedCaptureAsync()
        {
            var content = Assert.IsAssignableFrom<Control>(flyout.Content);
            var box = Assert.Single(content.GetLogicalDescendants().OfType<TextBox>());
            await UiTestHost.WaitForAsync(() => flyout.IsOpen && box.IsFocused);
            return box;
        }

        string? CaptureLabel() => Assert.IsAssignableFrom<Control>(flyout.Content).GetLogicalDescendants()
            .OfType<TextBlock>().Single(text => text.Name == "WatchValueCaption").Text;
    }

    [AvaloniaFact]
    public async Task WatchAndPinnedCardsCopyTheCapturedPreviewWithoutEvaluatingOrChangingSelection()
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
        var clipboard = window.Clipboard!;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        const string value = "North station: the pressure regulator is holding at 68.4; overnight inspection is complete.";
        document.Text = $"$signal = '{value}'\n$null = $signal\n$signal = 'Changed after resume'\n";

        foreach (var expression in new[] { "$signal", "$signal.ToUpperInvariant()" })
        {
            runspace.WatchExpressionInput = expression;
            await vm.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        }
        var captured = runspace.WatchEntries[0];
        var manual = runspace.WatchEntries[1];
        vm.TogglePinWatchEntryCommand.Execute(captured);
        editor.CaretOffset = document.Text.IndexOf("$null", StringComparison.Ordinal);
        Assert.True(editor.TextArea.Focus());
        Press(window, Key.F9, PhysicalKey.F9);
        await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(2));
        Press(window, Key.F5, PhysicalKey.F5);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && captured.EvaluationState == DebuggerWatchEvaluationState.Ready &&
            manual.EvaluationState == DebuggerWatchEvaluationState.ManualOnly);
        Assert.Equal(value, captured.DisplayValue);

        runspace.SelectedWatchEntry = captured;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(grid.SelectedItem, captured) && ReferenceEquals(pins.SelectedItem, captured));
        var stop = runspace.CurrentDebuggerStop;
        var transcriptCount = runspace.TranscriptBlocks.Count;
        Assert.True(grid.Focus());
        var focus = window.FocusManager!.GetFocusedElement();
        await clipboard.SetTextAsync("before copy");
        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control);
        Assert.Equal(value, await clipboard.TryGetTextAsync());
        Assert.Same(focus, window.FocusManager.GetFocusedElement());
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Same(captured, runspace.SelectedWatchEntry);

        runspace.SelectedWatchEntry = manual;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(grid.SelectedItem, manual) && pins.SelectedItem is null);
        Assert.True(grid.Focus());
        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control);
        Assert.Equal(value, await clipboard.TryGetTextAsync());
        Assert.Equal(DebuggerWatchEvaluationState.ManualOnly, manual.EvaluationState);

        var manualMenu = await OpenMenuAsync(grid, "WatchRowActionsButton", manual, window);
        Assert.False(FindAction(manualMenu, "CopyWatchValueAction").IsEffectivelyEnabled);
        ClickMenu(FindAction(manualMenu, "CopyWatchDetailsAction"));
        await UiTestHost.WaitForAsync(() => !manualMenu.IsOpen);
        Assert.Equal(string.Join(Environment.NewLine, "Expression: $signal.ToUpperInvariant()",
            "State: Manual only", "Source: Awaiting evaluation"), await clipboard.TryGetTextAsync());

        var pinMenu = await OpenMenuAsync(pins, "PinnedWatchActionsButton", captured, window);
        var copyDetails = FindAction(pinMenu, "CopyWatchDetailsAction");
        Assert.Equal("Copy Value", FindAction(pinMenu, "CopyWatchValueAction").Header);
        ClickMenu(copyDetails);
        await UiTestHost.WaitForAsync(() => !pinMenu.IsOpen);
        Assert.Equal(Details("Value"), await clipboard.TryGetTextAsync());
        Assert.Same(manual, runspace.SelectedWatchEntry);
        Assert.Same(stop, runspace.CurrentDebuggerStop);
        Assert.Equal(transcriptCount, runspace.TranscriptBlocks.Count);

        await OpenMenuAsync(pins, "PinnedWatchActionsButton", captured, window);
        await clipboard.SetTextAsync("clipboard before resume");
        await vm.ContinueDebugCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !pinMenu.IsOpen && !runspace.IsBusy && !runspace.IsDebuggerStopped && captured.IsStale);
        copyDetails.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal("clipboard before resume", await clipboard.TryGetTextAsync());

        runspace.SelectedWatchEntry = captured;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(pins.SelectedItem, captured) && pins.ContainerFromIndex(0) is ListBoxItem);
        Assert.True(Assert.IsType<ListBoxItem>(pins.ContainerFromIndex(0)).Focus(NavigationMethod.Tab));
        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal(Details("Last value"), await clipboard.TryGetTextAsync());

        pinMenu = await OpenMenuAsync(pins, "PinnedWatchActionsButton", captured, window);
        var lastValue = FindAction(pinMenu, "CopyWatchValueAction");
        Assert.Equal("Copy Last Value", lastValue.Header);
        var popup = TopLevel.GetTopLevel(lastValue)!;
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "debugger-watch-copy-narrow.png", shell.ContentRoot)));
        if (!ReferenceEquals(popup, window))
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(popup, "debugger-watch-copy-menu.png", shell.ContentRoot)));
        }
        ClickMenu(lastValue);
        await UiTestHost.WaitForAsync(() => !pinMenu.IsOpen);
        Assert.Equal(value, await clipboard.TryGetTextAsync());

        var normalMenu = await OpenMenuAsync(grid, "WatchRowActionsButton", captured, window);
        var retired = FindAction(normalMenu, "CopyWatchDetailsAction");
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        Assert.NotSame(runspace, vm.SelectedRunspace);
        await UiTestHost.WaitForAsync(() => !normalMenu.IsOpen);
        vm.SelectedRunspace = runspace;
        retired.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(value, await clipboard.TryGetTextAsync());

        string Details(string label) => string.Join(Environment.NewLine, "Expression: $signal",
            $"State: {captured.StateText}", $"Source: {captured.SourceText}", $"Type: {captured.TypeName}", $"{label}: {value}");
    }

    private static async Task<MenuFlyout> OpenMenuAsync(Control list, string buttonName, DebuggerWatchEntryViewModel entry, Window window)
    {
        await UiTestHost.WaitForAsync(() => FindRowButton(list, buttonName, entry) is { Bounds.Width: > 0, IsEffectivelyVisible: true });
        var button = FindRowButton(list, buttonName, entry)!;
        button.BringIntoView();
        Assert.True(button.Focus(NavigationMethod.Tab));
        Press(window, Key.Enter, PhysicalKey.Enter);
        var menu = Assert.IsType<MenuFlyout>(button.Flyout);
        await UiTestHost.WaitForAsync(() => menu.IsOpen && menu.Items.OfType<MenuItem>().First().Bounds.Width > 0);
        return menu;
    }

    private static Button? FindRowButton(Control list, string buttonName, DebuggerWatchEntryViewModel entry) =>
        list.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
            button.Name == buttonName && ReferenceEquals(button.DataContext, entry));

    private static MenuItem FindAction(MenuFlyout menu, string name) =>
        Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == name);

    private static void ClickMenu(MenuItem item)
    {
        var popup = TopLevel.GetTopLevel(item)!;
        var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)!.Value;
        popup.MouseDown(point, MouseButton.Left);
        popup.MouseUp(point, MouseButton.Left);
    }

    private static void Press(TopLevel window, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physicalKey, null);
        window.KeyRelease(key, modifiers, physicalKey, null);
    }
}
