using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using SkiaSharp;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkbenchSplittersUiTests
{
    [AvaloniaFact]
    public async Task WorkbenchAndProviderGripsStayInsideTheirTracksAndShellEdgesAreQuietWhenIdle()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        await UiTestHost.CaptureAsync(window, "workbench-idle-command-edges.png", shell.ContentRoot);
        var provider = await ShowProviderSplitterAsync(shell);
        var splitters = new[]
        {
            (UiTestHost.FindRequiredDescendant<GridSplitter>(window, "SidebarSplitter"), 4d, "Resize sidebar", true),
            (UiTestHost.FindRequiredDescendant<GridSplitter>(window, "InspectorSplitter"), 4d, "Resize inspector", true),
            (UiTestHost.FindRequiredDescendant<GridSplitter>(window, "EditorSplitter"), 4d, "Resize runspace and editor", false),
            (provider, 6d, "Resize provider tree and details", false)
        };
        var path = await UiTestHost.CaptureAsync(window, "workbench-idle-dividers.png", shell.ContentRoot);
        using var image = SKBitmap.Decode(path);
        Assert.NotNull(image);

        foreach (var (splitter, thickness, label, quietWhenIdle) in splitters)
        {
            var track = Track(splitter);
            var grip = Grip(splitter);
            var horizontal = splitter.ResizeDirection == GridResizeDirection.Rows;
            Assert.Equal(label, AutomationProperties.GetName(splitter));
            Assert.Equal(thickness, horizontal ? splitter.Bounds.Height : splitter.Bounds.Width);
            Assert.Equal(splitter.Bounds.Size, track.Bounds.Size);
            Assert.Equal(horizontal ? new Size(26, 2) : new Size(2, 26), grip.Bounds.Size);
            Assert.True(Near(grip.Bounds.Center.X, track.Bounds.Width / 2));
            Assert.True(Near(grip.Bounds.Center.Y, track.Bounds.Height / 2));
            Assert.False(grip.IsHitTestVisible);

            var center = CenterInWindow(track, window);
            var offGrip = center + (horizontal ? new Vector(22, 0) : new Vector(0, 22));
            var offGripColor = PixelAt(image, offGrip);
            if (quietWhenIdle)
            {
                Assert.Equal(0, grip.Opacity);
                Assert.Equal(offGripColor, PixelAt(image, center));
                window.MouseMove(offGrip);
                Assert.True(splitter.IsPointerOver);
                Assert.Equal(1, grip.Opacity);
                window.MouseMove(new Point(20, 20));
                Assert.Equal(0, grip.Opacity);

                Assert.True(splitter.Focus(NavigationMethod.Tab));
                Assert.Equal(1, grip.Opacity);
                var focusedPath = await UiTestHost.CaptureAsync(window, $"workbench-{splitter.Name}-focused.png", shell.ContentRoot);
                using var focusedImage = SKBitmap.Decode(focusedPath);
                Assert.Equal(BrushColor(grip.Background), PixelAt(focusedImage, center));
                Assert.True(UiTestHost.FindRequiredDescendant<Button>(window, "ResetLayoutToolbarButton").Focus());
                Assert.Equal(0, grip.Opacity);
            }
            else
            {
                var gripColor = BrushColor(grip.Background);
                Assert.Equal(gripColor, PixelAt(image, center));
                Assert.NotEqual(gripColor, offGripColor);
            }
        }
    }

    [AvaloniaFact]
    public async Task HoverFocusAndCapturedDragGiveDistinctFeedbackWithoutResizingTheTrack()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var splitter = UiTestHost.FindRequiredDescendant<GridSplitter>(window, "EditorSplitter");
        var track = Track(splitter);
        var grip = Grip(splitter);
        var size = track.Bounds.Size;
        var idle = ReadColors();
        var point = CenterInWindow(track, window);
        var away = point + new Vector(0, 80);

        window.MouseMove(point);
        Assert.True(splitter.IsPointerOver);
        var hover = ReadColors();
        Assert.NotEqual(idle, hover);
        window.MouseMove(away);
        Assert.False(splitter.IsPointerOver);
        Assert.Equal(idle, ReadColors());

        Assert.True(splitter.Focus(NavigationMethod.Tab));
        var focus = ReadColors();
        Assert.DoesNotContain(focus, new[] { idle, hover });
        var runspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(window);
        var before = runspace.Bounds.Height;
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        window.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        await UiTestHost.WaitForAsync(() => Near(runspace.Bounds.Height, before + splitter.KeyboardIncrement));

        // Start off-center to exercise the track as well as the visible grip's hit area.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        point = CenterInWindow(track, window) + new Vector(40, 0);
        window.MouseMove(point);
        Assert.True(splitter.IsPointerOver, $"Point {point}; hit {window.InputHitTest(point)}.");
        window.MouseDown(point, MouseButton.Left);
        var drag = ReadColors();
        Assert.DoesNotContain(drag, new[] { idle, hover, focus });
        var to = new Point(100, point.Y + 25); // End over the sidebar, outside the horizontal splitter.
        window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        await UiTestHost.WaitForAsync(() => Near(runspace.Bounds.Height, before + splitter.KeyboardIncrement + 25));
        Assert.Equal(drag, ReadColors());
        Assert.Equal(size, track.Bounds.Size);
        var path = await UiTestHost.CaptureAsync(window, "workbench-splitter-drag.png", shell.ContentRoot);
        using var image = SKBitmap.Decode(path);
        Assert.NotNull(image);
        var dragCenter = CenterInWindow(track, window);
        Assert.Equal(drag.Grip, PixelAt(image, dragCenter));
        Assert.Equal(drag.Track, PixelAt(image, dragCenter + new Vector(22, 0)));
        window.MouseUp(to, MouseButton.Left);
        window.MouseMove(away);
        Assert.Equal(focus, ReadColors());
        Assert.True(UiTestHost.FindRequiredDescendant<Button>(window, "ResetLayoutToolbarButton").Focus());
        Assert.Equal(idle, ReadColors());

        (SKColor Track, SKColor Grip) ReadColors() => (BrushColor(track.Background), BrushColor(grip.Background));
    }

    [AvaloniaFact]
    public async Task ProviderGripResizesBothPanesAndKeepsTheirExistingMinima()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 800;
        var splitter = await ShowProviderSplitterAsync(shell);
        var pane = UiTestHost.FindRequiredDescendant<Grid>(window, "ProviderExplorerPane");
        var tree = UiTestHost.FindRequiredDescendant<TreeDataGrid>(pane, "ProviderTreeGrid");
        var details = UiTestHost.FindRequiredDescendant<Grid>(pane, "ProviderDetailsPane");
        var before = tree.Bounds.Width;
        var beforeDetails = details.Bounds.Width;

        await DragAsync(window, splitter, new Vector(15, 0));
        await UiTestHost.WaitForAsync(() => Near(tree.Bounds.Width, before + 15) &&
            Near(details.Bounds.Width, beforeDetails - 15));

        await DragAsync(window, splitter, new Vector(-600, 0));
        await UiTestHost.WaitForAsync(() => Near(tree.Bounds.Width, 100));
        Assert.True(splitter.Focus());
        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        window.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        await UiTestHost.WaitForAsync(() => Near(tree.Bounds.Width, 100 + splitter.KeyboardIncrement));

        await DragAsync(window, splitter, new Vector(600, 0));
        await UiTestHost.WaitForAsync(() => Near(pane.ColumnDefinitions[2].ActualWidth, 120));
        Assert.Equal(6, splitter.Bounds.Width);
        Assert.True(Near(tree.Bounds.Right, splitter.Bounds.Left));
        Assert.True(Near(splitter.Bounds.Right + details.Margin.Left, details.Bounds.Left));
        Assert.True(Near(details.Bounds.Right, pane.Bounds.Width));
    }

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
            var from = CenterInWindow(splitter, window);
            var to = from + delta;
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(from + delta / 2, RawInputModifiers.LeftMouseButton);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            window.MouseUp(to, MouseButton.Left);
        }).GetTask();

    private static async Task<GridSplitter> ShowProviderSplitterAsync(UiShellHandle shell)
    {
        var runspace = shell.ViewModel.SelectedRunspace!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0 &&
            shell.Window.GetVisualDescendants().OfType<GridSplitter>()
                .Any(splitter => splitter is { Name: "ProviderExplorerSplitter", IsEffectivelyVisible: true } &&
                    splitter.Bounds.Height > 0));
        return UiTestHost.FindRequiredDescendant<GridSplitter>(shell.Window, "ProviderExplorerSplitter");
    }

    private static Grid Track(GridSplitter splitter) => UiTestHost.FindRequiredDescendant<Grid>(splitter, "SplitterTrack");

    private static Border Grip(GridSplitter splitter) => UiTestHost.FindRequiredDescendant<Border>(splitter, "SplitterGrip");

    private static Point CenterInWindow(Control control, Window window) =>
        control.TranslatePoint(new Rect(control.Bounds.Size).Center, window)!.Value;

    private static SKColor BrushColor(IBrush? brush)
    {
        var color = Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
        return new SKColor(color.R, color.G, color.B, color.A);
    }

    private static SKColor PixelAt(SKBitmap image, Point point) => image.GetPixel((int)point.X, (int)point.Y);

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
