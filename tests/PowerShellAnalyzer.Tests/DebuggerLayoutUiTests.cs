using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerLayoutUiTests
{
    [AvaloniaFact]
    public async Task F10StepsOverAndShiftF5ClearsTheStoppedEditor()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var path = TestPaths.GetFixturePath("step-debug-script.ps1");
        await shell.ViewModel.OpenDocumentFromPathAsync(path);
        var document = shell.ViewModel.SelectedDocument!;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var view = shell.Window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        Assert.Equal(path, document.SourcePath);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            shell.Window.SetInspectorPaneWidth(220);
            shell.Window.Width = 900;
            shell.Window.Height = 700;
            document.CaretLine = 7;
            document.CaretColumn = 1;
            document.CaretOffset = document.Text.LastIndexOf("Invoke-Inner", StringComparison.Ordinal);
            shell.Window.Focus();
        });

        shell.Window.KeyPress(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
        await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(7));
        shell.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 7);
        await Dispatcher.UIThread.InvokeAsync(() =>
            shell.Window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));

        shell.Window.KeyPress(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 8 && view.IsEffectivelyVisible);
        var debuggerBanner = UiTestHost.FindRequiredDescendant<Border>(shell.Window, "EditorDebugBanner");
        var editorSurface = UiTestHost.FindRequiredDescendant<Border>(shell.Window, "EditorSurface");
        var statusBar = shell.Window.FindControl<Border>("MainStatusBar")!;
        await UiTestHost.WaitForAsync(() => debuggerBanner.IsEffectivelyVisible && debuggerBanner.Bounds.Height > 0);
        var bannerBottom = debuggerBanner.TranslatePoint(default, shell.Window)!.Value.Y + debuggerBanner.Bounds.Height;
        var editorTop = editorSurface.TranslatePoint(default, shell.Window)!.Value.Y;
        var statusTop = statusBar.TranslatePoint(default, shell.Window)!.Value.Y;
        Assert.InRange(bannerBottom, 0, editorTop);
        Assert.InRange(editorSurface.Bounds.Height, 100, statusTop - editorTop + 1);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-step-over-220.png", shell.ContentRoot)));

        shell.Window.KeyPress(Key.F5, RawInputModifiers.Shift, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !runspace.IsDebuggerStopped && document.CurrentExecutionLine is null);
    }

    [AvaloniaFact]
    public async Task DebuggerActionsFitNarrowPaneAndWatchMetadataReflowsOnResize()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var inspector = shell.Window.FindControl<Border>("InspectorPane")!;
        var view = shell.Window.FindControl<DebuggerToolView>("InspectorDebuggerView")!;
        var input = view.FindControl<TextBox>("WatchExpressionInputBox")!;
        var grid = view.FindControl<DataGrid>("WatchList")!;
        var pinnedList = view.FindControl<ListBox>("PinnedWatchList")!;
        var scroll = view.FindControl<ScrollViewer>("DebuggerDetailsScrollViewer")!;
        var entry = new DebuggerWatchEntryViewModel("$" + new string('a', 120))
        {
            DisplayValue = new string('v', 160),
            TypeName = "System.Collections.Generic.Dictionary[System.String,System.Object]",
            EvaluationState = DebuggerWatchEvaluationState.Ready,
            EvaluationSource = DebuggerWatchEvaluationSource.LiveRunspace
        };
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            runspace.WatchEntries.Add(entry);
            shell.ViewModel.TogglePinWatchEntryCommand.Execute(entry);
            shell.ViewModel.EditWatchEntryCommand.Execute(entry);
            shell.Window.FindControl<ToggleButton>("InspectorDebuggerModeButton")!
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });

        foreach (var width in new[] { 240, 220, 620, 220 })
        {
            await Dispatcher.UIThread.InvokeAsync(() => shell.Window.SetInspectorPaneWidth(width));
            await UiTestHost.WaitForAsync(() =>
                Math.Abs(inspector.Bounds.Width - width) <= 1 &&
                view.IsVisible &&
                input.Bounds.Width > 0 &&
                grid.GetVisualDescendants().OfType<Button>().Any(button =>
                    button.Name == "WatchRowActionsButton" && button.Bounds.Width > 0) &&
                pinnedList.GetVisualDescendants().OfType<Button>().Any(button =>
                    button.Name == "PinnedWatchActionsButton" && button.Bounds.Width > 0));

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Assert.True(scroll.Extent.Width <= scroll.Viewport.Width + 1);
                Assert.True(input.Bounds.Width >= Math.Min(170, view.Bounds.Width - 32));
                Assert.Equal("Watch expression", AutomationProperties.GetName(input));
                AssertToolbarFits(view.FindControl<WrapPanel>("DebugActionBar")!, 4);
                AssertToolbarFits(view.FindControl<WrapPanel>("WatchActionBar")!, 4);
                var pinnedAction = UiTestHost.FindRequiredDescendant<Button>(pinnedList, "PinnedWatchActionsButton");
                AssertFits(pinnedAction, pinnedList);
                Assert.Equal($"Pinned watch actions for {entry.Expression}", AutomationProperties.GetName(pinnedAction));
                Assert.Equal(width == 620 ? 7 : 3, grid.Columns.Count(column => column.IsVisible));
                Assert.Same(entry, grid.SelectedItem);
                var rowButton = UiTestHost.FindRequiredDescendant<Button>(grid, "WatchRowActionsButton");
                AssertFits(rowButton, grid);
                Assert.Equal($"Actions for {entry.Expression}", AutomationProperties.GetName(rowButton));
            });
        }

        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "debugger-layout-220.png", shell.ContentRoot)));

        var actions = UiTestHost.FindRequiredDescendant<Button>(grid, "WatchRowActionsButton");
        var flyout = Assert.IsType<MenuFlyout>(actions.Flyout);
        await Dispatcher.UIThread.InvokeAsync(() => Assert.True(actions.Focus()));
        shell.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => flyout.IsOpen);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var items = flyout.Items.OfType<MenuItem>().ToArray();
            Assert.Equal(new[] { "Unpin Watch", "Refresh Watch", "Edit Watch", "Disable Watch", "View Value", "Value History...", "Copy Value", "Copy Watch Details", "Remove Watch" },
                items.Select(item => Assert.IsType<string>(item.Header)));
            Assert.False(Assert.Single(items, item => item.Name == "WatchHistoryAction").IsEffectivelyEnabled);
            Assert.Equal(2, flyout.Items.OfType<Separator>().Count());
            Assert.All(items, item => Assert.Same(entry, item.CommandParameter));
            flyout.Hide();
        });
    }

    private static void AssertToolbarFits(WrapPanel panel, int expectedButtons)
    {
        var buttons = panel.Children.OfType<Button>().Where(button => button.IsEffectivelyVisible).ToArray();
        Assert.Equal(expectedButtons, buttons.Length);
        for (var index = 0; index < buttons.Length; index++)
        {
            var button = buttons[index];
            AssertFits(button, panel);
            Assert.True(button.Bounds.Width >= button.DesiredSize.Width - 1);
            Assert.True(button.Bounds.Bottom <= panel.Bounds.Height + 1);
            foreach (var other in buttons.Take(index))
            {
                Assert.False(button.Bounds.Intersects(other.Bounds));
            }
        }
    }

    private static void AssertFits(Control child, Control parent)
    {
        var origin = child.TranslatePoint(default, parent);
        Assert.NotNull(origin);
        Assert.True(child.Bounds.Width > 0);
        Assert.True(origin.Value.X >= -1 && origin.Value.X + child.Bounds.Width <= parent.Bounds.Width + 1,
            $"{child.Name ?? child.ToString()} does not fit: x={origin.Value.X}, width={child.Bounds.Width}, available={parent.Bounds.Width}.");
    }
}
