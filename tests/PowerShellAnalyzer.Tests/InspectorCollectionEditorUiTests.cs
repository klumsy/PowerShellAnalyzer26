using System.Management.Automation;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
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
using PowerShellAnalyzer.Application.Models;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorCollectionEditorUiTests
{
    private const string ArrayPath = "$.Samples";
    private const string ItemPath = "$.Samples[1]";
    private const string OtherItemsPath = "$.OtherItems";

    [AvaloniaTheory]
    [InlineData("array", "Value types vary by slot")]
    [InlineData("list", "List<Object> | Value types vary by slot")]
    [InlineData("array-list", "ArrayList | Value types vary by slot")]
    public async Task MixedCollectionEditorShowsStoredMembersAndDoesNotLeaveStaleExpandedRowsAfterAMove(string kind, string typeLabel)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1100;
        window.Height = 750;
        window.SetInspectorPaneWidth(270);
        var owner = Assert.Single(vm.Runspaces);
        owner.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        owner.IsHierarchicalResultsMode = true;
        var setup = kind switch
        {
            "list" => "$plan = [System.Collections.Generic.List[object]]::new(); $plan.Add($task); $plan.Add(7); $plan.Add('inspect')",
            "array-list" => "$plan = [System.Collections.ArrayList]::new(); [void]$plan.Add($task); [void]$plan.Add(7); [void]$plan.Add('inspect')",
            _ => "$plan = [object[]]@($task, 7, 'inspect')"
        };
        owner.CommandText = $$"""
            $task = [pscustomobject]@{ Station = 'North Pier'; Duty = 'Night relay'; Ready = $true }
            $task | Add-Member ScriptProperty Unread { throw 'not evaluated' }
            {{setup}}
            [pscustomobject]@{ Name = 'Relay plan'; Plan = $plan }
            [pscustomobject]@{ Name = 'Original plan'; Plan = $plan }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !owner.IsBusy && owner.HierarchicalResultRoots.Count == 2 && owner.InspectorTargets.Count == 2);
        var source = owner.HierarchicalResultsTreeSource!;
        var (plan, path) = await ExpandPlanAsync(0);
        var (sibling, _) = await ExpandPlanAsync(1);
        var original = plan.RawValue;
        var retained = plan.Children[0].RawValue;
        source.Expand(path.Append(0));
        await UiTestHost.WaitForAsync(() => plan.Children[0].Children.Any(child => child.Name == "Station"));
        var oldFirst = plan.Children[0];
        owner.SelectedInspectorTarget = Assert.Single(owner.InspectorTargets, item => ReferenceEquals(item.RawValue, owner.ResultRows[0]));
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        Button? edit = null;
        await UiTestHost.WaitForAsync(() => (edit = inspector.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
            button is { Name: "InspectorEditCollectionButton", IsEffectivelyVisible: true, Bounds.Width: > 0,
                DataContext: PropertyEntryViewModel { Name: "Plan" } })) is not null);
        var execution = owner.LatestExecutionRequestId;
        Click(edit!);
        var dialog = await FindDialogAsync(window, "Plan", typeLabel);
        var slots = DialogControl<ListBox>(dialog, "CollectionSlots");
        var value = DialogControl<TextBox>(dialog, "CollectionValue");
        var preview = DialogControl<TreeDataGrid>(dialog, "CollectionRetainedMembers");
        Assert.False(value.IsEffectivelyVisible);
        var members = Assert.IsType<HierarchicalTreeDataGridSource<ResultSnapshotNode>>(preview.Source);
        Assert.Equal("Night relay", Assert.Single(Assert.Single(members.Items).Children, row => row.Name == "Duty").Text);
        Assert.Equal(ResultSnapshotKind.Deferred, Assert.Single(Assert.Single(members.Items).Children, row => row.Name == "Unread").Kind);
        await UiTestHost.WaitForAsync(() => slots.ContainerFromIndex(0) is { IsFocused: true } && preview.Bounds.Height > 70);
        Press(dialog, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        Assert.Equal(1, slots.SelectedIndex);
        Click(Assert.IsType<ListBoxItem>(slots.ContainerFromIndex(0)));
        Assert.True(value.IsEffectivelyVisible);
        value.Text = "46";
        Click(Assert.IsType<ListBoxItem>(slots.ContainerFromIndex(1)));
        await UiTestHost.WaitForAsync(() => preview.Source is HierarchicalTreeDataGridSource<ResultSnapshotNode> rendered &&
            rendered.Columns[0].ActualWidth >= 106 && rendered.Columns[1].ActualWidth >= 132);
        await CaptureAsync(dialog, kind == "array" ? "inspector-retained-object-collection.png" :
            $"inspector-retained-{kind}.png", shell.ContentRoot);
        Assert.Same(original, plan.RawValue);
        Click(DialogControl<Button>(dialog, "CollectionApply"));
        await WaitForDismissalAsync(window, dialog);
        await UiTestHost.WaitForAsync(() => plan.Children[0].Contents == "46" && ReferenceEquals(retained, plan.Children[1].RawValue));
        Assert.NotSame(oldFirst, plan.Children[0]);
        Assert.Empty(plan.Children[0].Children);
        source.Expand(path.Append(1));
        await UiTestHost.WaitForAsync(() => plan.Children[1].Children.Any(child => child.Name == "Station" && child.Contents == "North Pier"));
        Assert.Same(original, sibling.RawValue);
        Assert.Same(retained, sibling.Children[0].RawValue);
        Assert.Equal("7", sibling.Children[1].Contents);
        Assert.Equal(Unwrap(original)!.GetType(), Unwrap(plan.RawValue)!.GetType());
        Assert.Equal(execution, owner.LatestExecutionRequestId);
        Assert.Same(source, owner.HierarchicalResultsTreeSource);
        owner.IsHierarchicalResultsMode = false;
        await UiTestHost.WaitForAsync(() => owner.VisibleResultRows.Count == 2 &&
            owner.VisibleResultRows[0]["Plan"].StartsWith("46,", StringComparison.Ordinal));
        Assert.Contains(", 7,", owner.VisibleResultRows[1]["Plan"]);

        async Task<(HierarchicalResultNodeViewModel Node, IndexPath Path)> ExpandPlanAsync(int index)
        {
            var rootPath = new IndexPath(index);
            Assert.True(source.TryGetModelAt(rootPath, out var root));
            source.Expand(rootPath);
            await UiTestHost.WaitForAsync(() => root!.Children.Any(child => child.Name == "Plan"));
            var branch = Assert.Single(root!.Children, child => child.Name == "Plan");
            var branchPath = rootPath.Append(root.Children.IndexOf(branch));
            source.Expand(branchPath);
            await UiTestHost.WaitForAsync(() => branch.Children.Count == 3);
            return (branch, branchPath);
        }
    }

    [AvaloniaFact]
    public async Task RetainedDictionaryValueStaysReadOnlyWhileItsKeyCanBeRenamedOrCancelled()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 900;
        window.Height = 700;
        window.SetInspectorPaneWidth(260);
        var runspace = Assert.Single(vm.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = """
            $relay = [pscustomobject]@{ Station = 'North Pier'; State = 'Ready' }
            $map = [ordered]@{ 'Primary relay' = $relay; Limit = 7 }
            [pscustomobject]@{ Relays = $map; Original = $map }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 1);
        var target = Assert.IsType<PSObject>(Assert.Single(runspace.ResultRows));
        var original = Assert.IsAssignableFrom<System.Collections.IDictionary>(target.Properties["Relays"].Value);
        var held = original["Primary relay"];
        runspace.SelectedInspectorTarget = Assert.IsType<InspectorTargetViewModel>(runspace.FindInspectorTarget(target));
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var execution = runspace.LatestExecutionRequestId;

        var draft = await OpenAsync();
        var key = DialogControl<TextBox>(draft, "CollectionKey");
        key.Text = "Cancelled relay";
        draft.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await WaitForDismissalAsync(window, draft);
        Assert.Same(original, target.Properties["Relays"].Value);

        draft = await OpenAsync();
        key = DialogControl<TextBox>(draft, "CollectionKey");
        key.Text = "Backup relay";
        Click(DialogControl<Button>(draft, "CollectionApply"));
        await WaitForDismissalAsync(window, draft);
        var replacement = Assert.IsAssignableFrom<System.Collections.IDictionary>(target.Properties["Relays"].Value);
        Assert.NotSame(original, replacement);
        Assert.Same(held, replacement["Backup relay"]);
        Assert.Same(held, original["Primary relay"]);
        Assert.Same(original, target.Properties["Original"].Value);
        Assert.Equal(execution, runspace.LatestExecutionRequestId);

        async Task<InspectorCollectionEditorWindow> OpenAsync()
        {
            Button? edit = null;
            await UiTestHost.WaitForAsync(() => (edit = inspector.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                button is { Name: "InspectorEditCollectionButton", IsEffectivelyVisible: true, Bounds.Width: > 0,
                    DataContext: PropertyEntryViewModel { Name: "Relays" } })) is not null);
            Click(edit!);
            var dialog = await FindDialogAsync(window, "Relays", "Value types vary by key", "2 keys");
            Assert.Equal("Primary relay", DialogControl<TextBox>(dialog, "CollectionKey").Text);
            Assert.False(DialogControl<TextBox>(dialog, "CollectionValue").IsEffectivelyVisible);
            Assert.True(DialogControl<TreeDataGrid>(dialog, "CollectionRetainedMembers").IsEffectivelyVisible);
            return dialog;
        }
    }

    [AvaloniaFact]
    public async Task NestedCollectionDialogUsesTheSelectedPathAndRefreshesLiveResultAliases()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = 1100;
        window.Height = 760;
        window.SetInspectorPaneWidth(276);
        var runspace = Assert.Single(vm.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.IsHierarchicalResultsMode = true;
        runspace.CommandText = """
            $map = [ordered]@{ 'North pier' = 12; "O'Brien gate" = 24 }
            $plan = [pscustomobject]@{ Duty = 'Night relay'; Rates = $map }
            [pscustomobject]@{ Station = 'Harbor station'; Plan = $plan }
            $plan
            [pscustomobject]@{ Duty = 'Separate reference'; Rates = $map }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.HierarchicalResultRoots.Count == 3);
        var source = runspace.HierarchicalResultsTreeSource!;
        var nested = await ExpandChild(new IndexPath(0), "Plan");
        var edited = await ExpandChild(nested, "Rates");
        var alias = await ExpandChild(new IndexPath(1), "Rates");
        var unaffected = await ExpandChild(new IndexPath(2), "Rates");
        var original = Node(edited).RawValue;
        Assert.Same(original, Node(alias).RawValue);
        Assert.Same(original, Node(unaffected).RawValue);

        var target = Assert.IsType<InspectorTargetViewModel>(runspace.FindInspectorTarget(Assert.IsType<PSObject>(runspace.ResultRows[0])));
        runspace.SelectedInspectorTarget = target;
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var sheet = UiTestHost.FindRequiredDescendant<ListBox>(inspector, "InspectorPropertySheetList");
        await UiTestHost.WaitForAsync(() => runspace.InspectionRequest is null &&
            runspace.InspectorEntries.Any(entry => entry is { Name: "Plan", CanExpandInline: true }));
        var plan = Assert.Single(runspace.InspectorEntries, entry => entry.Name == "Plan");
        await UiTestHost.WaitForAsync(() => sheet.ContainerFromItem(plan) is { Bounds.Height: > 0 });
        Click(UiTestHost.FindRequiredDescendant<Button>(sheet.ContainerFromItem(plan)!, "InspectorRootDisclosure"));
        const string path = "$.Plan.Rates";
        await UiTestHost.WaitForAsync(() => Row() is { Bounds.Height: > 0 } &&
            runspace.FindInlineSheetRow(path) is { Node.CanEditNestedCollection: true });
        var transcript = runspace.TranscriptBlocks.Count;
        Click(UiTestHost.FindRequiredDescendant<Button>(Row()!, "InspectorEditNestedItems"));
        var cancelled = await FindDialogAsync(window, path, "Value types vary by key", "2 keys");
        DialogControl<TextBox>(cancelled, "CollectionValue").Text = "99";
        cancelled.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await WaitForDismissalAsync(window, cancelled);
        Assert.Same(original, Node(edited).RawValue);

        Click(Row()!);
        window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        var dialog = await FindDialogAsync(window, path, "Value types vary by key", "2 keys");
        DialogControl<TextBox>(dialog, "CollectionValue").Text = "46";
        await CaptureAsync(dialog, "inspector-nested-collection-editor.png", shell.ContentRoot);
        Click(DialogControl<Button>(dialog, "CollectionApply"));
        await WaitForDismissalAsync(window, dialog);
        await UiTestHost.WaitForAsync(() => Node(edited).Children.FirstOrDefault()?.Contents == "46" && Row() is { IsFocused: true });
        Assert.Equal("46", Node(alias).Children[0].Contents);
        Assert.Same(Node(alias).RawValue, Node(edited).RawValue);
        Assert.Same(original, Node(unaffected).RawValue);
        Assert.Equal("12", Node(unaffected).Children[0].Contents);
        Assert.Same(source, runspace.HierarchicalResultsTreeSource);
        Assert.Same(target, runspace.InspectedTarget);
        Assert.Equal(transcript, runspace.TranscriptBlocks.Count);
        Assert.True(runspace.FindInlineSheetRow(path)!.Node.CanEditNestedCollection);
        await CaptureAsync(window, "inspector-nested-collection-applied.png", shell.ContentRoot);

        ListBoxItem? Row() => runspace.FindInlineSheetRow(path) is { } row ? sheet.ContainerFromItem(row) as ListBoxItem : null;
        HierarchicalResultNodeViewModel Node(IndexPath index) => source.TryGetModelAt(index, out var node) ? node! : throw new InvalidOperationException();
        async Task<IndexPath> ExpandChild(IndexPath parent, string name)
        {
            source.Expand(parent);
            await UiTestHost.WaitForAsync(() => Node(parent).Children.Any(child => child.Name == name));
            var child = Assert.Single(Node(parent).Children, item => item.Name == name);
            var index = parent.Append(Node(parent).Children.IndexOf(child));
            source.Expand(index);
            await UiTestHost.WaitForAsync(() => Node(index).Children.Count != 0);
            return index;
        }
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task StagedDictionaryChangesRefreshOnlyTheExactExpandedResultsBranch(bool mixed, bool changeKeys)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = 700;
        window.Height = 760;
        window.SetInspectorPaneWidth(220);
        var runspace = Assert.Single(vm.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.IsHierarchicalResultsMode = true;
        runspace.CommandText = mixed ? """
            $routes = [ordered]@{ 'North pier' = $true; "O'Brien gate" = 38; 'South terminal' = 'Inbound' }
            [pscustomobject]@{ Label = 'Selected station'; Routes = $routes }
            [pscustomobject]@{ Label = 'Shared reference'; Routes = $routes }
            """ : """
            $routes = [System.Collections.Generic.OrderedDictionary[string,int]]::new([StringComparer]::OrdinalIgnoreCase)
            $routes.Add('North pier', 74)
            $routes.Add("O'Brien gate", 38)
            $routes.Add('South terminal', 61)
            [pscustomobject]@{ Label = 'Selected station'; Routes = $routes }
            [pscustomobject]@{ Label = 'Shared reference'; Routes = $routes }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.HierarchicalResultRoots.Count == 2 &&
            runspace.InspectorTargets.Count == 2);
        var source = runspace.HierarchicalResultsTreeSource!;
        var first = await ExpandMap(0);
        var sibling = await ExpandMap(1);
        var original = first.RawValue;
        var key = first.Children[1];
        var siblingKey = sibling.Children[1];
        Assert.Same(original, sibling.RawValue);
        Assert.Equal(ResultHierarchyRowShape.Dictionary, key.Shape);
        Assert.True(source.TryGetModelAt(new IndexPath(0), out var ownerRow));
        source.RowSelection!.SelectedIndex = new IndexPath(0, ownerRow!.Children.IndexOf(first), 1);
        Assert.Same(key, source.RowSelection.SelectedItem);
        var target = Assert.Single(runspace.InspectorTargets, item => ReferenceEquals(item.RawValue, runspace.ResultRows[0]));
        runspace.SelectedInspectorTarget = target;
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var edit = await FindEditAsync();
        Assert.Equal("Edit items in Routes", AutomationProperties.GetName(edit));
        var draftSnapshot = runspace.CurrentInspectorSnapshot;

        Click(edit);
        var typeLabel = mixed ? "Value types vary by key" : "Value type: Int32";
        var dialog = await FindDialogAsync(window, "Routes", typeLabel, "3 keys");
        await StageAsync(dialog);
        Assert.Same(draftSnapshot, runspace.CurrentInspectorSnapshot);
        Assert.Equal("38", key.Contents);
        Assert.Equal("38", siblingKey.Contents);
        await CaptureAsync(dialog, changeKeys ? (mixed ? "inspector-key-edit-mixed-staged.png" : "inspector-key-edit-staged.png") :
            mixed ? "inspector-literal-map-staged.png" : "inspector-dictionary-staged.png", shell.ContentRoot);
        dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await WaitForDismissalAsync(window, dialog);
        Assert.Same(original, first.RawValue);
        Assert.Equal("38", key.Contents);

        Click(await FindEditAsync());
        dialog = await FindDialogAsync(window, "Routes", typeLabel, "3 keys");
        await StageAsync(dialog);
        dialog.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        await WaitForDismissalAsync(window, dialog);
        await UiTestHost.WaitForAsync(() => key.Contents == "46");
        Assert.Same(source, runspace.HierarchicalResultsTreeSource);
        Assert.Same(key, first.Children[changeKeys ? 0 : 1]);
        Assert.Same(key, source.RowSelection.SelectedItem);
        Assert.Same(siblingKey, sibling.Children[1]);
        Assert.Same(original, sibling.RawValue);
        Assert.NotSame(original, first.RawValue);
        Assert.Equal("38", siblingKey.Contents);
        Assert.Equal(changeKeys ? ["O'Brien gate", "Outbound terminal", "East ramp"] : new[] { "North pier", "O'Brien gate", "South terminal" },
            first.Children.Select(child => child.Name));
        Assert.Same(target, runspace.InspectedTarget);
        var snapshot = Assert.IsType<ObjectInspectionSnapshot>(runspace.CurrentInspectorSnapshot);
        var route = Assert.Single(Assert.Single(snapshot.Tree).Children, child => child.Name == "Routes");
        Assert.Equal("46", Assert.Single(route.Children, child => child.CapturedPath == "$.Routes['O''Brien gate']").DisplayValue);
        if (changeKeys)
        {
            var newKey = Assert.Single(first.Children, child => child.Name == "East ramp");
            Assert.Equal(12, Assert.IsType<int>(newKey.RawValue));
            Assert.DoesNotContain(sibling.Children, item => item.Name == "East ramp");
        }
        await CaptureAsync(window, changeKeys ? (mixed ? "inspector-key-edit-mixed-applied.png" : "inspector-key-edit-applied.png") :
            mixed ? "inspector-literal-map-applied-220.png" : "inspector-dictionary-applied-220.png", shell.ContentRoot);
        if (changeKeys && !mixed)
        {
            Click(await FindEditAsync());
            var clearing = await FindDialogAsync(window, "Routes", typeLabel, "3 keys");
            var remove = DialogControl<Button>(clearing, "CollectionRemoveItem");
            for (var i = 0; i < 3; i++)
            {
                Click(remove);
            }
            Assert.Equal("0 keys", DialogControl<TextBlock>(clearing, "CollectionSlotCount").Text);
            Assert.True(DialogControl<Button>(clearing, "CollectionApply").IsEnabled);
            Click(DialogControl<Button>(clearing, "CollectionApply"));
            await WaitForDismissalAsync(window, clearing);
            await UiTestHost.WaitForAsync(() => first.Children.Count == 0 && !first.HasChildren);
            Assert.Null(source.RowSelection.SelectedItem);
            Assert.Equal(3, sibling.Children.Count);

            Click(await FindEditAsync());
            var refilling = await FindDialogAsync(window, "Routes", typeLabel, "0 keys");
            Click(DialogControl<Button>(refilling, "CollectionAddItem"));
            refilling.KeyTextInput("New circuit");
            Click(DialogControl<TextBox>(refilling, "CollectionValue"));
            refilling.KeyTextInput("6");
            Click(DialogControl<Button>(refilling, "CollectionApply"));
            await WaitForDismissalAsync(window, refilling);
            await UiTestHost.WaitForAsync(() => first.HasChildren && first.Children is [{ Name: "New circuit", Contents: "6" }]);
            Assert.Equal(3, sibling.Children.Count);
        }

        async Task<HierarchicalResultNodeViewModel> ExpandMap(int index)
        {
            var path = new IndexPath(index);
            Assert.True(source.TryGetModelAt(path, out var root));
            source.Expand(path);
            await UiTestHost.WaitForAsync(() => root!.Children.Any(child => child.Name == "Routes"));
            var branch = Assert.Single(root!.Children, child => child.Name == "Routes");
            source.Expand(path.Append(root.Children.IndexOf(branch)));
            await UiTestHost.WaitForAsync(() => branch.Children.Count == 3);
            return branch;
        }

        async Task<Button> FindEditAsync()
        {
            Button? button = null;
            await UiTestHost.WaitForAsync(() => (button = inspector.GetVisualDescendants().OfType<Button>().SingleOrDefault(item =>
                item.Name == "InspectorEditCollectionButton" && item.DataContext is PropertyEntryViewModel { Name: "Routes" } &&
                item is { IsEffectivelyVisible: true, Bounds.Width: > 0 })) is not null);
            return button!;
        }

        async Task StageAsync(InspectorCollectionEditorWindow dialog)
        {
            var slots = DialogControl<ListBox>(dialog, "CollectionSlots");
            var editor = DialogControl<TextBox>(dialog, "CollectionValue");
            var heading = DialogControl<TextBlock>(dialog, "CollectionValueHeading");
            var nullToggle = DialogControl<CheckBox>(dialog, "CollectionSetNull");
            Assert.False(DialogControl<Button>(dialog, "CollectionMoveUp").IsEffectivelyVisible);
            Assert.False(DialogControl<Button>(dialog, "CollectionMoveDown").IsEffectivelyVisible);
            await UiTestHost.WaitForAsync(() => slots.ContainerFromIndex(2) is { Bounds.Height: > 0 });
            if (mixed)
            {
                Assert.Equal("VALUE / BOOLEAN", heading.Text);
                Assert.False(nullToggle.IsEffectivelyVisible);
                Click(Assert.IsType<ListBoxItem>(slots.ContainerFromIndex(2)));
                Assert.Equal("VALUE / STRING", heading.Text);
                Assert.True(nullToggle.IsEffectivelyVisible);
            }
            Click(Assert.IsType<ListBoxItem>(slots.ContainerFromIndex(1)));
            Assert.Equal(mixed ? "VALUE / INT32" : "VALUE", heading.Text);
            Assert.False(nullToggle.IsEffectivelyVisible);
            Assert.Equal("O'Brien gate", DialogControl<TextBlock>(dialog, "CollectionSelectedIdentity").Text);
            Assert.Equal("38", editor.Text);
            Click(editor);
            Press(dialog, Key.A, PhysicalKey.A, RawInputModifiers.Control);
            dialog.KeyTextInput("46");
            Assert.Equal("46", editor.Text);
            if (changeKeys)
            {
                var keyInput = DialogControl<TextBox>(dialog, "CollectionKey");
                Click(Assert.IsType<ListBoxItem>(slots.ContainerFromIndex(0)));
                Click(DialogControl<Button>(dialog, "CollectionRemoveItem"));
                await UiTestHost.WaitForAsync(() => slots.ItemCount == 2 && slots.ContainerFromIndex(1) is { Bounds.Height: > 0 });
                Click(Assert.IsType<ListBoxItem>(slots.ContainerFromIndex(1)));
                Replace(keyInput, "Outbound terminal");
                Click(DialogControl<Button>(dialog, "CollectionAddItem"));
                Assert.True(keyInput.IsFocused);
                Assert.Equal(3, slots.ItemCount);
                dialog.KeyTextInput("East ramp");
                if (mixed)
                {
                    var types = DialogControl<ComboBox>(dialog, "CollectionNewValueType");
                    Assert.True(types.IsEffectivelyVisible);
                    types.SelectedItem = types.Items.OfType<InspectorCollectionValueType>().Single(type => type.Name == "Int32");
                    Assert.Equal("VALUE / INT32", heading.Text);
                }
                Replace(editor, "12");
            }

            void Replace(TextBox box, string text)
            {
                Click(box);
                Press(dialog, Key.A, PhysicalKey.A, RawInputModifiers.Control);
                dialog.KeyTextInput(text);
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(RawInputModifiers.Control)]
    [InlineData(RawInputModifiers.Meta)]
    public async Task KeyboardEditStagesValuesOrderAndSizeButCancelKeepsBothObjectSlots(RawInputModifiers modifier)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var fixture = await SeedAsync(shell);
        var snapshot = fixture.Snapshot;
        var row = Assert.Single(fixture.EditButton.GetVisualAncestors().OfType<ListBoxItem>());
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Click(row, new Point(25, row.Bounds.Height / 2));
            Assert.Same(row, fixture.Window.FocusManager!.GetFocusedElement());
            Press(fixture.Window, Key.Enter, PhysicalKey.Enter, modifier);
        });

        var dialog = await FindDialogAsync(fixture.Window);
        await StageReplacementAsync(dialog);
        Click(DialogControl<Button>(dialog, "CollectionAddItem"));
        dialog.KeyTextInput("17");
        Assert.Equal("4 slots", DialogControl<TextBlock>(dialog, "CollectionSlotCount").Text);
        fixture.AssertUnchanged();
        Click(DialogControl<Button>(dialog, "CollectionCancel"));
        await WaitForDismissalAsync(fixture.Window, dialog);

        Assert.Same(snapshot, fixture.Snapshot);
        fixture.AssertUnchanged();
        await fixture.BrowseAndSelectItemAsync();
        AssertCapturedItems(fixture, "4", "7", "9");
        await fixture.AssertClipboardSelectionAsync("7");
    }

    [AvaloniaFact]
    public async Task ApplyReplacesOnlyFirstObjectSlotAndPreservesCapturedBranchAndClipboardSelection()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var fixture = await SeedAsync(shell);
        var pagedSibling = await fixture.PageOtherItemsAsync();
        var snapshot = fixture.Snapshot;
        await fixture.BrowseAndSelectItemAsync();
        AssertCapturedItems(fixture, "4", "7", "9");
        var siblingPaths = fixture.BranchSiblingPaths();
        Assert.True(siblingPaths.Length > 1);
        await fixture.AssertClipboardSelectionAsync("7");

        Click(fixture.EditButton);
        var dialog = await FindDialogAsync(fixture.Window);
        await StageReplacementAsync(dialog);
        fixture.AssertUnchanged();
        Assert.Same(snapshot, fixture.Snapshot);
        Assert.True(fixture.HasSelectedItem("7"));
        await CaptureAsync(dialog, "inspector-edit-items-dialog.png", shell.ContentRoot);

        Click(DialogControl<Button>(dialog, "CollectionApply"));
        await WaitForDismissalAsync(fixture.Window, dialog);
        await UiTestHost.WaitForAsync(() => fixture.HasSelectedItem("10"));
        Assert.NotSame(snapshot, fixture.Snapshot);
        fixture.AssertApplied();
        Assert.Equal(siblingPaths, fixture.BranchSiblingPaths());
        AssertCapturedItems(fixture, "4", "10", "7");
        Assert.Equal(pagedSibling, fixture.CapturedItems(OtherItemsPath));
        await fixture.AssertClipboardSelectionAsync("10");
        await CaptureAsync(fixture.Window, "inspector-edit-items-applied-220.png", shell.ContentRoot);
    }

    [AvaloniaTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task ApplyRefreshesTheExactResultsArrayWithoutResettingBranches(bool expandBeforeApply, bool resize)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var fixture = await SeedAsync(shell);
        var window = fixture.Window;
        window.Width = 1080;
        window.Height = 960;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.IsHierarchicalResultsMode = true;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("HierarchicalResultsTreeGrid")!;
        var source = runspace.HierarchicalResultsTreeSource!;
        var firstPath = new IndexPath(0);
        var secondPath = new IndexPath(1);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(grid.Source, source) && grid.IsEffectivelyVisible &&
            runspace.HierarchicalResultRoots.Count == 2);
        var splitter = window.FindControl<GridSplitter>("EditorSplitter")!;
        var splitAt = splitter.TranslatePoint(new Rect(splitter.Bounds.Size).Center, window)!.Value;
        var beforeSplit = grid.Bounds.Height;
        window.MouseDown(splitAt, MouseButton.Left);
        window.MouseMove(splitAt + new Vector(0, 205), RawInputModifiers.LeftMouseButton);
        window.MouseUp(splitAt + new Vector(0, 205), MouseButton.Left);
        await UiTestHost.WaitForAsync(() => grid.Bounds.Height > beforeSplit + 140);
        var first = Node(firstPath);
        var second = Node(secondPath);
        await ExpandAsync(firstPath, first, () => first.Children.Any(child => child.Name == "Samples"));
        await ExpandAsync(secondPath, second, () => second.Children.Any(child => child.Name == "Samples"));
        var firstArray = Assert.Single(first.Children, child => child.Name == "Samples");
        var secondArray = Assert.Single(second.Children, child => child.Name == "Samples");
        var firstArrayPath = firstPath.Append(first.Children.IndexOf(firstArray));
        var secondArrayPath = secondPath.Append(second.Children.IndexOf(secondArray));
        await ExpandAsync(secondArrayPath, secondArray, () => secondArray.Children.Count == 3);
        if (expandBeforeApply)
        {
            await ExpandAsync(firstArrayPath, firstArray, () => firstArray.Children.Count == 3);
        }
        var originalItem = expandBeforeApply ? firstArray.Children[1] : null;
        var siblingItem = secondArray.Children[1];
        Assert.Same(fixture.Original, Unwrap(firstArray.RawValue));
        Assert.Same(fixture.Original, Unwrap(secondArray.RawValue));
        Click(UiTestHost.FindRequiredDescendant<TextBlock>(await RowAsync(firstPath, first), "HierarchyNameText"));
        await UiTestHost.WaitForAsync(() => ReferenceEquals(source.RowSelection?.SelectedItem, first) &&
            fixture.RowAction("InspectorEditCollectionButton") is not null);

        Click(fixture.EditButton);
        var dialog = await FindDialogAsync(window);
        await StageReplacementAsync(dialog);
        var values = resize ? new[] { 4, 10, 12, 15 } : new[] { 4, 10, 7 };
        if (resize)
        {
            var items = DialogControl<ListBox>(dialog, "CollectionSlots");
            await UiTestHost.WaitForAsync(() => items.ContainerFromIndex(2) is { Bounds.Height: > 0 });
            Click(Assert.IsType<ListBoxItem>(items.ContainerFromIndex(2)));
            Click(DialogControl<Button>(dialog, "CollectionRemoveItem"));
            Add(dialog, "12");
            Add(dialog, "15");
            Assert.Equal("4 slots", DialogControl<TextBlock>(dialog, "CollectionSlotCount").Text);
            var actions = DialogControl<Border>(dialog, "CollectionMoveBar");
            var remove = DialogControl<Button>(dialog, "CollectionRemoveItem");
            Assert.True(remove.TranslatePoint(new Point(remove.Bounds.Width, 0), actions)!.Value.X <= actions.Bounds.Width);
            fixture.AssertUnchanged();
            if (expandBeforeApply)
            {
                await CaptureAsync(dialog, "inspector-array-resize-staged.png", shell.ContentRoot);
            }
        }
        Click(DialogControl<Button>(dialog, "CollectionApply"));
        await WaitForDismissalAsync(window, dialog);

        fixture.AssertApplied(values);
        var replacement = CapturedArray(fixture.Snapshot);
        Assert.Same(source, grid.Source);
        Assert.Same(first, Node(firstPath));
        Assert.Same(second, Node(secondPath));
        Assert.Same(first, source.RowSelection!.SelectedItem);
        Assert.Same(firstArray, Node(firstArrayPath));
        Assert.Same(secondArray, Node(secondArrayPath));
        Assert.Equal(expandBeforeApply, Expanded(firstArrayPath));
        Assert.True(Expanded(secondArrayPath));
        Assert.Same(siblingItem, Node(secondArrayPath.Append(1)));
        Assert.Same(fixture.Original, Unwrap(secondArray.RawValue));
        if (!expandBeforeApply)
        {
            await ExpandAsync(firstArrayPath, firstArray, () => firstArray.Children.Count == values.Length);
        }
        var itemPath = firstArrayPath.Append(1);
        var item = Node(itemPath);
        if (originalItem is not null)
        {
            Assert.Same(originalItem, item);
        }
        var itemRow = await RowAsync(itemPath, item);
        var cell = UiTestHost.FindRequiredDescendant<TextBlock>(itemRow, "HierarchyContentsText");
        var clipboard = window.Clipboard!;
        await clipboard.SetTextAsync("clipboard sentinel");
        var point = cell.TranslatePoint(new Rect(cell.Bounds.Size).Center, window)!.Value;
        window.MouseDown(point, MouseButton.Right);
        window.MouseUp(point, MouseButton.Right);
        await UiTestHost.WaitForAsync(() => itemRow.ContextMenu?.IsOpen == true);
        var copyCell = Assert.Single(itemRow.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Copy Cell"));
        await UiTestHost.WaitForAsync(() => copyCell.IsEffectivelyVisible && copyCell.Bounds.Height > 0);
        Click(copyCell);
        await UiTestHost.WaitForAsync(() => itemRow.ContextMenu?.IsOpen != true);
        Assert.Equal(("10", "10"), (cell.Text, await clipboard.TryGetTextAsync()));
        Assert.Same(replacement, Unwrap(firstArray.RawValue));
        Assert.Equal(values.Select(value => value.ToString()), firstArray.Children.Select(child => child.Contents));
        Assert.Equal($"[{values.Length} items]", firstArray.Contents);
        Assert.Equal(new[] { "4", "7", "9" }, secondArray.Children.Select(child => child.Contents));
        await UiTestHost.WaitForAsync(() => runspace.VisibleResultRows.Any(row => row.OutputIndex == 0 && row["Samples"] == string.Join(", ", values)));
        Assert.Equal("4, 7, 9", Assert.Single(runspace.VisibleResultRows, row => row.OutputIndex == 1)["Samples"]);
        if (expandBeforeApply)
        {
            await CaptureAsync(window, resize ? "inspector-array-resize-applied.png" : "inspector-edit-items-results.png", shell.ContentRoot);
        }
        if (expandBeforeApply && resize)
        {
            Click(UiTestHost.FindRequiredDescendant<TextBlock>(await RowAsync(firstPath, first), "HierarchyNameText"));
            await UiTestHost.WaitForAsync(() => fixture.RowAction("InspectorEditCollectionButton") is not null);
            var slotsBeforeShrink = firstArray.Children.ToArray();
            Click(fixture.EditButton);
            var shrinking = await FindDialogAsync(window, count: "4 slots");
            var items = DialogControl<ListBox>(shrinking, "CollectionSlots");
            for (var i = 0; i < 2; i++)
            {
                items.SelectedIndex = items.ItemCount - 1;
                Click(DialogControl<Button>(shrinking, "CollectionRemoveItem"));
            }
            Click(DialogControl<Button>(shrinking, "CollectionApply"));
            await WaitForDismissalAsync(window, shrinking);
            await UiTestHost.WaitForAsync(() => firstArray.Contents == "[2 items]" && firstArray.Children.Count == 2);
            Assert.Equal(slotsBeforeShrink.Take(2), firstArray.Children);
            fixture.AssertApplied([4, 10]);

            Click(fixture.EditButton);
            var clearing = await FindDialogAsync(window, count: "2 slots");
            for (var i = 0; i < 2; i++) Click(DialogControl<Button>(clearing, "CollectionRemoveItem"));
            Assert.Equal("0 slots", DialogControl<TextBlock>(clearing, "CollectionSlotCount").Text);
            Click(DialogControl<Button>(clearing, "CollectionApply"));
            await WaitForDismissalAsync(window, clearing);
            await UiTestHost.WaitForAsync(() => firstArray.Contents == "[0 items]" && !firstArray.HasChildren);
            Assert.Empty(firstArray.Children);
            Assert.Equal(string.Empty, Assert.Single(runspace.VisibleResultRows, row => row.OutputIndex == 0)["Samples"]);
            Assert.Equal("4, 7, 9", Assert.Single(runspace.VisibleResultRows, row => row.OutputIndex == 1)["Samples"]);

            Click(fixture.EditButton);
            var refilling = await FindDialogAsync(window, count: "0 slots");
            Add(refilling, "32");
            Click(DialogControl<Button>(refilling, "CollectionApply"));
            await WaitForDismissalAsync(window, refilling);
            await UiTestHost.WaitForAsync(() => firstArray.Contents == "[1 item]" && firstArray.HasChildren);
            Assert.Equal("32", Assert.Single(firstArray.Children).Contents);
            Assert.Equal("32", Assert.Single(runspace.VisibleResultRows, row => row.OutputIndex == 0)["Samples"]);
            fixture.AssertApplied([32]);
        }

        static void Add(InspectorCollectionEditorWindow dialog, string value)
        {
            Click(DialogControl<Button>(dialog, "CollectionAddItem"));
            Assert.True(DialogControl<TextBox>(dialog, "CollectionValue").IsFocused);
            dialog.KeyTextInput(value);
        }

        HierarchicalResultNodeViewModel Node(IndexPath path)
        {
            Assert.True(source.TryGetModelAt(path, out var node));
            return node;
        }

        bool Expanded(IndexPath path) =>
            Assert.IsAssignableFrom<IExpander>(source.Rows[source.Rows.ModelIndexToRowIndex(path)]).IsExpanded;

        async Task ExpandAsync(IndexPath path, HierarchicalResultNodeViewModel model, Func<bool> ready)
        {
            if (!Expanded(path))
            {
                Click(UiTestHost.FindRequiredDescendant<ShapePath>(await RowAsync(path, model), "ChevronPath"));
            }
            await UiTestHost.WaitForAsync(ready);
        }

        async Task<TreeDataGridRow> RowAsync(IndexPath path, HierarchicalResultNodeViewModel model)
        {
            var index = source.Rows.ModelIndexToRowIndex(path);
            Assert.True(index >= 0);
            grid.RowsPresenter!.BringIntoView(index);
            TreeDataGridRow? row = null;
            await UiTestHost.WaitForAsync(() => (row = grid.TryGetRow(index)) is { IsEffectivelyVisible: true } &&
                ReferenceEquals(row.Model, model));
            return row!;
        }
    }

    [AvaloniaFact]
    public async Task SwitchingRunspacesAndBackInOneDispatchClosesAndCancelsOpenDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var fixture = await SeedAsync(shell);
        var vm = shell.ViewModel;
        var originalRunspace = Assert.IsType<RunspaceTabViewModel>(vm.SelectedRunspace);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var otherRunspace = Assert.Single(vm.Runspaces, item => !ReferenceEquals(item, originalRunspace));
        vm.SelectedRunspace = originalRunspace;
        await UiTestHost.WaitForAsync(() => fixture.RowAction("InspectorEditCollectionButton") is not null);

        Click(fixture.EditButton);
        var dialog = await FindDialogAsync(fixture.Window);
        await StageReplacementAsync(dialog);
        fixture.AssertUnchanged();

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            vm.SelectedRunspace = otherRunspace;
            vm.SelectedRunspace = originalRunspace;
        });
        await WaitForDismissalAsync(fixture.Window, dialog);
        Assert.Same(originalRunspace, vm.SelectedRunspace);
        fixture.AssertUnchanged();
        await UiTestHost.WaitForAsync(() => fixture.RowAction("InspectorEditCollectionButton") is not null);
        await fixture.BrowseAndSelectItemAsync();
        AssertCapturedItems(fixture, "4", "7", "9");
    }

    private static async Task<InspectorCollectionEditorWindow> FindDialogAsync(Window owner,
        string property = "Samples", string type = "Element type: Int32", string count = "3 slots")
    {
        InspectorCollectionEditorWindow? dialog = null;
        await UiTestHost.WaitForAsync(() => (dialog = owner.OwnedWindows.OfType<InspectorCollectionEditorWindow>()
            .SingleOrDefault()) is { IsVisible: true });
        Assert.NotNull(dialog);
        Assert.Equal("InspectorCollectionEditorWindow", AutomationProperties.GetAutomationId(dialog));
        Assert.Equal("Edit collection items", AutomationProperties.GetName(dialog));
        Assert.Equal("Edit Collection Items", dialog.Title);
        Assert.Equal(property, DialogControl<TextBlock>(dialog, "CollectionPropertyName").Text);
        Assert.Equal(type, DialogControl<TextBlock>(dialog, "CollectionElementType").Text);
        Assert.Equal(count, DialogControl<TextBlock>(dialog, "CollectionSlotCount").Text);
        return dialog;
    }

    private static async Task StageReplacementAsync(InspectorCollectionEditorWindow dialog)
    {
        var slots = DialogControl<ListBox>(dialog, "CollectionSlots");
        var editor = DialogControl<TextBox>(dialog, "CollectionValue");
        await UiTestHost.WaitForAsync(() => Slot(2) is { IsEffectivelyVisible: true, Bounds.Height: > 0 });
        AssertSlots((0, "4"), (1, "7"), (2, "9"));
        Click(Assert.IsType<ListBoxItem>(Slot(2)));
        await UiTestHost.WaitForAsync(() => slots.SelectedIndex == 2 && editor.Text == "9");

        Click(editor);
        Assert.True(editor.IsFocused);
        Press(dialog, Key.A, PhysicalKey.A, RawInputModifiers.Control, "a");
        dialog.KeyTextInput("10");
        await UiTestHost.WaitForAsync(() => editor.Text == "10");
        AssertSlots((0, "4"), (1, "7"), (2, "10"));
        Click(DialogControl<Button>(dialog, "CollectionMoveUp"));
        await UiTestHost.WaitForAsync(() => slots.SelectedIndex == 1 &&
            Slot(1) is { } moved && AutomationProperties.GetAutomationId(moved) == "CollectionSourceSlot2");
        AssertSlots((0, "4"), (2, "10"), (1, "7"));
        Assert.Equal("Slot [1] / Source [2]", DialogControl<TextBlock>(dialog, "CollectionSelectedIdentity").Text);

        ListBoxItem? Slot(int index) => slots.ContainerFromIndex(index) as ListBoxItem;

        void AssertSlots(params (int Source, string Value)[] expected)
        {
            Assert.Equal(expected.Length, slots.ItemCount);
            for (var i = 0; i < expected.Length; i++)
            {
                var (source, value) = expected[i];
                var slot = Assert.IsType<ListBoxItem>(Slot(i));
                Assert.Equal($"CollectionSourceSlot{source}", AutomationProperties.GetAutomationId(slot));
                Assert.Equal($"Slot [{i}], source [{source}]: {value}", AutomationProperties.GetName(slot));
            }
        }
    }

    private static T DialogControl<T>(Window dialog, string name) where T : Control =>
        Assert.IsType<T>(dialog.FindControl<T>(name));

    private static Task WaitForDismissalAsync(Window owner, Window dialog) =>
        UiTestHost.WaitForAsync(() => !dialog.IsVisible && !owner.OwnedWindows.Contains(dialog));

    private static void AssertCapturedItems(Fixture fixture, string first, string second, string third) =>
        Assert.Equal(new (string?, string)[] { ("$.Samples[0]", first), (ItemPath, second), ("$.Samples[2]", third) },
            fixture.CapturedItems());

    private static async Task CaptureAsync(TopLevel window, string fileName, string contentRoot)
    {
        var path = await UiTestHost.CaptureAsync(window, fileName, contentRoot);
        Assert.True(new FileInfo(path).Length > 0);
    }

    private static async Task<Fixture> SeedAsync(UiShellHandle shell)
    {
        var window = shell.Window;
        window.Width = 700;
        window.Height = 760;
        window.SetInspectorPaneWidth(220);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.CommandText = """
            Update-TypeData -TypeName PSA.InspectorCollectionEditorUi -DefaultDisplayPropertySet Name -Force
            $shared = [int[]](4, 7, 9)
            $first = [pscustomobject]@{
                PSTypeName = 'PSA.InspectorCollectionEditorUi'; Name = 'First'; Samples = $shared; GetterReads = 0
                OtherItems = [int[]](100..132)
            }
            $second = [pscustomobject]@{
                PSTypeName = 'PSA.InspectorCollectionEditorUi'; Name = 'Second'; Samples = $shared; GetterReads = 0
            }
            $first, $second | Add-Member ScriptProperty Deferred {
                $this.GetterReads = $this.GetterReads + 1
                return 'evaluated'
            }
            $first
            $second
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 2 &&
            runspace.InspectorTargets.Count == 2);
        var rows = runspace.ResultRows.Select(PSObject.AsPSObject).ToArray();
        var (first, second) = (rows[0], rows[1]);
        Assert.NotSame(first, second);
        Assert.Equal("First", Note(first, "Name").Value);
        Assert.Equal("Second", Note(second, "Name").Value);
        Assert.IsType<PSScriptProperty>(first.Properties["Deferred"]);
        Assert.IsType<PSScriptProperty>(second.Properties["Deferred"]);

        var target = Assert.Single(runspace.InspectorTargets, item => ReferenceEquals(item.RawValue, first));
        runspace.SelectedInspectorTarget = target;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.InspectedTarget, target) &&
            runspace.InspectionRequest is null && runspace.CurrentInspectorSnapshot is { IsPreview: false });
        var fixture = new Fixture(shell, runspace, target, first, second);
        await UiTestHost.WaitForAsync(() => fixture.RowAction("InspectorEditCollectionButton") is not null);
        Assert.Equal(700d, window.ClientSize.Width);
        Assert.Equal(220d, window.FindControl<Border>("InspectorPane")!.Bounds.Width);
        var edit = fixture.EditButton;
        Assert.Equal("Edit items in Samples", AutomationProperties.GetName(edit));
        var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(fixture.Sheet, "PART_ContentPresenter");
        Assert.True(IsInViewport(edit, viewport), "The Edit Items action must fit in the 220-DIP property sheet.");
        Assert.Same(fixture.Original, CapturedArray(fixture.Snapshot));
        Assert.True(Assert.Single(fixture.Snapshot.SummaryEntries, entry => entry.Name == "Deferred").CanReadLive);
        fixture.AssertUnchanged();
        return fixture;
    }

    private sealed class Fixture(UiShellHandle shell, RunspaceTabViewModel runspace, InspectorTargetViewModel target,
        PSObject first, PSObject second)
    {
        private readonly InspectorToolView _inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(shell.Window);

        public MainWindow Window => shell.Window;
        public ObjectInspectionSnapshot Snapshot => Assert.IsType<ObjectInspectionSnapshot>(runspace.CurrentInspectorSnapshot);
        public int[] Original { get; } = ReadArray(first);
        public ListBox Sheet => _inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        public TreeView Tree => _inspector.FindControl<TreeView>("InspectorDetailsTree")!;
        public Button EditButton => Assert.IsType<Button>(RowAction("InspectorEditCollectionButton"));

        public Button? RowAction(string name, string property = "Samples") => Sheet.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
            button.Name == name && button.DataContext is PropertyEntryViewModel entry && entry.Name == property &&
            button is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Bounds.Height: > 0, Bounds.Width: > 0 });

        public void AssertUnchanged()
        {
            Assert.Same(Original, ReadArray(first));
            AssertSiblingAndGettersUnchanged();
        }

        public void AssertApplied(int[]? expected = null)
        {
            var replacement = ReadArray(first);
            Assert.NotSame(Original, replacement);
            Assert.Equal(expected ?? [4, 10, 7], replacement);
            Assert.Same(replacement, CapturedArray(Snapshot));
            Assert.Same(target, runspace.SelectedInspectorTarget);
            Assert.Same(target, runspace.InspectedTarget);
            AssertSiblingAndGettersUnchanged();
        }

        private void AssertSiblingAndGettersUnchanged()
        {
            Assert.Same(Original, ReadArray(second));
            Assert.Equal(new[] { 4, 7, 9 }, Original);
            Assert.Equal(0, Assert.IsType<int>(Note(first, "GetterReads").Value));
            Assert.Equal(0, Assert.IsType<int>(Note(second, "GetterReads").Value));
        }

        public async Task BrowseAndSelectItemAsync()
        {
            await BrowseAsync("Samples", ArrayPath);
            await UiTestHost.WaitForAsync(() => Header(ItemPath) is { Bounds.Height: > 0 });
            Click(await BringIntoTreeViewportAsync(Assert.IsAssignableFrom<Control>(Header(ItemPath))));
            await UiTestHost.WaitForAsync(() => HasSelectedItem("7"));
        }

        public async Task<(string? Path, string Value)[]> PageOtherItemsAsync()
        {
            await BrowseAsync("OtherItems", OtherItemsPath);
            Assert.Equal(20, CapturedItems(OtherItemsPath).Length);
            Button? page = null;
            await UiTestHost.WaitForAsync(() => (page = Tree.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.Name == "InspectorCollectionPageButton" && button.IsEffectivelyVisible)) is { Bounds.Height: > 0 });
            Click(await BringIntoTreeViewportAsync(Assert.IsType<Button>(page)));
            await UiTestHost.WaitForAsync(() => Row(OtherItemsPath + "[32]") is { Bounds.Height: > 0 });
            var items = CapturedItems(OtherItemsPath);
            Assert.Equal(Enumerable.Range(0, 33).Select(index => ((string?)$"{OtherItemsPath}[{index}]", $"{100 + index}")), items);
            return items;
        }

        private async Task BrowseAsync(string property, string path)
        {
            Click(Assert.IsType<Button>(RowAction("InspectorBrowseItemsButton", property)));
            var tabs = _inspector.FindControl<TabControl>("InspectorDetailsTabs")!;
            await UiTestHost.WaitForAsync(() => tabs.SelectedIndex == 0 && Row(path) is { IsExpanded: true, IsFocused: true });
        }

        private async Task<Control> BringIntoTreeViewportAsync(Control control)
        {
            var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(Tree, "PART_ContentPresenter");
            control.BringIntoView();
            await UiTestHost.WaitForAsync(() => IsInViewport(control, viewport));
            return control;
        }

        public bool HasSelectedItem(string value) => Row(ItemPath) is { DataContext: PropertyNodeViewModel node } &&
            ReferenceEquals(Tree.SelectedItem, node) && runspace.SelectedPropertyPath == ItemPath &&
            runspace.SelectedPropertyValue == value;

        public (string? Path, string Value)[] CapturedItems(string path = ArrayPath)
        {
            var row = Assert.IsType<TreeViewItem>(Row(path));
            Assert.True(row.IsExpanded);
            return Assert.IsType<PropertyNodeViewModel>(row.DataContext).Children
                .Where(node => !node.IsCollectionPage).Select(node => (node.CapturedPath, node.DisplayValue)).ToArray();
        }

        public string?[] BranchSiblingPaths()
        {
            var root = Assert.Single(runspace.PropertyTree);
            var branch = Assert.Single(root.Children, node => node.CapturedPath == ArrayPath);
            Assert.Same(branch, Row(ArrayPath)?.DataContext);
            return root.Children.Select(node => node.CapturedPath).ToArray();
        }

        public async Task AssertClipboardSelectionAsync(string value)
        {
            Assert.True(HasSelectedItem(value));
            var pathLabel = _inspector.FindControl<TextBlock>("InspectorSelectedPath")!;
            Assert.Equal(ItemPath, pathLabel.Text);
            Assert.Equal(ItemPath, ToolTip.GetTip(pathLabel));
            var clipboard = Window.Clipboard!;
            await clipboard.SetTextAsync("clipboard sentinel");
            Click(_inspector.FindControl<Button>("InspectorCopyPathButton")!);
            Assert.Equal(ItemPath, await clipboard.TryGetTextAsync());
            Click(_inspector.FindControl<Button>("InspectorCopyValueButton")!);
            Assert.Equal(value, await clipboard.TryGetTextAsync());
        }

        private TreeViewItem? Row(string path) => Tree.GetVisualDescendants().OfType<TreeViewItem>().SingleOrDefault(row =>
            row.IsEffectivelyVisible && row.DataContext is PropertyNodeViewModel node && node.CapturedPath == path);

        private Control? Header(string path) => Row(path) is { } row ? row.GetVisualDescendants().OfType<Control>()
            .SingleOrDefault(control => control.Name == "PART_Header" && ReferenceEquals(control.TemplatedParent, row)) : null;
    }

    private static PSNoteProperty Note(PSObject value, string name) => Assert.IsType<PSNoteProperty>(value.Properties[name]);

    private static object? Unwrap(object? value) => value is PSObject wrapper ? wrapper.BaseObject : value;

    private static int[] ReadArray(PSObject value)
    {
        var note = Note(value, "Samples");
        Assert.True(note.IsSettable);
        return Assert.IsType<int[]>(Unwrap(note.Value));
    }

    private static int[] CapturedArray(ObjectInspectionSnapshot snapshot) => Assert.IsType<int[]>(Unwrap(
        Assert.Single(snapshot.SummaryEntries, entry => entry.Name == "Samples").RawValue));

    private static bool IsInViewport(Control control, Control viewport) =>
        control.TranslatePoint(default, viewport) is { } origin &&
        new Rect(viewport.Bounds.Size).Inflate(0.5).Contains(new Rect(origin, control.Bounds.Size));

    private static void Click(Control control, Point? offset = null)
    {
        var window = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(control));
        var point = control.TranslatePoint(offset ?? new Rect(control.Bounds.Size).Center, window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private static void Press(TopLevel window, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers, string? symbol = null)
    {
        window.KeyPress(key, modifiers, physicalKey, symbol);
        window.KeyRelease(key, modifiers, physicalKey, symbol);
    }
}
