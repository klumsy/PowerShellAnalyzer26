using System.Collections;
using System.Management.Automation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorDetailsEditingUiTests
{
    private const string Seed = """
        $script:treeGetterReads = 0
        $samples = [int[]]@(4, 7, 9)
        $gates = [ordered]@{ 'North pier' = 12; 'South pier' = 24 }
        $plan = [pscustomobject]@{ Zone = 'Coastal'; Threshold = 39; Gates = $gates }
        $plan | Add-Member ScriptProperty Deferred { $script:treeGetterReads++; 'unread' }
        [pscustomobject]@{ Name = 'Alder Relay'; Samples = $samples; Plan = $plan }
        [pscustomobject]@{ Name = 'Reference relay'; Samples = $samples; Gates = $gates }
        """;

    [AvaloniaFact]
    public async Task DetailsTreeStagesCollectionAndScalarEditsAndRestoresTheExactRow()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, runspace, inspector, tree) = await SeedAsync(shell);
        var root = Assert.IsType<PSObject>(runspace.ResultRows[0]);
        var plan = Assert.IsType<PSObject>(root.Properties["Plan"].Value);
        var gates = Assert.IsAssignableFrom<IDictionary>(Unwrap(plan.Properties["Gates"].Value));
        var target = runspace.InspectedTarget;
        var transcript = runspace.TranscriptBlocks.ToArray();
        const string gatesPath = "$.Plan.Gates";
        SetFilter(inspector, "Gates");
        var gatesRow = await FindRowAsync(tree, gatesPath);
        await OpenMenuItemAsync(window, gatesRow, "Edit Items...");
        var collection = await FindDialogAsync<InspectorCollectionEditorWindow>(window);
        Assert.Equal(gatesPath, collection.FindControl<TextBlock>("CollectionPropertyName")!.Text);
        var input = collection.FindControl<TextBox>("CollectionValue")!;
        input.Text = "46";
        Assert.Equal(12, gates["North pier"]);
        Press(collection, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !collection.IsVisible && FindRow(tree, gatesPath) is { IsFocused: true });
        Assert.Same(gates, Unwrap(plan.Properties["Gates"].Value));

        Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
        collection = await FindDialogAsync<InspectorCollectionEditorWindow>(window);
        collection.FindControl<TextBox>("CollectionValue")!.Text = "46";
        Click(collection, collection.FindControl<Button>("CollectionApply")!);
        await UiTestHost.WaitForAsync(() => !collection.IsVisible && FindRow(tree, gatesPath) is { IsFocused: true });
        Assert.Equal(gatesPath, runspace.SelectedPropertyPath);
        var editedMap = Assert.IsAssignableFrom<IDictionary>(Unwrap(plan.Properties["Gates"].Value));
        Assert.Equal(46, editedMap["North pier"]);
        Assert.Equal(12, gates["North pier"]);
        Assert.Same(gates, Unwrap(Assert.IsType<PSObject>(runspace.ResultRows[1]).Properties["Gates"].Value));

        const string valuePath = "$.Plan.Threshold";
        SetFilter(inspector, "Threshold");
        var threshold = await FindRowAsync(tree, valuePath);
        var pencil = UiTestHost.FindRequiredDescendant<Button>(threshold, "InspectorTreeEditButton");
        Assert.True(pencil.IsEffectivelyVisible);
        Click(window, pencil);
        var scalar = await FindDialogAsync<DebuggerLocalValueWindow>(window);
        Assert.Equal(valuePath, scalar.FindControl<TextBlock>("VariableName")!.Text);
        scalar.FindControl<TextBox>("VariableInput")!.Text = "48";
        Click(scalar, scalar.FindControl<Button>("ApplyLocalValueButton")!);
        await UiTestHost.WaitForAsync(() => !scalar.IsVisible && FindRow(tree, valuePath) is { IsFocused: true });
        Assert.Equal(48, plan.Properties["Threshold"].Value);
        Assert.Equal("48", runspace.SelectedPropertyValue);
        Assert.Equal(valuePath, runspace.SelectedPropertyPath);
        Assert.Equal(InspectorSelectionOrigin.Tree, runspace.InspectorSelectionSource);
        Assert.Same(target, runspace.InspectedTarget);
        Assert.Equal(transcript, runspace.TranscriptBlocks.ToArray());
        Assert.Equal(0, Assert.IsType<PowerShellSession>(runspace.Session).NativeRunspace.SessionStateProxy.PSVariable.GetValue("treeGetterReads"));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-details-edit-applied.png", shell.ContentRoot)));
    }

    [AvaloniaFact]
    public async Task DetailsUsesRootCollectionAuthorityAndRetiresTheModalOnTargetChange()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, runspace, inspector, tree) = await SeedAsync(shell);
        SetFilter(inspector, "Deferred");
        var deferred = await FindRowAsync(tree, "$.Plan.Deferred");
        Assert.False(UiTestHost.FindRequiredDescendant<Button>(deferred, "InspectorTreeEditButton").IsEffectivelyVisible);

        const string path = "$.Samples";
        SetFilter(inspector, "Samples");
        var row = await FindRowAsync(tree, path);
        var button = UiTestHost.FindRequiredDescendant<Button>(row, "InspectorTreeEditButton");
        Assert.True(button.IsEffectivelyVisible);
        var first = Assert.IsType<PSObject>(runspace.ResultRows[0]);
        var original = Assert.IsType<int[]>(Unwrap(first.Properties["Samples"].Value));
        Click(window, button);
        var dialog = await FindDialogAsync<InspectorCollectionEditorWindow>(window);
        Assert.Equal("Samples", dialog.FindControl<TextBlock>("CollectionPropertyName")!.Text);
        dialog.FindControl<TextBox>("CollectionValue")!.Text = "88";
        var other = Assert.IsType<InspectorTargetViewModel>(runspace.FindInspectorTarget(Assert.IsType<PSObject>(runspace.ResultRows[1])));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "inspector-details-edit-items.png", shell.ContentRoot)));
        Click(dialog, dialog.FindControl<Button>("CollectionApply")!);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && FindRow(tree, path) is { IsFocused: true });
        var replacement = Assert.IsType<int[]>(Unwrap(first.Properties["Samples"].Value));
        Assert.Equal([88, 7, 9], replacement);
        Assert.Same(original, Unwrap(Assert.IsType<PSObject>(other.RawValue).Properties["Samples"].Value));

        Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
        dialog = await FindDialogAsync<InspectorCollectionEditorWindow>(window);
        dialog.FindControl<TextBox>("CollectionValue")!.Text = "99";
        runspace.SelectedInspectorTarget = other;
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && ReferenceEquals(runspace.InspectedTarget, other));
        Assert.Same(replacement, Unwrap(first.Properties["Samples"].Value));
        Assert.Equal([88, 7, 9], replacement);
        Assert.Equal([4, 7, 9], original);
        Assert.Equal("Reference relay", Assert.IsType<PSObject>(other.RawValue).Properties["Name"].Value);
    }

    private static async Task<(MainWindow, RunspaceTabViewModel, InspectorToolView, TreeView)> SeedAsync(UiShellHandle shell)
    {
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 1180;
        window.Height = 930;
        window.SetInspectorPaneWidth(334);
        var runspace = owner.SelectedRunspace!;
        runspace.CommandText = Seed;
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 2 &&
            runspace.ResultRows[0] is { } first && runspace.FindInspectorTarget(first) is not null);
        runspace.SelectedInspectorTarget = runspace.FindInspectorTarget(Assert.IsType<PSObject>(runspace.ResultRows[0]));
        await UiTestHost.WaitForAsync(() => runspace.InspectionRequest is null && runspace.PropertyTree.Count > 0);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var tree = inspector.FindControl<TreeView>("InspectorDetailsTree")!;
        inspector.FindControl<TabControl>("InspectorDetailsTabs")!.SelectedIndex = 0;
        inspector.FindControl<ToggleButton>("InspectorDetailsToggle")!.IsChecked = true;
        await UiTestHost.WaitForAsync(() => tree.IsEffectivelyVisible && tree.Bounds.Height > 0);
        return (window, runspace, inspector, tree);
    }

    private static void SetFilter(InspectorToolView inspector, string filter) =>
        inspector.FindControl<TextBox>("InspectorPropertyFilter")!.Text = filter;

    private static TreeViewItem? FindRow(TreeView tree, string path) =>
        tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(row => row.IsEffectivelyVisible &&
            row.DataContext is PropertyNodeViewModel node && node.CapturedPath == path && row.Bounds.Height > 0);

    private static async Task<TreeViewItem> FindRowAsync(TreeView tree, string path)
    {
        TreeViewItem? row = null;
        await UiTestHost.WaitForAsync(() => (row = FindRow(tree, path)) is not null);
        Header(row!).BringIntoView();
        return row!;
    }

    private static Control Header(TreeViewItem row) => row.GetVisualDescendants().OfType<Control>().Single(control =>
        control.Name == "PART_Header" && ReferenceEquals(control.TemplatedParent, row));

    private static async Task OpenMenuItemAsync(MainWindow window, TreeViewItem row, string title)
    {
        var header = Header(row);
        Click(window, header, MouseButton.Right);
        MenuItem? item = null;
        await UiTestHost.WaitForAsync(() =>
            (item = header.ContextMenu?.Items.OfType<MenuItem>().SingleOrDefault(menu => Equals(menu.Header, title))) is { Bounds.Width: > 0 });
        item!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
    }

    private static async Task<T> FindDialogAsync<T>(MainWindow window) where T : Window
    {
        T? dialog = null;
        await UiTestHost.WaitForAsync(() => (dialog = window.OwnedWindows.OfType<T>().SingleOrDefault()) is
            { IsVisible: true, Bounds.Width: > 0, Bounds.Height: > 0 });
        return dialog!;
    }

    private static object? Unwrap(object? value) => value is PSObject wrapper ? wrapper.BaseObject : value;

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        if (window.IsVisible) window.KeyRelease(key, modifiers, physical, null);
    }

    private static void Click(Window window, Control control, MouseButton button = MouseButton.Left)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, Math.Min(9, control.Bounds.Height / 2)), window)!.Value;
        window.MouseDown(point, button);
        window.MouseUp(point, button);
    }
}
