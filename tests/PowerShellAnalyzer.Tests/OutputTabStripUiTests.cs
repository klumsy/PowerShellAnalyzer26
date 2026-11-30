using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class OutputTabStripUiTests
{
    private static readonly string[] Labels = ["Console", "XML", "Results Explorer", "Provider Explorer", "Help", "HTML", "Chart"];

    [AvaloniaFact]
    public async Task ResizeKeepsOneRowAndRevealsFullActiveLabelWithoutStealingCommandFocus()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var tabs = new OutputTabs(window);
        var console = Find<Border>(window, "ConsoleSurface");
        var command = Find<TextBox>(window, "CommandBox");
        runspace.CommandText = "Get-Date -Date '2026-03-14' | Select-Object DayOfWeek, Year";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 1 && tabs.Reveals(RunspaceWorkspaceTab.Console));

        var normalHeight = tabs.Strip.Bounds.Height;
        AssertOneRow(tabs, normalHeight);
        Assert.False(tabs.Overflow.IsEffectivelyVisible);
        Assert.All(tabs.Headers, header => Assert.True(tabs.FitsInViewport(header) && header.Clip is null && header.IsHitTestVisible));
        AssertConsoleAlignment();
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "output-tabs-1440.png", shell.ContentRoot)));

        const string draft = "# preserve the command draft";
        command.Text = draft;
        Assert.True(command.Focus());
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Chart;
        await UiTestHost.WaitForAsync(() => tabs.Reveals(RunspaceWorkspaceTab.Chart));
        Assert.Equal(0, tabs.Viewport.Offset.X);

        window.Width = 800;
        await UiTestHost.WaitForAsync(() => window.Bounds.Width == 800 && tabs.Overflow.IsEffectivelyVisible && tabs.Reveals(RunspaceWorkspaceTab.Chart));
        Assert.True(command.IsFocused);
        Assert.False(tabs.FitsInViewport(tabs.Headers[0]));
        Assert.True(tabs.Viewport.Offset.X > 0);
        AssertOneRow(tabs, normalHeight);

        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
        await UiTestHost.WaitForAsync(() => tabs.Reveals(RunspaceWorkspaceTab.ProviderExplorer));
        Assert.True(command.IsFocused);
        Assert.Equal(draft, runspace.CommandText);
        Assert.Single(runspace.ResultRows);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "output-tabs-800.png", shell.ContentRoot)));

        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Console;
        await UiTestHost.WaitForAsync(() => tabs.Reveals(RunspaceWorkspaceTab.Console) && console.IsEffectivelyVisible);
        Assert.Equal(0, tabs.Viewport.Offset.X);
        AssertConsoleAlignment();

        // Widen just enough to fit the tabs, but not enough to fit both the tabs and More.
        Click(window, tabs.Overflow);
        var menu = await OpenMenuAsync(tabs);
        var fitWidth = Math.Ceiling(window.Bounds.Width + tabs.Viewport.Extent.Width - tabs.Strip.Bounds.Width) + 2;
        window.Width = fitWidth;
        await UiTestHost.WaitForAsync(() => window.Bounds.Width == fitWidth && !tabs.Overflow.IsEffectivelyVisible && !menu.IsOpen);
        Assert.True(tabs.Headers[0].IsFocused);
        Assert.Equal(0, tabs.Viewport.Offset.X);
        Assert.All(tabs.Headers, header => Assert.True(tabs.FitsInViewport(header) && header.Clip is null && header.IsHitTestVisible));

        void AssertConsoleAlignment()
        {
            var consoleBounds = Bounds(console, tabs.Control);
            var stripBounds = Bounds(tabs.Strip, tabs.Control);
            Assert.Equal(stripBounds.Left, consoleBounds.Left, 1);
            Assert.Equal(stripBounds.Right, consoleBounds.Right, 1);
            Assert.InRange(consoleBounds.Top - stripBounds.Bottom, 0, 2);
        }
    }

    [AvaloniaTheory]
    [InlineData(700)]
    [InlineData(800)]
    public async Task PointerArrowKeysAndKeyboardMenuReachEveryOutputViewAtNarrowWidth(int width)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var tabs = new OutputTabs(window);
        window.Width = width;
        await UiTestHost.WaitForAsync(() => window.Bounds.Width == width && tabs.Overflow.IsEffectivelyVisible && tabs.Reveals(RunspaceWorkspaceTab.Console));

        Click(window, tabs.Headers[(int)RunspaceWorkspaceTab.Xml]);
        Assert.Equal(RunspaceWorkspaceTab.Xml, runspace.SelectedWorkspaceTab);
        Assert.True(tabs.Headers[(int)RunspaceWorkspaceTab.Xml].IsFocused);
        for (var index = (int)RunspaceWorkspaceTab.Xml + 1; index < Labels.Length; index++)
        {
            Press(window, Key.Right, PhysicalKey.ArrowRight);
            await UiTestHost.WaitForAsync(() => tabs.Reveals((RunspaceWorkspaceTab)index));
            Assert.Equal((RunspaceWorkspaceTab)index, runspace.SelectedWorkspaceTab);
            Assert.True(tabs.Headers[index].IsFocused);
        }

        Press(window, Key.Left, PhysicalKey.ArrowLeft);
        await UiTestHost.WaitForAsync(() => tabs.Reveals(RunspaceWorkspaceTab.Html));
        Assert.True(tabs.Headers[(int)RunspaceWorkspaceTab.Html].IsFocused);
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.True(tabs.Overflow.IsFocused);
        Assert.Equal("More output views", AutomationProperties.GetName(tabs.Overflow));
        Press(window, Key.Enter, PhysicalKey.Enter);
        var menu = await OpenMenuAsync(tabs);
        var items = menu.Items.Cast<MenuItem>().ToArray();
        Assert.Equal(Labels, items.Select(item => Assert.IsType<string>(item.Header)));
        Assert.Same(items[(int)RunspaceWorkspaceTab.Html], Assert.Single(items, item => item.IsChecked));
        var popup = TopLevel.GetTopLevel(items[0])!;
        Assert.True(items[0].IsFocused, $"Initial focus: {popup.FocusManager?.GetFocusedElement()}.");
        Press(popup, Key.Down, PhysicalKey.ArrowDown);
        Assert.True(items[1].IsFocused, $"Focus after Down: {popup.FocusManager?.GetFocusedElement()}.");
        Press(popup, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !menu.IsOpen && tabs.Reveals(RunspaceWorkspaceTab.Xml));
        Assert.Equal(RunspaceWorkspaceTab.Xml, runspace.SelectedWorkspaceTab);

        Assert.False(tabs.FitsInViewport(tabs.Headers[^1]));
        Click(window, tabs.Overflow);
        await OpenMenuAsync(tabs);
        Assert.Equal(RunspaceWorkspaceTab.Xml, runspace.SelectedWorkspaceTab);
        Assert.Same(items[1], Assert.Single(items, item => item.IsChecked));
        Click(TopLevel.GetTopLevel(items[^1])!, items[^1]);
        await UiTestHost.WaitForAsync(() => !menu.IsOpen && tabs.Reveals(RunspaceWorkspaceTab.Chart));
        Assert.Equal(RunspaceWorkspaceTab.Chart, runspace.SelectedWorkspaceTab);
    }

    [AvaloniaFact]
    public async Task EdgeFragmentsDoNotTakePointerInputAndStillSupportMoreAndAutomation()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var tabs = new OutputTabs(window);
        await UiTestHost.WaitForAsync(() => tabs.Reveals(RunspaceWorkspaceTab.Console) &&
            runspace.ProviderItems.Count > 0 && runspace.TranscriptBlocks.Count > 0);
        Assert.All(tabs.Headers, tab => Assert.True(tabs.FitsInViewport(tab) && tab.Clip is null && tab.IsHitTestVisible));
        var height = tabs.Strip.Bounds.Height;
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "output-whole-headers-1440.png", shell.ContentRoot)));

        window.Width = 800;
        await UiTestHost.WaitForAsync(() => window.Bounds.Width == 800 && tabs.Overflow.IsEffectivelyVisible &&
            tabs.Reveals(RunspaceWorkspaceTab.Console) && IsMasked(tabs.FindFragment(leftEdge: false)));
        AssertOneRow(tabs, height);

        var menu = Assert.IsType<MenuFlyout>(tabs.Overflow.Flyout);
        var command = Find<TextBox>(window, "CommandBox");
        Assert.True(command.Focus());
        var right = tabs.FindFragment(leftEdge: false)!;
        AssertFragmentInert(right, RunspaceWorkspaceTab.Console);
        Assert.True(command.IsFocused);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "output-whole-headers-800-right.png", shell.ContentRoot)));

        var moreBounds = Bounds(tabs.Overflow, window);
        Click(window, new Point(moreBounds.Left + 2, moreBounds.Center.Y));
        await OpenMenuAsync(tabs);
        var last = menu.Items.Cast<MenuItem>().Last();
        Assert.Equal("Chart", last.Header);
        Click(TopLevel.GetTopLevel(last)!, last);
        await UiTestHost.WaitForAsync(() => !menu.IsOpen && tabs.Reveals(RunspaceWorkspaceTab.Chart) &&
            IsMasked(tabs.FindFragment(leftEdge: true)));
        var left = tabs.FindFragment(leftEdge: true)!;
        AssertFragmentInert(left, RunspaceWorkspaceTab.Chart);

        var peer = ControlAutomationPeer.CreatePeerForElement(left)!;
        Assert.NotNull(peer.GetParent());
        Assert.True(peer.IsKeyboardFocusable());
        Assert.IsAssignableFrom<ISelectionItemProvider>(peer).Select();
        var target = (RunspaceWorkspaceTab)Array.IndexOf(tabs.Headers, left);
        await UiTestHost.WaitForAsync(() => tabs.Reveals(target));
        Assert.Equal(target, runspace.SelectedWorkspaceTab);

        Assert.True(left.Focus(NavigationMethod.Tab));
        var focusAdorner = Assert.Single(AdornerLayer.GetAdornerLayer(left)!.Children, child =>
            AdornerLayer.GetAdornedElement(child) is { } adorned && (ReferenceEquals(adorned, left) || left.IsVisualAncestorOf(adorned)));
        await UiTestHost.WaitForAsync(() => focusAdorner.Clip is { Bounds.Width: > 0 });
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Chart;
        await UiTestHost.WaitForAsync(() => tabs.Reveals(RunspaceWorkspaceTab.Chart) && IsMasked(left) &&
            focusAdorner.Clip is { Bounds.Width: 0 });
        Assert.True(left.IsFocused);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "output-whole-headers-800-left.png", shell.ContentRoot)));

        void AssertFragmentInert(TabItem tab, RunspaceWorkspaceTab selected)
        {
            Assert.True(IsMasked(tab));
            Assert.True(tab.IsEffectivelyVisible && tab.Focusable);
            var fragment = Bounds(tab, window).Intersect(Bounds(tabs.Viewport, window));
            Assert.InRange(fragment.Width, 1, tab.Bounds.Width - 1);
            Click(window, fragment.Center);
            Click(window, fragment.Center, MouseButton.Right);
            Assert.False(tab.IsPointerOver);
            Assert.Equal(selected, runspace.SelectedWorkspaceTab);
            Assert.False(menu.IsOpen);
        }
    }

    [AvaloniaFact]
    public async Task HorizontalWheelOverMaskedHeaderUpdatesTheEdgesWithoutRevealingOrMovingFocus()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var tabs = new OutputTabs(window);
        window.Width = 800;
        await UiTestHost.WaitForAsync(() => window.Bounds.Width == 800 && tabs.Overflow.IsEffectivelyVisible &&
            IsMasked(tabs.FindFragment(leftEdge: false)));
        var initialFragment = tabs.FindFragment(leftEdge: false)!;
        var active = tabs.Headers[(int)RunspaceWorkspaceTab.Console];
        var command = Find<TextBox>(window, "CommandBox");
        Assert.True(command.Focus());
        var pointer = Bounds(initialFragment, window).Intersect(Bounds(tabs.Viewport, window)).Center;

        window.MouseWheel(pointer, new Vector(-0.5, 0));
        await UiTestHost.WaitForAsync(() => tabs.Viewport.Offset.X > 0 && ReferenceEquals(tabs.FindFragment(leftEdge: true), active));
        Assert.Null(active.Clip);
        Assert.True(active.IsHitTestVisible);
        Assert.True(command.IsFocused);
        var scrolled = tabs.Viewport.Offset.X;

        window.MouseWheel(pointer, new Vector(-1, 0));
        await UiTestHost.WaitForAsync(() => tabs.Viewport.Offset.X > scrolled && tabs.FitsInViewport(initialFragment) &&
            initialFragment.Clip is null && initialFragment.IsHitTestVisible);
        window.MouseWheel(pointer, new Vector(10, 0));
        await UiTestHost.WaitForAsync(() => tabs.Viewport.Offset.X == 0 && tabs.Reveals(RunspaceWorkspaceTab.Console) &&
            IsMasked(initialFragment));
        Assert.Equal(RunspaceWorkspaceTab.Console, runspace.SelectedWorkspaceTab);
        Assert.True(command.IsFocused);
    }

    [AvaloniaFact]
    public async Task SelectedOutputAndDockedInspectorStayWithTheirRunspace()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var first = Assert.Single(vm.Runspaces);
        var tabs = new OutputTabs(window);
        var dock = Find<Border>(window, "OutputPropertiesPane");
        var dockToggle = Find<ToggleButton>(window, "DockPropertiesButton");
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var host = Find<Grid>(window, "OutputPropertiesHost");
        var splitter = Find<GridSplitter>(window, "OutputPropertiesSplitter");
        window.Width = 800;
        first.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
        await UiTestHost.WaitForAsync(() => window.Bounds.Width == 800 && tabs.Reveals(RunspaceWorkspaceTab.ProviderExplorer));
        var originalViewportWidth = tabs.Viewport.Viewport.Width;
        Click(window, dockToggle);
        await UiTestHost.WaitForAsync(() => dock.IsEffectivelyVisible && tabs.Overflow.IsEffectivelyVisible &&
            tabs.Reveals(RunspaceWorkspaceTab.ProviderExplorer));
        Assert.Equal(originalViewportWidth, tabs.Viewport.Viewport.Width);
        AssertDocked();

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = vm.Runspaces[1];
        await UiTestHost.WaitForAsync(() => ReferenceEquals(vm.SelectedRunspace, second) && !dock.IsEffectivelyVisible &&
            tabs.Reveals(RunspaceWorkspaceTab.Console));
        Click(window, tabs.Overflow);
        var menu = await OpenMenuAsync(tabs);
        var results = Assert.IsType<MenuItem>(menu.Items[(int)RunspaceWorkspaceTab.ResultsExplorer]);
        Click(TopLevel.GetTopLevel(results)!, results);
        await UiTestHost.WaitForAsync(() => !menu.IsOpen && tabs.Reveals(RunspaceWorkspaceTab.ResultsExplorer));

        var command = Find<TextBox>(window, "CommandBox");
        Assert.True(command.Focus());
        vm.SelectedRunspace = first;
        await UiTestHost.WaitForAsync(() => dock.IsEffectivelyVisible && tabs.Reveals(RunspaceWorkspaceTab.ProviderExplorer));
        Assert.True(command.IsFocused);
        AssertDocked();
        vm.SelectedRunspace = second;
        await UiTestHost.WaitForAsync(() => !dock.IsEffectivelyVisible && tabs.Reveals(RunspaceWorkspaceTab.ResultsExplorer));
        Assert.True(command.IsFocused);
        Assert.Equal(RunspaceWorkspaceTab.ProviderExplorer, first.SelectedWorkspaceTab);
        Assert.Equal(RunspaceWorkspaceTab.ResultsExplorer, second.SelectedWorkspaceTab);

        void AssertDocked()
        {
            Assert.Same(inspector, Assert.Single(host.Children));
            Assert.True(Bounds(tabs.Strip, window).Right <= Bounds(splitter, window).Left);
            Assert.True(tabs.FitsInViewport(tabs.Headers[(int)RunspaceWorkspaceTab.ProviderExplorer]));
        }
    }

    private static void AssertOneRow(OutputTabs tabs, double expectedHeight)
    {
        Assert.InRange(tabs.Strip.Bounds.Height, 20, 28);
        Assert.Equal(expectedHeight, tabs.Strip.Bounds.Height);
        Assert.Equal(Labels, tabs.Headers.Select(tab => Assert.IsType<string>(tab.Header)));
        foreach (var header in tabs.Headers)
        {
            var bounds = Bounds(header, tabs.Viewport);
            Assert.InRange(bounds.Top, 0, 2);
            Assert.InRange(tabs.Viewport.Bounds.Height - bounds.Bottom, 0, 2);
        }
        Assert.All(tabs.Headers.Zip(tabs.Headers.Skip(1)), pair =>
            Assert.True(Bounds(pair.First, tabs.Viewport).Right <= Bounds(pair.Second, tabs.Viewport).Left));

        if (tabs.Overflow.IsEffectivelyVisible)
        {
            var button = Bounds(tabs.Overflow, tabs.Strip);
            Assert.InRange(button.Width, 32, 48);
            Assert.InRange(button.Height, 20, expectedHeight);
            Assert.Equal(tabs.Strip.Bounds.Width, button.Right, 1);
            Assert.Equal(Bounds(tabs.Viewport, tabs.Strip).Right, button.Left, 1);
        }
    }

    private static async Task<MenuFlyout> OpenMenuAsync(OutputTabs tabs)
    {
        var menu = Assert.IsType<MenuFlyout>(tabs.Overflow.Flyout);
        await UiTestHost.WaitForAsync(() => menu.IsOpen && menu.Items.Cast<MenuItem>().All(item => item.Bounds.Width > 0));
        return menu;
    }

    private static T Find<T>(Visual root, string name) where T : Control => UiTestHost.FindRequiredDescendant<T>(root, name);

    private static bool IsMasked(TabItem? tab) => tab is { IsHitTestVisible: false, Clip.Bounds.Width: 0 };

    private static Rect Bounds(Control control, Visual root) => new(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);

    private static void Click(TopLevel root, Control control)
    {
        Click(root, Bounds(control, root).Center);
    }

    private static void Click(TopLevel root, Point point, MouseButton button = MouseButton.Left)
    {
        root.MouseDown(point, button);
        root.MouseUp(point, button);
    }

    private static void Press(TopLevel root, Key key, PhysicalKey physicalKey)
    {
        root.KeyPress(key, RawInputModifiers.None, physicalKey, null);
        root.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
    }

    private sealed class OutputTabs(Window window)
    {
        public TabControl Control { get; } = Find<TabControl>(window, "ResultTabControl");
        public Grid Strip { get; } = Find<Grid>(window, "OutputTabStrip");
        public ScrollViewer Viewport { get; } = Find<ScrollViewer>(window, "OutputTabViewport");
        public Button Overflow { get; } = Find<Button>(window, "OutputTabOverflow");
        public TabItem[] Headers => Control.Items.Cast<TabItem>().ToArray();

        public bool Reveals(RunspaceWorkspaceTab tab) => Control.SelectedIndex == (int)tab &&
            Headers[(int)tab] is { Clip: null, IsHitTestVisible: true } header && FitsInViewport(header);

        public bool FitsInViewport(TabItem header)
        {
            var bounds = Bounds(header, Viewport);
            return bounds.Width > 0 && bounds.Left >= -0.5 && bounds.Right <= Viewport.Viewport.Width + 0.5;
        }

        public TabItem? FindFragment(bool leftEdge) => Headers.SingleOrDefault(tab =>
        {
            var bounds = Bounds(tab, Viewport);
            var edge = leftEdge ? 0 : Viewport.Viewport.Width;
            return bounds.Left < edge - 1 && bounds.Right > edge + 1;
        });
    }
}
