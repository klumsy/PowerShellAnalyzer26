using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkbenchSplittersUiTests
{
    [AvaloniaFact]
    public async Task PointerResizeFitsBothPanesAndRestoresTheirWidthsAfterWindowAndVisibilityChanges()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var sidebar = UiTestHost.FindRequiredDescendant<WorkbenchSidebarView>(window, "WorkbenchSidebar");
        var inspector = UiTestHost.FindRequiredDescendant<Border>(window, "InspectorPane");
        var leftGrip = UiTestHost.FindRequiredDescendant<GridSplitter>(window, "SidebarSplitter");
        var rightGrip = UiTestHost.FindRequiredDescendant<GridSplitter>(window, "InspectorSplitter");
        var center = Assert.IsType<Grid>(UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(window).GetVisualParent());

        await DragAsync(window, leftGrip, new Vector(124, 0));
        await UiTestHost.WaitForAsync(() => Near(sidebar.Bounds.Width, 360) && Near(inspector.Bounds.Width, 240));
        await DragAsync(window, rightGrip, new Vector(-160, 0));
        await UiTestHost.WaitForAsync(() => Near(sidebar.Bounds.Width, 360) && Near(inspector.Bounds.Width, 400));

        await Dispatcher.UIThread.InvokeAsync(() => window.Width = 800);
        await UiTestHost.WaitForAsync(() => sidebar.Bounds.Width is > 180 and < 360 &&
            inspector.Bounds.Width is > 220 and < 400 && Near(center.Bounds.Width, 280));
        AssertAdjacent(window, sidebar, leftGrip, center, rightGrip, inspector);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workbench-fitted-panes.png", shell.ContentRoot)));

        // A drag farther into the center clamp must not replace the saved wide width.
        await DragAsync(window, rightGrip, new Vector(-80, 0));
        await Dispatcher.UIThread.InvokeAsync(() => shell.ViewModel.IsFileExplorerVisible = false);
        await UiTestHost.WaitForAsync(() => !sidebar.IsEffectivelyVisible && !leftGrip.IsEffectivelyVisible &&
            Near(inspector.Bounds.Width, 400) && center.Bounds.Width > 300);
        await Dispatcher.UIThread.InvokeAsync(() => shell.ViewModel.IsFileExplorerVisible = true);
        await UiTestHost.WaitForAsync(() => sidebar.IsEffectivelyVisible && Near(center.Bounds.Width, 280));

        await Dispatcher.UIThread.InvokeAsync(() => window.Width = 1440);
        await UiTestHost.WaitForAsync(() => Near(sidebar.Bounds.Width, 360) && Near(inspector.Bounds.Width, 400));
        AssertAdjacent(window, sidebar, leftGrip, center, rightGrip, inspector);

        await Dispatcher.UIThread.InvokeAsync(() => window.Width = 800);
        await UiTestHost.WaitForAsync(() => Near(center.Bounds.Width, 280));
        var adjustedSidebarWidth = sidebar.Bounds.Width - 12;
        var fittedInspectorWidth = inspector.Bounds.Width;
        await DragAsync(window, leftGrip, new Vector(-12, 0));
        await UiTestHost.WaitForAsync(() => Near(sidebar.Bounds.Width, adjustedSidebarWidth) &&
            Near(inspector.Bounds.Width, fittedInspectorWidth) && Near(center.Bounds.Width, 292));
        await Dispatcher.UIThread.InvokeAsync(() => window.Width = 1440);
        await UiTestHost.WaitForAsync(() => Near(sidebar.Bounds.Width, adjustedSidebarWidth) && Near(inspector.Bounds.Width, 400));
    }

    [AvaloniaFact]
    public async Task PointerAndKeyboardResizeLeaveRoomForTheCenterAndKeepTheOppositePaneFixed()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var sidebar = UiTestHost.FindRequiredDescendant<WorkbenchSidebarView>(window);
        var inspector = UiTestHost.FindRequiredDescendant<Border>(window, "InspectorPane");
        var leftGrip = UiTestHost.FindRequiredDescendant<GridSplitter>(window, "SidebarSplitter");
        var center = Assert.IsType<Grid>(UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(window).GetVisualParent());

        await DragAsync(window, leftGrip, new Vector(1000, 0));
        await UiTestHost.WaitForAsync(() => Near(center.Bounds.Width, 280) && Near(inspector.Bounds.Width, 240));
        await DragAsync(window, leftGrip, new Vector(-1000, 0));
        await UiTestHost.WaitForAsync(() => Near(sidebar.Bounds.Width, 180) && Near(inspector.Bounds.Width, 240));

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Assert.True(leftGrip.Focus());
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        });
        await UiTestHost.WaitForAsync(() => sidebar.Bounds.Width > 180);
        var keyboardWidth = sidebar.Bounds.Width;
        await Dispatcher.UIThread.InvokeAsync(() => shell.ViewModel.IsFileExplorerVisible = false);
        await UiTestHost.WaitForAsync(() => !sidebar.IsEffectivelyVisible);
        await Dispatcher.UIThread.InvokeAsync(() => shell.ViewModel.IsFileExplorerVisible = true);
        await UiTestHost.WaitForAsync(() => sidebar.IsEffectivelyVisible && Near(sidebar.Bounds.Width, keyboardWidth));
    }

    [AvaloniaFact]
    public async Task VerticalSplitterClampsAtBothDocumentAndRunspaceMinima()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(window);
        var editor = UiTestHost.FindRequiredDescendant<DocumentAreaView>(window);
        var grip = UiTestHost.FindRequiredDescendant<GridSplitter>(window, "EditorSplitter");
        var reset = UiTestHost.FindRequiredDescendant<Button>(window, "ResetLayoutToolbarButton");
        var defaultRunspaceHeight = runspace.Bounds.Height;

        await DragAsync(window, grip, new Vector(0, 600));
        await UiTestHost.WaitForAsync(() => Near(editor.Bounds.Height, 220));
        await DragAsync(window, grip, new Vector(0, -600));
        await UiTestHost.WaitForAsync(() => Near(runspace.Bounds.Height, 240));
        var runspaceBottom = runspace.TranslatePoint(new Point(0, runspace.Bounds.Height), window)!.Value.Y;
        var editorTop = editor.TranslatePoint(default, window)!.Value.Y;
        Assert.True(Near(editorTop - runspaceBottom, grip.Bounds.Height));
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var point = reset.TranslatePoint(new Point(reset.Bounds.Width / 2, reset.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        });
        await UiTestHost.WaitForAsync(() => Near(runspace.Bounds.Height, defaultRunspaceHeight));
    }

    private static Task DragAsync(Window window, GridSplitter splitter, Vector delta) =>
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            var center = new Point(splitter.Bounds.Width / 2, splitter.Bounds.Height / 2);
            var from = splitter.TranslatePoint(center, window)!.Value;
            var to = from + delta;
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(from + delta / 2, RawInputModifiers.LeftMouseButton);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            window.MouseUp(to, MouseButton.Left);
        }).GetTask();

    private static bool Near(double actual, double expected) => Math.Abs(actual - expected) <= 1d;

    private static void AssertAdjacent(Window window, params Control[] panes)
    {
        for (var i = 1; i < panes.Length; i++)
        {
            var preceding = panes[i - 1];
            var right = preceding.TranslatePoint(new Point(preceding.Bounds.Width, 0), window)!.Value.X;
            var left = panes[i].TranslatePoint(default, window)!.Value.X;
            Assert.InRange(left - right, -1, 1);
        }
    }
}
