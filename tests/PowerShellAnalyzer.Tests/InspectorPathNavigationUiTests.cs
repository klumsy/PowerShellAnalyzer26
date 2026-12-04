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
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorPathNavigationUiTests
{
    private const string Route = "$.SurveyPlan";
    private const string West = Route + "['Harbor''s west pier']";
    private const string WestStatus = West + "[1]";
    private const string RemoteStatus = Route + "['East inlet'][0]";
    private const string Fixture = """
        $global:psaPathProbeReads = 0
        $plan = [pscustomobject]@{
            SurveyPlan = [ordered]@{
                "Harbor's west pier" = @('Standby', 'Ready west')
                'East inlet' = @('Waiting for eastern relay')
            }
            Station = 'Estuary field survey'
        }
        $plan | Add-Member ScriptProperty PathProbe { $global:psaPathProbeReads++; 'not captured' }
        $plan
        """;

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GoesToTheExactPastedPathWithoutReadingOrSilentlyClearingTheFilter(bool docked)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1100;
        window.Height = 815;
        window.SetInspectorPaneWidth(252);
        var inspector = window.FindControl<InspectorToolView>("InspectorPropertiesView")!;
        var runspace = vm.SelectedRunspace!;
        runspace.CommandText = Fixture;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.FindInspectorTreeNode(WestStatus) is not null);
        var snapshot = runspace.CurrentInspectorSnapshot;
        var transcript = runspace.ConsoleTranscript;
        var session = Assert.IsType<PowerShellSession>(runspace.Session);
        var getterReads = session.NativeRunspace.SessionStateProxy.GetVariable("psaPathProbeReads");
        if (docked)
        {
            var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            Click(workspace.FindControl<ToggleButton>("DockPropertiesButton")!);
            await UiTestHost.WaitForAsync(() => workspace.FindControl<Border>("OutputPropertiesPane")!.IsVisualAncestorOf(inspector));
        }

        var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var details = inspector.FindControl<ToggleButton>("InspectorDetailsToggle")!;
        filter.Text = "eastern relay";
        await UiTestHost.WaitForAsync(() => runspace.FindInspectorSheetPath(RemoteStatus) is not null &&
            runspace.FindInspectorTreeNode(WestStatus) is null);
        Assert.True(filter.Focus());
        var prior = runspace.InspectorSheetSelection;
        var dialog = await OpenPickerByShortcutAsync(window);
        await TypePathAsync(dialog, WestStatus);
        Assert.True(dialog.FindControl<Button>("InspectorPathAccept")!.IsEnabled);
        Assert.Equal("Clear Filter and Go", dialog.FindControl<Button>("InspectorPathAccept")!.Content);
        Assert.Equal("eastern relay", runspace.InspectorSearchText);
        Assert.Same(prior, runspace.InspectorSheetSelection);
        Press(dialog, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible);
        Assert.Equal("eastern relay", runspace.InspectorSearchText);
        Assert.Same(prior, runspace.InspectorSheetSelection);

        var layout = inspector.FindControl<Button>("InspectorPropertyLayoutButton")!;
        var menu = Assert.IsType<MenuFlyout>(layout.Flyout);
        menu.ShowAt(layout);
        var open = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Go to Captured Path..."));
        await UiTestHost.WaitForAsync(() => open.IsEffectivelyVisible && open.Bounds.Width > 0);
        Click(open);
        dialog = await FindPickerAsync(window);
        await TypePathAsync(dialog, WestStatus);
        if (!docked)
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "inspector-path-picker.png", shell.ContentRoot)));
        Press(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && runspace.SelectedPropertyPath == WestStatus &&
            list.IsKeyboardFocusWithin);
        Assert.Equal("Ready west", runspace.SelectedPropertyValue);
        Assert.Equal(string.Empty, runspace.InspectorSearchText);
        Assert.False(details.IsChecked == true);
        Assert.Null(runspace.FindInlineSheetRow(RemoteStatus));
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        Assert.Equal(transcript, runspace.ConsoleTranscript);
        Assert.Equal(getterReads, session.NativeRunspace.SessionStateProxy.GetVariable("psaPathProbeReads"));
        if (!docked)
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-revealed-captured-path.png", shell.ContentRoot)));
    }

    [AvaloniaFact]
    public async Task RevealsTheSameRowAcrossViewsAndRetiresAFormerTargetsPicker()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1260;
        window.Height = 860;
        window.SetInspectorPaneWidth(325);
        var inspector = window.FindControl<InspectorToolView>("InspectorPropertiesView")!;
        var runspace = vm.SelectedRunspace!;
        runspace.CommandText = Fixture + "\n[pscustomobject]@{ Station = 'Separate river survey' }";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.InspectorTargets.Count == 2 &&
            runspace.FindInspectorTreeNode(WestStatus) is not null);
        var sheet = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        var tree = inspector.FindControl<TreeView>("InspectorDetailsTree")!;
        Assert.True(filter.Focus());
        var dialog = await OpenPickerByShortcutAsync(window);
        await TypePathAsync(dialog, WestStatus);
        Press(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => sheet.IsKeyboardFocusWithin && runspace.SelectedPropertyPath == WestStatus);

        var inline = Assert.IsType<InspectorInlineRowViewModel>(sheet.SelectedItem);
        var sheetRow = Assert.IsType<ListBoxItem>(sheet.ContainerFromItem(inline));
        var revealTree = await RowActionAsync(sheetRow, "Reveal in Details Tree");
        Click(revealTree);
        TreeViewItem? treeRow = null;
        await UiTestHost.WaitForAsync(() => (treeRow = tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(
            row => row.IsFocused && row.DataContext is PropertyNodeViewModel node && node.CapturedPath == WestStatus)) is not null);
        Assert.Equal("Ready west", runspace.SelectedPropertyValue);
        var root = Assert.Single(runspace.InspectorEntries, item => item.CapturedPath == Route);
        Assert.True(runspace.SetInlineInspectorExpanded(root, false));
        Assert.Null(runspace.FindInlineSheetRow(WestStatus));
        runspace.IsInspectorCategorized = true;
        var category = Assert.Single(runspace.InspectorSheetItems.OfType<InspectorCategoryHeader>(),
            header => header.Name == (root.Category ?? "Misc"));
        vm.SetInspectorCategoryExpanded(runspace, category, expanded: false);
        Assert.Null(runspace.FindInspectorSheetPath(Route));
        Assert.True(treeRow!.Focus());
        var treeHeader = treeRow.GetVisualDescendants().OfType<Control>().Single(control =>
            control.Name == "PART_Header" && ReferenceEquals(control.TemplatedParent, treeRow));
        var revealSheet = await RowActionAsync(treeHeader, "Reveal in Properties");
        Click(revealSheet);
        await UiTestHost.WaitForAsync(() => sheet.IsKeyboardFocusWithin &&
            sheet.SelectedItem is InspectorInlineRowViewModel { Node.CapturedPath: WestStatus });
        Assert.Equal("Ready west", runspace.SelectedPropertyValue);

        dialog = await OpenPickerByShortcutAsync(window);
        await TypePathAsync(dialog, WestStatus);
        var retiredAccept = dialog.FindControl<Button>("InspectorPathAccept")!;
        runspace.SelectedInspectorTarget = runspace.InspectorTargets[1];
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && runspace.InspectedTarget == runspace.InspectorTargets[1]);
        retiredAccept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.NotEqual(WestStatus, runspace.SelectedPropertyPath);
        Assert.Null(runspace.FindInspectorTreeNode(WestStatus));
    }

    [AvaloniaFact]
    public async Task RootCollectionPathRevealsTheSheetRowWithoutLoadingAnotherPage()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1100;
        window.Height = 790;
        var inspector = window.FindControl<InspectorToolView>("InspectorPropertiesView")!;
        var runspace = vm.SelectedRunspace!;
        const string found = "$['West'][0]";
        const string uncaptured = "$['West'][25]";
        runspace.CommandText = "[ordered]@{ West = @('Ready'; 1..36); East = 'Archive' }";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.FindInspectorTreeNode(found) is not null);
        Assert.Contains(runspace.FindInspectorTreeNode("$['West']")!.Children, child => child.IsCollectionPage);
        Assert.Null(runspace.FindInspectorTreeNode(uncaptured));
        var snapshot = runspace.CurrentInspectorSnapshot;
        var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        filter.Text = "Ready";
        Assert.True(filter.Focus());
        var dialog = await OpenPickerByShortcutAsync(window);
        dialog.KeyTextInput(uncaptured);
        var accept = dialog.FindControl<Button>("InspectorPathAccept")!;
        await UiTestHost.WaitForAsync(() => !accept.IsEnabled);
        dialog.FindControl<TextBox>("InspectorPathQuery")!.Text = string.Empty;
        await TypePathAsync(dialog, found);
        Assert.Equal("Go to Path", accept.Content);
        Press(dialog, Key.Enter, PhysicalKey.Enter);
        var sheet = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        await UiTestHost.WaitForAsync(() => sheet.IsKeyboardFocusWithin && runspace.SelectedPropertyPath == found);
        Assert.False(inspector.FindControl<ToggleButton>("InspectorDetailsToggle")!.IsChecked);
        Assert.Equal("Ready", runspace.SelectedPropertyValue);
        Assert.Equal("Ready", runspace.InspectorSearchText);
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        Assert.Null(runspace.FindInspectorTreeNode(uncaptured));
    }

    private static async Task<MenuItem> RowActionAsync(Control anchor, string caption)
    {
        var owner = TopLevel.GetTopLevel(anchor)!;
        Press(owner, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => anchor.ContextMenu?.IsOpen == true);
        var menuItem = Assert.Single(anchor.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, caption));
        await UiTestHost.WaitForAsync(() => menuItem.Bounds.Width > 0 && menuItem.IsEffectivelyVisible);
        return menuItem;
    }

    private static async Task<InspectorPathPickerWindow> OpenPickerByShortcutAsync(MainWindow window)
    {
        Press(window, Key.G, PhysicalKey.G, RawInputModifiers.Control);
        return await FindPickerAsync(window);
    }

    private static async Task<InspectorPathPickerWindow> FindPickerAsync(MainWindow window)
    {
        InspectorPathPickerWindow? picker = null;
        await UiTestHost.WaitForAsync(() => (picker = window.OwnedWindows.OfType<InspectorPathPickerWindow>().FirstOrDefault(
            candidate => candidate.IsVisible && candidate.FindControl<TextBox>("InspectorPathQuery")?.IsFocused == true)) is not null);
        return picker!;
    }

    private static async Task TypePathAsync(InspectorPathPickerWindow dialog, string path)
    {
        dialog.KeyTextInput(path);
        var choices = dialog.FindControl<ListBox>("InspectorPathChoices")!;
        await UiTestHost.WaitForAsync(() => choices.SelectedItem is InspectorPathChoice choice && choice.Path == path);
    }

    private static void Click(Control control)
    {
        var host = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, host)!.Value;
        host.MouseMove(point);
        host.MouseDown(point, MouseButton.Left);
        host.MouseUp(point, MouseButton.Left);
    }

    private static void Press(TopLevel window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        if (window.IsVisible) window.KeyRelease(key, modifiers, physical, null);
    }
}
