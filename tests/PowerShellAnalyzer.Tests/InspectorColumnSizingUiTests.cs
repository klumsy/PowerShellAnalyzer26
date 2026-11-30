using System.Management.Automation;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorColumnSizingUiTests
{
    [AvaloniaFact]
    public async Task ColumnSplitClampsAtMinimumAndRecoversAcrossOutputDockMoves()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var inspector = await LoadInspectorAsync(shell);
        var sheet = inspector.FindControl<Border>("InspectorPropertyGridHost")!;
        var grip = inspector.FindControl<Border>("InspectorColumnDivider")!;
        var sort = inspector.FindControl<Button>("InspectorNameSortButton")!;
        var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        var side = window.FindControl<Grid>("InspectorModeDetails")!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var dock = workspace.FindControl<Border>("OutputPropertiesPane")!;
        var host = workspace.FindControl<Grid>("OutputPropertiesHost")!;
        var toggle = workspace.FindControl<ToggleButton>("DockPropertiesButton")!;
        var splitter = workspace.FindControl<GridSplitter>("OutputPropertiesSplitter")!;
        var outputs = workspace.FindControl<TabControl>("ResultTabControl")!;

        window.SetInspectorPaneWidth(600);
        await UiTestHost.WaitForAsync(() => sheet.Bounds.Width >= 595 && inspector.NameColumnWidth == 210);
        await ClickAsync(window, filter);
        await PressAsync(window, Key.Tab, PhysicalKey.Tab);
        Assert.True(sort.IsFocused);
        await PressAsync(window, Key.Tab, PhysicalKey.Tab);
        Assert.True(grip.IsFocused);
        Assert.NotNull(grip.BorderBrush);
        Assert.Equal("Resize property Name and Value columns", AutomationProperties.GetName(grip));
        Assert.InRange(grip.Bounds.Width, 12, 16);
        Assert.InRange(grip.Bounds.Height, 16, 22);
        await PressAsync(window, Key.Left, PhysicalKey.ArrowLeft);
        await WaitForSplitAsync(inspector, 202);
        await PressAsync(window, Key.Right, PhysicalKey.ArrowRight);
        await WaitForSplitAsync(inspector, 210);

        await DragAsync(window, grip, 240);
        await WaitForSplitAsync(inspector, 450);
        var preferredRatio = inspector.NameColumnWidth / sheet.Bounds.Width;
        Assert.True(grip.IsFocused);

        window.SetInspectorPaneWidth(220);
        await UiTestHost.WaitForAsync(() => sheet.Bounds.Width is >= 218 and <= 220);
        await WaitForSplitAsync(inspector, sheet.Bounds.Width - 80);
        await PressAsync(window, Key.Right, PhysicalKey.ArrowRight);
        await WaitForSplitAsync(inspector, sheet.Bounds.Width - 80);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-columns-side-minimum.png", shell.ContentRoot)));

        await ClickAsync(window, toggle);
        await UiTestHost.WaitForAsync(() => dock.IsEffectivelyVisible && dock.Bounds.Width == 240);
        Assert.Same(inspector, Assert.Single(host.Children));
        Assert.True(toggle.IsFocused);
        await DragAsync(window, splitter, 100);
        await UiTestHost.WaitForAsync(() => dock.Bounds.Width == 220);
        await WaitForSplitAsync(inspector, sheet.Bounds.Width - 80);
        var outputBounds = BoundsIn(outputs, window);
        var dockBounds = BoundsIn(dock, window);
        await DragAsync(window, grip, 40);
        await DragAsync(window, grip, 40);
        await WaitForSplitAsync(inspector, sheet.Bounds.Width - 80);
        Assert.Equal(outputBounds, BoundsIn(outputs, window));
        Assert.Equal(dockBounds, BoundsIn(dock, window));
        Assert.True(outputBounds.Right <= BoundsIn(splitter, window).Left);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-columns-output-minimum.png", shell.ContentRoot)));

        await ClickAsync(window, toggle);
        await UiTestHost.WaitForAsync(() => side.Children.Contains(inspector) && inspector.IsEffectivelyVisible);
        window.SetInspectorPaneWidth(480);
        await UiTestHost.WaitForAsync(() => sheet.Bounds.Width is >= 478 and <= 480);
        await WaitForSplitAsync(inspector, Math.Round(sheet.Bounds.Width * preferredRatio, MidpointRounding.AwayFromZero));

        await ClickAsync(window, filter);
        await PressAsync(window, Key.Tab, PhysicalKey.Tab);
        Assert.True(sort.IsFocused);
        await PressAsync(window, Key.Tab, PhysicalKey.Tab);
        Assert.True(grip.IsFocused);
        await PressAsync(window, Key.Home, PhysicalKey.Home);
        await WaitForSplitAsync(inspector, DefaultSplit(sheet));
        await DragAsync(window, grip, -300);
        await WaitForSplitAsync(inspector, 64);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Click(window, BoundsIn(grip, window).Center);
            Click(window, BoundsIn(grip, window).Center);
        });
        await WaitForSplitAsync(inspector, DefaultSplit(sheet));

        await PressAsync(window, Key.Right, PhysicalKey.ArrowRight);
        await WaitForSplitAsync(inspector, DefaultSplit(sheet) + 8);
        await ClickAsync(window, window.FindControl<Button>("ResetLayoutToolbarButton")!);
        await UiTestHost.WaitForAsync(() => sheet.Bounds.Width is >= 238 and <= 240);
        await WaitForSplitAsync(inspector, DefaultSplit(sheet));
    }

    [AvaloniaFact]
    public async Task PointerResizeKeepsTheInlineDraftAndDoesNotStealFocus()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var inspector = await LoadInspectorAsync(shell);
        var grip = inspector.FindControl<Border>("InspectorColumnDivider")!;
        var sort = inspector.FindControl<Button>("InspectorNameSortButton")!;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var target = PSObject.AsPSObject(runspace.CurrentInspectorRawValue!);
        var row = inspector.GetVisualDescendants().OfType<ListBoxItem>()
            .First(item => item.DataContext is PropertyEntryViewModel { Name: "LongPropertyName" });
        await ClickAsync(window, row);
        await PressAsync(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => row.GetVisualDescendants().OfType<TextBox>()
            .Any(control => control.Classes.Contains("inspector-text-editor") && control.IsFocused));
        var editor = row.GetVisualDescendants().OfType<TextBox>().Single(control => control.IsFocused);
        window.KeyTextInput("Uncommitted draft");
        Assert.Equal("Uncommitted draft", editor.Text);
        await ClickAsync(window, sort);
        Assert.Equal(InspectorNameOrder.Captured, runspace.InspectorNameOrder);
        Assert.True(editor.IsFocused);
        Assert.Equal("Uncommitted draft", editor.Text);
        var startWidth = inspector.NameColumnWidth;
        await DragAsync(window, grip, 34);
        await WaitForSplitAsync(inspector, startWidth + 34);
        Assert.True(editor.IsFocused);
        Assert.Equal("Uncommitted draft", editor.Text);
        Assert.Equal("Captured value that must remain readable", target.Properties["LongPropertyName"].Value);
        Assert.Equal("LongPropertyName", runspace.SelectedInspectorEntry?.Name);
        await PressAsync(window, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => row.IsFocused && !editor.IsEffectivelyVisible);
        Assert.Equal("Captured value that must remain readable", target.Properties["LongPropertyName"].Value);
    }

    private static async Task<InspectorToolView> LoadInspectorAsync(UiShellHandle shell)
    {
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(shell.Window);
        runspace.CommandText = """
            [pscustomobject]@{
                LongPropertyName = 'Captured value that must remain readable'
                Region = 'West'
                Active = $true
                Count = 287
            }
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && inspector.GetVisualDescendants().OfType<TextBlock>()
            .Any(text => text.Name == "InspectorPropertyName" && text.Text == "LongPropertyName" && text.Bounds.Width > 0));
        return inspector;
    }

    private static async Task WaitForSplitAsync(InspectorToolView inspector, double expected)
    {
        var sheet = inspector.FindControl<Border>("InspectorPropertyGridHost")!;
        var grip = inspector.FindControl<Border>("InspectorColumnDivider")!;
        var heading = inspector.FindControl<Border>("InspectorColumnHeader")!;
        var valueHeading = heading.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "Value");
        await UiTestHost.WaitForAsync(() => Math.Abs(inspector.NameColumnWidth - expected) <= 1 &&
            Math.Abs(BoundsIn(grip, sheet).Center.X - expected) <= 1);
        var value = sheet.GetVisualDescendants().OfType<TextBlock>()
            .First(text => text.Name == "InspectorValueDisplay" && text.IsEffectivelyVisible && text.Bounds.Width > 0);
        Assert.InRange(Math.Abs(BoundsIn(value, sheet).Left - BoundsIn(valueHeading, sheet).Left), 0, 1);
        Assert.InRange(BoundsIn(value, sheet).Right, sheet.Bounds.Width - 24, sheet.Bounds.Width);
        Assert.InRange(value.Bounds.Width, 60, sheet.Bounds.Width);
    }

    private static double DefaultSplit(Control sheet) =>
        Math.Round(Math.Min(sheet.Bounds.Width * 0.4, 210), MidpointRounding.AwayFromZero);

    private static Rect BoundsIn(Control control, Visual ancestor) =>
        new(control.TranslatePoint(default, ancestor)!.Value, control.Bounds.Size);

    private static Task PressAsync(Window window, Key key, PhysicalKey physicalKey) =>
        Dispatcher.UIThread.InvokeAsync(() => window.KeyPress(key, RawInputModifiers.None, physicalKey, null)).GetTask();

    private static Task ClickAsync(Window window, Control control) =>
        Dispatcher.UIThread.InvokeAsync(() => Click(window, BoundsIn(control, window).Center)).GetTask();

    private static void Click(Window window, Point point)
    {
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private static async Task DragAsync(Window window, Control control, double delta)
    {
        var origin = BoundsIn(control, window).Center;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(origin, MouseButton.Left);
            window.MouseMove(origin + new Vector(delta / 2, 0), RawInputModifiers.LeftMouseButton);
        });
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var end = origin + new Vector(delta, 0);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left);
        });
    }
}
