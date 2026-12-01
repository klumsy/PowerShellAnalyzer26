using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorRowActionsUiTests
{
    private const string Report = "North relay\n  Status: ready\n  Retry policy: 3 attempts\n  Service: uplink";

    [AvaloniaFact]
    public async Task SheetMenuShowsExactMultilineValueAndKeepsTheCompactLayout()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.SetInspectorPaneWidth(220);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var details = inspector.FindControl<ToggleButton>("InspectorDetailsToggle")!;
        var owner = shell.ViewModel;
        var runspace = Assert.Single(owner.Runspaces);
        var clipboard = window.Clipboard!;
        runspace.CommandText = "[pscustomobject]@{ Name = 'North relay'; Report = '" + Report + "' }";
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && FindSheetRow(list, "Report") is { Bounds.Height: > 0 });
        var snapshot = runspace.CurrentInspectorSnapshot;
        var row = FindSheetRow(list, "Report")!;
        Click(FindSheetRow(list, "Name")!);
        Click(row, MouseButton.Right);
        Click(await MenuOptionAsync(row, "Copy Path"));
        Assert.Equal("$.Report", await clipboard.TryGetTextAsync());

        Click(row);
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        Click(await MenuOptionAsync(row, "View Captured Value"));
        var (flyout, content, text) = await GetViewerAsync(inspector);
        Assert.Equal(Report, text.Text);
        Assert.True(text.IsReadOnly);
        Assert.Equal("$.Report", UiTestHost.FindRequiredDescendant<TextBlock>(content, "InspectorRowValuePath").Text);
        Assert.NotEqual(true, details.IsChecked);
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        Assert.Equal(new Size(700, 560), window.ClientSize);
        Assert.True(new Rect(window.ClientSize).Inflate(1).Contains(new Rect(content.TranslatePoint(default, window)!.Value, content.Bounds.Size)));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-row-captured-value-220.png", shell.ContentRoot)));
        Click(UiTestHost.FindRequiredDescendant<Button>(content, "InspectorCopyFullValue"));
        Assert.Equal(Report, await clipboard.TryGetTextAsync());
        Press(TopLevel.GetTopLevel(content)!, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && row.IsKeyboardFocusWithin);

        // A row menu must not blur an edit and apply its draft as a side effect.
        Press(window, Key.Enter, PhysicalKey.Enter);
        var entry = Assert.IsType<PropertyEntryViewModel>(row.DataContext);
        await UiTestHost.WaitForAsync(() => entry.IsEditing && row.IsKeyboardFocusWithin);
        window.KeyTextInput("unsaved report draft");
        Click(FindSheetRow(list, "Name")!, MouseButton.Right);
        Assert.Null(FindSheetRow(list, "Name")!.ContextMenu);
        Assert.True(entry.IsEditing);
        Assert.Equal("unsaved report draft", entry.EditableText);
        Assert.Equal(Report, entry.DisplayValue);
        Press(window, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !entry.IsEditing);

        Click(row, MouseButton.Right);
        var old = await MenuOptionAsync(row, "Copy Value");
        await clipboard.SetTextAsync("keep");
        await owner.NewRunspaceCommand.ExecuteAsync(null);
        Assert.False(row.ContextMenu?.IsOpen ?? false);
        old.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal("keep", await clipboard.TryGetTextAsync());
    }

    [AvaloniaFact]
    public async Task TreeMenuUsesTheNestedPathAndViewerRetiresWhenTheFilterChanges()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1000;
        window.Height = 720;
        window.SetInspectorPaneWidth(220);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var tree = inspector.FindControl<TreeView>("InspectorDetailsTree")!;
        var goTo = inspector.FindControl<Button>("InspectorGoToTreeMatch")!;
        var clipboard = window.Clipboard!;
        runspace.CommandText = "[pscustomobject]@{ Plan = [pscustomobject]@{ 'Retry status' = '" + Report + "' } }";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.PropertyTree.Count == 1);
        runspace.InspectorSearchText = "Retry status";
        await UiTestHost.WaitForAsync(() => goTo.IsEffectivelyVisible && goTo.Bounds.Width > 0);
        Click(goTo);
        var row = await FindNestedRowAsync(tree, "Retry status");
        var node = Assert.IsType<PropertyNodeViewModel>(row.DataContext);
        var header = row.GetVisualDescendants().OfType<Control>().Single(control =>
            control.Name == "PART_Header" && ReferenceEquals(control.TemplatedParent, row));
        var snapshot = runspace.CurrentInspectorSnapshot;
        Assert.True(row.Focus());
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        Click(await MenuOptionAsync(header, "Copy Name"));
        Assert.Equal("Retry status", await clipboard.TryGetTextAsync());
        Click(header, MouseButton.Right);
        Click(await MenuOptionAsync(header, "View Captured Value"));
        var (flyout, content, text) = await GetViewerAsync(inspector);
        Assert.Equal(node.CapturedPath, UiTestHost.FindRequiredDescendant<TextBlock>(content, "InspectorRowValuePath").Text);
        Assert.Equal(Report, text.Text);
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-tree-captured-value-220.png", shell.ContentRoot)));

        var oldCopy = UiTestHost.FindRequiredDescendant<Button>(content, "InspectorCopyFullValue");
        await clipboard.SetTextAsync("retired");
        runspace.InspectorSearchText = "no such attribute";
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen);
        oldCopy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("retired", await clipboard.TryGetTextAsync());
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
    }

    [AvaloniaFact]
    public async Task DockedViewerShowsDeferredTextWithoutReadingTheGetterAndClosesOnUndock()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1050;
        window.Height = window.MinHeight;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var dock = workspace.FindControl<Border>("OutputPropertiesPane")!;
        var probe = new InspectorCopyUiTests.GetterProbe();
        const string property = nameof(InspectorCopyUiTests.GetterProbe.Deferred);
        var target = new InspectorTargetViewModel("Deferred report", probe, "Output", "Fixture", "Deferred report");
        runspace.InspectorTargets.Add(target);
        runspace.SelectedInspectorTarget = target;
        runspace.PreferredOutputPropertiesWidth = 220;
        runspace.IsPropertiesDockedInOutput = true;
        await UiTestHost.WaitForAsync(() => dock.IsEffectivelyVisible && dock.Bounds.Width == 220 &&
            runspace.CurrentInspectorSnapshot is { IsPreview: false });
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(dock);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        await UiTestHost.WaitForAsync(() => FindSheetRow(list, property) is { Bounds.Height: > 0 });
        var row = FindSheetRow(list, property)!;
        var entry = Assert.IsType<PropertyEntryViewModel>(row.DataContext);
        Assert.Contains("Not read", entry.DisplayValue);
        var capture = runspace.CurrentInspectorSnapshot;
        var listBounds = new Rect(list.TranslatePoint(default, window)!.Value, list.Bounds.Size);
        var rowBounds = new Rect(row.TranslatePoint(default, window)!.Value, row.Bounds.Size);
        Assert.True(listBounds.Inflate(1).Contains(rowBounds), $"List {listBounds}; row {rowBounds}; dock {dock.Bounds}.");
        Click(row, MouseButton.Right);
        Click(await MenuOptionAsync(row, "View Captured Value"));
        var (flyout, _, text) = await GetViewerAsync(inspector);
        Assert.Contains("Not read", text.Text);
        Assert.Equal(0, probe.GetReadCount());
        Assert.Same(capture, runspace.CurrentInspectorSnapshot);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-docked-captured-value-220.png", shell.ContentRoot)));
        runspace.IsPropertiesDockedInOutput = false;
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && !dock.IsEffectivelyVisible);
        Assert.Equal(0, probe.GetReadCount());
    }

    private static ListBoxItem? FindSheetRow(ListBox list, string name) => list.GetVisualDescendants().OfType<ListBoxItem>()
        .FirstOrDefault(row => row.IsEffectivelyVisible && row.DataContext is PropertyEntryViewModel entry && entry.Name == name);

    private static async Task<TreeViewItem> FindNestedRowAsync(TreeView tree, string name)
    {
        TreeViewItem? row = null;
        await UiTestHost.WaitForAsync(() => (row = tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(item =>
            item.IsEffectivelyVisible && item.DataContext is PropertyNodeViewModel node && node.Name == name)) is { Bounds.Height: > 0 });
        return row!;
    }

    private static async Task<MenuItem> MenuOptionAsync(Control anchor, string label)
    {
        MenuItem? item = null;
        await UiTestHost.WaitForAsync(() => anchor.ContextMenu is { IsOpen: true } menu &&
            (item = menu.Items.OfType<MenuItem>().SingleOrDefault(option => Equals(option.Header, label))) is { Bounds.Width: > 0 });
        return item!;
    }

    private static async Task<(Flyout Flyout, Control Content, TextBox Text)> GetViewerAsync(InspectorToolView inspector)
    {
        var flyout = Assert.IsType<Flyout>(inspector.Resources["InspectorRowValueFlyout"]);
        await UiTestHost.WaitForAsync(() => flyout.IsOpen);
        var content = Assert.IsType<StackPanel>(flyout.Content);
        var text = UiTestHost.FindRequiredDescendant<TextBox>(content, "InspectorRowValueText");
        await UiTestHost.WaitForAsync(() => text.IsFocused && text.Bounds.Width > 0);
        return (flyout, content, text);
    }

    private static void Click(Control control, MouseButton button = MouseButton.Left)
    {
        var host = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), host)!.Value;
        host.MouseDown(point, button);
        host.MouseUp(point, button);
    }

    private static void Press(TopLevel host, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        host.KeyPress(key, modifiers, physical, null);
        host.KeyRelease(key, modifiers, physical, null);
    }
}
