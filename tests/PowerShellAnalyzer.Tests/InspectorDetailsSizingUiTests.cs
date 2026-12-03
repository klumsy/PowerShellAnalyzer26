using System.Management.Automation;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorDetailsSizingUiTests
{
    [AvaloniaFact]
    public async Task ShelfResizesIndependentlyAndRestoresItsHeightAfterShortDockAndCollapse()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var inspector = await LoadInspectorAsync(shell);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var dock = workspace.FindControl<Border>("OutputPropertiesPane")!;
        var dockButton = workspace.FindControl<ToggleButton>("DockPropertiesButton")!;
        var outputs = workspace.FindControl<TabControl>("ResultTabControl")!;
        var editor = window.FindControl<DocumentAreaView>("DocumentArea")!;
        var grip = inspector.FindControl<Border>("InspectorDetailsGrip")!;
        var shelf = inspector.FindControl<Border>("InspectorDetailsPanel")!;
        var toggle = inspector.FindControl<ToggleButton>("InspectorDetailsToggle")!;
        var sheet = inspector.FindControl<Border>("InspectorPropertyGridHost")!;

        await ClickAsync(window, toggle);
        await UiTestHost.WaitForAsync(() => grip.IsEffectivelyVisible && shelf.Bounds.Height > 30);
        var fit = shelf.Bounds.Height;
        var sheetHeight = sheet.Bounds.Height;
        var columns = inspector.NameColumnWidth;
        var outputBounds = BoundsIn(outputs, window);
        var editorBounds = BoundsIn(editor, window);
        Assert.Equal("Resize Inspector Details shelf", AutomationProperties.GetName(grip));
        Assert.Equal(8, grip.Bounds.Height);

        await PressAsync(window, Key.Tab, PhysicalKey.Tab);
        Assert.True(grip.IsFocused);
        Assert.NotNull(grip.BorderBrush);
        await PressAsync(window, Key.Up, PhysicalKey.ArrowUp);
        await UiTestHost.WaitForAsync(() => Near(shelf.Bounds.Height, fit + 12));
        await PressAsync(window, Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => Near(shelf.Bounds.Height, fit));
        await DragAsync(window, grip, new Vector(0, -190));
        await UiTestHost.WaitForAsync(() => Near(shelf.Bounds.Height, fit + 190));
        var preferred = shelf.Bounds.Height;
        Assert.True(Near(sheet.Bounds.Height, sheetHeight - 190));
        Assert.Equal(columns, inspector.NameColumnWidth);
        Assert.Equal(outputBounds, BoundsIn(outputs, window));
        Assert.Equal(editorBounds, BoundsIn(editor, window));

        await ClickAsync(window, toggle);
        await UiTestHost.WaitForAsync(() => !grip.IsEffectivelyVisible && !shelf.IsEffectivelyVisible);
        await ClickAsync(window, toggle);
        await UiTestHost.WaitForAsync(() => shelf.IsEffectivelyVisible && Near(shelf.Bounds.Height, preferred));

        await ClickAsync(window, dockButton);
        window.Height = 700;
        await UiTestHost.WaitForAsync(() => dock.IsEffectivelyVisible && shelf.IsEffectivelyVisible &&
            shelf.Bounds.Height < preferred && window.ClientSize.Height == 700);
        var dockBounds = BoundsIn(dock, window);
        outputBounds = BoundsIn(outputs, window);
        editorBounds = BoundsIn(editor, window);
        var clamped = shelf.Bounds.Height;
        await DragAsync(window, grip, new Vector(0, -60));
        Assert.True(Near(shelf.Bounds.Height, clamped));
        Assert.Equal(dockBounds, BoundsIn(dock, window));
        Assert.Equal(outputBounds, BoundsIn(outputs, window));
        Assert.Equal(editorBounds, BoundsIn(editor, window));

        Assert.True(grip.Focus());
        window.Height = 560;
        await UiTestHost.WaitForAsync(() => !shelf.IsEffectivelyVisible && toggle.IsFocused);
        Assert.True(toggle.IsChecked);
        Assert.False(grip.IsEffectivelyVisible);
        Assert.Contains("more height", ToolTip.GetTip(toggle) as string);

        await ClickAsync(window, dockButton);
        await UiTestHost.WaitForAsync(() => !dock.IsEffectivelyVisible && shelf.IsEffectivelyVisible && Near(shelf.Bounds.Height, preferred));
        Assert.True(grip.Focus());
        await PressAsync(window, Key.Home, PhysicalKey.Home);
        await UiTestHost.WaitForAsync(() => Near(shelf.Bounds.Height, fit));

        await DragAsync(window, grip, new Vector(0, -80));
        await UiTestHost.WaitForAsync(() => Near(shelf.Bounds.Height, fit + 80));
        await ClickAsync(window, window.FindControl<Button>("ResetLayoutToolbarButton")!);
        await UiTestHost.WaitForAsync(() => Near(shelf.Bounds.Height, fit));
    }

    [AvaloniaFact]
    public async Task ShortSideAndDockKeepTheEditableRowAndValidationInBounds()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Height = 700;
        window.SetInspectorPaneWidth(220);
        var inspector = await LoadInspectorAsync(shell);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var dockButton = workspace.FindControl<ToggleButton>("DockPropertiesButton")!;
        var dock = workspace.FindControl<Border>("OutputPropertiesPane")!;
        var grip = inspector.FindControl<Border>("InspectorDetailsGrip")!;
        var shelf = inspector.FindControl<Border>("InspectorDetailsPanel")!;
        var toggle = inspector.FindControl<ToggleButton>("InspectorDetailsToggle")!;
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var header = inspector.FindControl<Border>("InspectorColumnHeader")!;
        var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        var error = inspector.FindControl<TextBlock>("InspectorEditError")!;
        var path = inspector.FindControl<Grid>("InspectorPathBar")!;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var target = PSObject.AsPSObject(runspace.CurrentInspectorRawValue!);

        await ClickAsync(window, toggle);
        await UiTestHost.WaitForAsync(() => grip.IsEffectivelyVisible && shelf.Bounds.Height > 30);
        await EditAtClampAsync(43);

        await ClickAsync(window, dockButton);
        await UiTestHost.WaitForAsync(() => dock.IsEffectivelyVisible && grip.IsEffectivelyVisible);
        Assert.InRange(inspector.Bounds.Height, 170, 250);
        await EditAtClampAsync(44);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-single-footer-short-dock.png", shell.ContentRoot)));

        async Task EditAtClampAsync(int nextValue)
        {
            var original = target.Properties["Capacity"].Value;
            var entry = Assert.Single(runspace.InspectorEntries, item => item.Name == "Capacity");
            list.ScrollIntoView(entry);
            await UiTestHost.WaitForAsync(() => list.ContainerFromItem(entry) is ListBoxItem item &&
                BoundsIn(list, inspector).Contains(BoundsIn(item, inspector)));
            var row = Assert.IsType<ListBoxItem>(list.ContainerFromItem(entry));
            await ClickAsync(window, row);
            await PressAsync(window, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => row.GetVisualDescendants().OfType<TextBox>().Any(box => box.IsFocused));
            var draft = row.GetVisualDescendants().OfType<TextBox>().Single(box => box.IsFocused);
            window.KeyTextInput("bad capacity");
            Assert.Equal("bad capacity", draft.Text);
            await DragAsync(window, grip, new Vector(0, -440));
            var beforeValidation = shelf.Bounds.Height;
            Assert.True(draft.IsFocused);
            await UiTestHost.WaitForAsync(() => BoundsIn(list, inspector).Contains(BoundsIn(draft, inspector)));
            Assert.Equal("bad capacity", draft.Text);
            Assert.Equal(original, target.Properties["Capacity"].Value);
            await PressAsync(window, Key.Enter, PhysicalKey.Enter);
            TextBox? corrected = null;
            await UiTestHost.WaitForAsync(() => error.IsEffectivelyVisible && error.Bounds.Height > 0 &&
                list.ContainerFromItem(entry) is ListBoxItem current &&
                (corrected = current.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(box => box.IsFocused)) is not null);
            draft = Assert.IsType<TextBox>(corrected);
            Assert.Contains("Capacity:", error.Text);
            Assert.True(!shelf.IsEffectivelyVisible || shelf.Bounds.Height < beforeValidation);
            Assert.True(entry.IsEditing);
            Assert.Equal("bad capacity", draft.Text);
            Assert.Equal(original, target.Properties["Capacity"].Value);
            Assert.True(BoundsIn(filter, inspector).Bottom <= BoundsIn(header, inspector).Top);
            Assert.True(BoundsIn(header, inspector).Bottom <= BoundsIn(draft, inspector).Top);
            Assert.True(BoundsIn(draft, inspector).Bottom <= BoundsIn(list, inspector).Bottom,
                $"Draft {BoundsIn(draft, inspector)}, list {BoundsIn(list, inspector)}, error {BoundsIn(error, inspector)}, shelf {shelf.Bounds}.");
            Assert.True(BoundsIn(draft, inspector).Right <= inspector.Bounds.Width);
            Assert.True(BoundsIn(error, inspector).Bottom <= BoundsIn(path, inspector).Top);
            Assert.True(BoundsIn(path, inspector).Contains(BoundsIn(toggle, inspector)));
            Assert.True(BoundsIn(path, inspector).Bottom <= inspector.Bounds.Height);

            draft.SelectAll();
            window.KeyTextInput(nextValue.ToString(System.Globalization.CultureInfo.InvariantCulture));
            await PressAsync(window, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => Equals(target.Properties["Capacity"].Value, nextValue) && !error.IsEffectivelyVisible);
        }
    }

    [AvaloniaFact]
    public async Task TreeOnlyMatchFocusesTheFirstMatchInShortDockAndRestoresTheShelfHeight()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1040;
        window.Height = 700;
        window.SetInspectorPaneWidth(220);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.PreferredOutputPropertiesWidth = 220;
        runspace.CommandText = "[ordered]@{ Network = [pscustomobject]@{ Gateway = [pscustomobject]@{ Address = 'edge-north'; Backup = 'edge-north-backup' } } }";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.PropertyTree.Count == 1);
        var snapshot = runspace.CurrentInspectorSnapshot;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var dock = workspace.FindControl<Border>("OutputPropertiesPane")!;
        await ClickAsync(window, workspace.FindControl<ToggleButton>("DockPropertiesButton")!);
        await UiTestHost.WaitForAsync(() => dock.IsEffectivelyVisible && Near(dock.Bounds.Width, 220));
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(dock);
        var grip = inspector.FindControl<Border>("InspectorDetailsGrip")!;
        var shelf = inspector.FindControl<Border>("InspectorDetailsPanel")!;
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var tabs = inspector.FindControl<TabControl>("InspectorDetailsTabs")!;
        var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        var goToMatch = inspector.FindControl<Button>("InspectorGoToTreeMatch")!;
        var details = inspector.FindControl<ToggleButton>("InspectorDetailsToggle")!;
        await ClickAsync(window, details);
        await UiTestHost.WaitForAsync(() => grip.IsEffectivelyVisible && shelf.Bounds.Height > 30);
        await ClickAsync(window, tabs.Items.OfType<TabItem>().Single(tab => Equals(tab.Header, "Raw")));
        Assert.Equal(2, tabs.SelectedIndex);
        await DragAsync(window, grip, new Vector(0, -300));
        await UiTestHost.WaitForAsync(() => list.Bounds.Height <= 30);
        var preferredHeight = shelf.Bounds.Height;

        Assert.True(filter.Focus());
        window.KeyTextInput("edge-north");
        await UiTestHost.WaitForAsync(() => goToMatch.IsEffectivelyVisible && goToMatch.Bounds.Height > 0);
        Assert.Null(runspace.SelectedPropertyPath);
        Assert.True(BoundsIn(list, inspector).Contains(BoundsIn(goToMatch, inspector)),
            $"Go to Match {BoundsIn(goToMatch, inspector)} must fit within the property viewport {BoundsIn(list, inspector)}.");
        Assert.True(shelf.IsEffectivelyVisible);
        Assert.InRange(shelf.Bounds.Height, 48, preferredHeight + 1);
        Assert.True(goToMatch.Focus(NavigationMethod.Tab));
        await PressAsync(window, Key.Enter, PhysicalKey.Enter);
        var tree = inspector.FindControl<TreeView>("InspectorDetailsTree")!;
        await UiTestHost.WaitForAsync(() => tabs.SelectedIndex == 0 && MatchingNode()?.IsFocused == true &&
            runspace.SelectedPropertyPath == "$['Network'].Gateway.Address");
        var match = MatchingNode()!;
        var header = Assert.Single(match.GetVisualDescendants().OfType<Grid>(), grid =>
            grid.Name == "PART_Header" && ReferenceEquals(grid.TemplatedParent, match));
        var treeViewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(tree);
        await UiTestHost.WaitForAsync(() => BoundsIn(treeViewport, inspector).Contains(BoundsIn(header, inspector)));
        Assert.Equal("edge-north", runspace.SelectedPropertyValue);
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        await UiTestHost.WaitForAsync(() => inspector.FindControl<TextBlock>("InspectorSelectedPath")?.Text == "$['Network'].Gateway.Address");
        window.KeyPress(Key.C, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.C, null);
        Assert.Equal("edge-north", await window.Clipboard!.TryGetTextAsync());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-tree-match-short-dock.png", shell.ContentRoot)));
        await ClickAsync(window, inspector.FindControl<Button>("InspectorCopyPathButton")!);
        Assert.Equal("$['Network'].Gateway.Address", await window.Clipboard!.TryGetTextAsync());

        window.Height = 560;
        var matchText = inspector.FindControl<TextBlock>("InspectorTreeMatchText")!;
        await UiTestHost.WaitForAsync(() => !shelf.IsEffectivelyVisible && !goToMatch.IsEffectivelyEnabled &&
            matchText.IsEffectivelyVisible && matchText.Text == "Resize for Details");
        Assert.Equal("$['Network'].Gateway.Address", runspace.SelectedPropertyPath);
        Assert.False(Assert.Single(matchText.TextLayout.TextLines).HasCollapsed);
        await ClickAsync(window, details);
        Assert.False(details.IsChecked);
        Assert.True(filter.Focus());
        await PressAsync(window, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !goToMatch.IsEffectivelyVisible);
        window.KeyTextInput("edge-north");
        await UiTestHost.WaitForAsync(() => matchText.IsEffectivelyVisible && !goToMatch.IsEffectivelyEnabled &&
            matchText.Text == "Resize for Details");
        window.Height = 700;
        await UiTestHost.WaitForAsync(() => goToMatch.IsEffectivelyEnabled && matchText.Text == "Matches in Details");
        await ClickAsync(window, goToMatch);
        await UiTestHost.WaitForAsync(() => shelf.IsEffectivelyVisible && MatchingNode()?.IsFocused == true);

        Assert.True(filter.Focus());
        await PressAsync(window, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !goToMatch.IsEffectivelyVisible && Near(shelf.Bounds.Height, preferredHeight));
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);

        TreeViewItem? MatchingNode() => tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(row =>
            row is { IsEffectivelyVisible: true, Bounds.Height: > 0,
                DataContext: PropertyNodeViewModel { CapturedPath: "$['Network'].Gateway.Address" } });
    }

    [AvaloniaFact]
    public async Task TreeOnlyMatchFocusesTheCompactPopupRowAndEscapeRestoresTheOpener()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 700;
        window.Height = 560;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.CommandText = "[ordered]@{ Network = [pscustomobject]@{ Gateway = [pscustomobject]@{ Address = 'edge-north' } } }";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.PropertyTree.Count == 1);
        var snapshot = runspace.CurrentInspectorSnapshot;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var pin = workspace.FindControl<ToggleButton>("DockPropertiesButton")!;
        var opener = workspace.FindControl<Button>("OutputPropertiesVisibilityButton")!;
        var popup = workspace.FindControl<Popup>("CompactOutputPropertiesPopup")!;
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        await UiTestHost.WaitForAsync(() => window.ClientSize == new Size(700, 560) && pin.Bounds.Width > 0);
        await ClickAsync(window, pin);
        await ClickAsync(window, window.FindControl<Button>("DebuggerPaneToolbarButton")!);
        await UiTestHost.WaitForAsync(() => opener.IsEffectivelyVisible && AutomationProperties.GetName(opener) == "Open compact Properties");
        await ClickAsync(window, opener);
        var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        var goToMatch = inspector.FindControl<Button>("InspectorGoToTreeMatch")!;
        var tree = inspector.FindControl<TreeView>("InspectorDetailsTree")!;
        var detailsToggle = inspector.FindControl<ToggleButton>("InspectorDetailsToggle")!;
        await UiTestHost.WaitForAsync(() => popup.IsOpen && filter.IsEffectivelyVisible && filter.Bounds.Width > 0);

        Assert.True(filter.Focus());
        window.KeyTextInput("edge-north");
        await UiTestHost.WaitForAsync(() => goToMatch.IsEffectivelyVisible && goToMatch.Bounds.Height > 0);
        Assert.Null(runspace.SelectedPropertyPath);
        Assert.True(goToMatch.Focus(NavigationMethod.Tab));
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.True(detailsToggle.IsChecked);
            filter.Text = "not-a-match";
            filter.Focus();
        });
        await UiTestHost.WaitForAsync(() => runspace.PropertyTree.Count == 0 && !goToMatch.IsEffectivelyVisible);
        Assert.Null(runspace.SelectedPropertyPath);
        Assert.True(filter.IsFocused);
        filter.SelectAll();
        window.KeyTextInput("edge-north");
        await UiTestHost.WaitForAsync(() => goToMatch.IsEffectivelyVisible && goToMatch.Bounds.Height > 0);
        await ClickAsync(window, goToMatch);
        await UiTestHost.WaitForAsync(() => runspace.SelectedPropertyPath == "$['Network'].Gateway.Address" &&
            tree.GetVisualDescendants().OfType<TreeViewItem>().Any(row =>
                row.IsFocused && ReferenceEquals(row.DataContext, runspace.SelectedPropertyNode)));
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-tree-match-compact-700.png", shell.ContentRoot)));
        await PressAsync(window, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !popup.IsOpen && opener.IsFocused);
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
    }

    private static async Task<InspectorToolView> LoadInspectorAsync(UiShellHandle shell)
    {
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(shell.Window);
        runspace.CommandText = "[pscustomobject]@{ Name = 'North Beacon'; Status = 'Ready'; Capacity = 42 }";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && inspector.GetVisualDescendants().OfType<TextBlock>()
            .Any(text => text.Name == "InspectorPropertyName" && text.Text == "Capacity" && text.Bounds.Width > 0));
        return inspector;
    }

    private static bool Near(double actual, double expected) => Math.Abs(actual - expected) <= 1;

    private static Rect BoundsIn(Control control, Visual ancestor) =>
        new(control.TranslatePoint(default, ancestor)!.Value, control.Bounds.Size);

    private static Task PressAsync(Window window, Key key, PhysicalKey physicalKey) =>
        Dispatcher.UIThread.InvokeAsync(() => window.KeyPress(key, RawInputModifiers.None, physicalKey, null)).GetTask();

    private static Task ClickAsync(Window window, Control control) => Dispatcher.UIThread.InvokeAsync(() =>
    {
        var point = BoundsIn(control, window).Center;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }).GetTask();

    private static async Task DragAsync(Window window, Control grip, Vector delta)
    {
        var start = BoundsIn(grip, window).Center;
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(start + delta / 2, RawInputModifiers.LeftMouseButton);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        window.MouseMove(start + delta, RawInputModifiers.LeftMouseButton);
        window.MouseUp(start + delta, MouseButton.Left);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
    }
}
