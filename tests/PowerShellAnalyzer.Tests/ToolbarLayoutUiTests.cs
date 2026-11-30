using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PowerShellAnalyzer.Tests;

public sealed class ToolbarLayoutUiTests
{
    [AvaloniaTheory]
    [InlineData(700, 700)]
    [InlineData(800, 700)]
    [InlineData(1440, 960)]
    public async Task ToolbarFitsAllActionsWithAndWithoutSidePanes(int width, int height)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var toolbar = window.FindControl<Border>("MainToolbar")!;
        var actions = window.FindControl<ScrollViewer>("MainToolbarActions")!;
        var newRunspace = window.FindControl<Button>("NewRunspaceToolbarButton")!;
        var root = window.FindControl<Grid>("RootWorkbenchGrid")!;
        var center = window.FindControl<Grid>("CenterWorkbenchGrid")!;
        Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.Width = width;
            window.Height = height;
        });
        await UiTestHost.WaitForAsync(() => Math.Abs(toolbar.Bounds.Width - width) < 1 &&
                                           actions.Viewport.Width > 0 && actions.Extent.Width > 0);

        var buttons = actions.GetVisualDescendants().OfType<Button>()
            .Where(button => button.Classes.Contains("toolbar-action"))
            .ToArray();
        Assert.Equal(17, buttons.Length);
        Assert.Equal(width >= 780, window.FindControl<TextBlock>("RunScriptToolbarLabel")!.IsEffectivelyVisible);
        Assert.Equal(width >= 780, window.FindControl<TextBlock>("DebugToolbarLabel")!.IsEffectivelyVisible);
        Assert.True(actions.Extent.Width <= actions.Viewport.Width + 1,
            $"Toolbar actions need {actions.Extent.Width}px but have {actions.Viewport.Width}px.");
        Assert.True(toolbar.Bounds.Height <= 36);

        var runspaceLeft = newRunspace.TranslatePoint(default, toolbar)!.Value.X;
        foreach (var button in buttons)
        {
            AssertNamedIconButton(button);
            AssertInside(button, toolbar);
            Assert.True(button.TranslatePoint(default, toolbar)!.Value.X + button.Bounds.Width <= runspaceLeft);
        }

        AssertNamedIconButton(newRunspace);
        AssertInside(newRunspace, toolbar);
        var screenshot = await UiTestHost.CaptureAsync(window, $"workbench-toolbar-{width}.png", shell.ContentRoot);
        Assert.True(File.Exists(screenshot));

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            shell.ViewModel.IsFileExplorerVisible = false;
            shell.ViewModel.IsPropertyPaneVisible = false;
        });
        await UiTestHost.WaitForAsync(() => center.Bounds.Width == root.Bounds.Width);
        Assert.Equal(0, center.TranslatePoint(default, root)!.Value.X);
        foreach (var button in buttons)
        {
            Assert.True(button.IsEffectivelyVisible);
            AssertInside(button, toolbar);
        }
    }

    [AvaloniaFact]
    public async Task KeyboardActivatesNewRunspaceToolbarButton()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var newRunspace = shell.Window.FindControl<Button>("NewRunspaceToolbarButton")!;
        await UiTestHost.WaitForAsync(() => newRunspace.IsEffectivelyEnabled);
        await Dispatcher.UIThread.InvokeAsync(() => Assert.True(newRunspace.Focus()));
        shell.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => shell.ViewModel.Runspaces.Count == 2);
        Assert.Same(shell.ViewModel.Runspaces[1], shell.ViewModel.SelectedRunspace);
    }

    [AvaloniaFact]
    public async Task SidePaneColumnMinimumsDoNotReserveSpaceWhenCollapsed()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var columns = window.FindControl<Grid>("RootWorkbenchGrid")!.ColumnDefinitions;
        var sidebar = columns[Grid.GetColumn(window.FindControl<Control>("WorkbenchSidebar")!)];
        var inspector = columns[Grid.GetColumn(window.FindControl<Border>("InspectorPane")!)];
        Assert.Equal(180d, sidebar.MinWidth);
        Assert.Equal(220d, inspector.MinWidth);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            shell.ViewModel.ToggleFileExplorerCommand.Execute(null);
            shell.ViewModel.TogglePropertyPaneCommand.Execute(null);
        });
        Assert.Equal(0d, sidebar.MinWidth);
        Assert.Equal(0d, inspector.MinWidth);
        await UiTestHost.WaitForAsync(() => sidebar.ActualWidth == 0d && inspector.ActualWidth == 0d);
    }

    private static void AssertNamedIconButton(Button button)
    {
        Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)));
        Assert.IsType<string>(ToolTip.GetTip(button));
        Assert.NotNull(Assert.Single(button.GetVisualDescendants().OfType<PathIcon>()).Data);
    }

    private static void AssertInside(Control item, Control container)
    {
        var origin = item.TranslatePoint(new Point(), container)!.Value;
        Assert.InRange(origin.X, -0.5, container.Bounds.Width);
        Assert.InRange(origin.Y, -0.5, container.Bounds.Height);
        Assert.True(origin.X + item.Bounds.Width <= container.Bounds.Width + 0.5);
        Assert.True(origin.Y + item.Bounds.Height <= container.Bounds.Height + 0.5);
    }
}
