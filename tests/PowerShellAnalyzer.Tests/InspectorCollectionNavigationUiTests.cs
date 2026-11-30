using System.Management.Automation;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorCollectionNavigationUiTests
{
    [AvaloniaFact]
    public async Task PointerAndEnterRevealExactCapturedCollectionsAtMinimumWidth()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.SetInspectorPaneWidth(220);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var tree = inspector.FindControl<TreeView>("InspectorDetailsTree")!;
        var tabs = inspector.FindControl<TabControl>("InspectorDetailsTabs")!;
        var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.CommandText = """
            Update-TypeData -TypeName PSA.CollectionNavigation -DefaultDisplayPropertySet Name -Force
            $item = [pscustomobject]@{
                PSTypeName = 'PSA.CollectionNavigation'
                Name = 'North station'
                'Scan items' = @('Zulu', 'Alpha', 'Bravo')
                Codes = [ordered]@{ west = 7; east = 3 }
                Empty = @()
                Nested = [pscustomobject]@{ 'Scan items' = @('Wrong branch') }
            }
            $item | Add-Member ScriptProperty Deferred { throw 'Do not invoke during Browse' }
            $item
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && SheetRow("Scan items") is not null &&
            SheetRow("Deferred") is not null);
        var snapshot = runspace.CurrentInspectorSnapshot;
        var target = runspace.SelectedInspectorTarget;
        const string sequencePath = "$.'Scan items'";

        var deferredRow = SheetRow("Deferred")!;
        Click(deferredRow);
        var original = runspace.ActiveInspectorEntry;
        Assert.Equal("Deferred", original?.Name);
        var read = inspector.FindControl<Button>("InspectorReadSelectedButton")!;
        await UiTestHost.WaitForAsync(() => read.IsEffectivelyVisible && read.IsEffectivelyEnabled);

        Assert.Equal(new Size(700, 560), window.ClientSize);
        Assert.Equal(220, window.FindControl<Border>("InspectorPane")!.Bounds.Width);
        var browse = BrowseButton("Scan items");
        Assert.Equal("Browse captured items in Scan items", AutomationProperties.GetName(browse));
        var sheetViewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(list, "PART_ContentPresenter");
        Assert.True(Bounds(sheetViewport).Contains(Bounds(browse)));
        Assert.InRange(browse.Bounds.Width, 20, 26);
        Assert.DoesNotContain(new[] { "Name", "Empty", "Nested", "Deferred" }, name =>
            SheetRow(name)!.GetVisualDescendants().OfType<Button>().Any(button =>
                button.Name == "InspectorBrowseItemsButton" && button.IsEffectivelyVisible));

        // Clicking a different row's affordance must not alter the current action owner.
        Click(browse);
        await AssertRevealedAsync(sequencePath);
        Assert.Same(original, list.SelectedItem);
        Assert.Same(original, runspace.ActiveInspectorEntry);
        Assert.Equal("$.Deferred", runspace.SelectedPropertyPath);
        Assert.True(read.IsEffectivelyVisible && read.IsEffectivelyEnabled);
        Assert.Equal(
            new[] { (sequencePath + "[0]", "Zulu"), (sequencePath + "[1]", "Alpha"), (sequencePath + "[2]", "Bravo") },
            Items(sequencePath));
        var detailsViewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(tree, "PART_ContentPresenter");
        var itemHeaders = Enumerable.Range(0, 3).Select(index => Header(sequencePath + $"[{index}]")).ToArray();
        Assert.All(itemHeaders, header => Assert.True(Bounds(detailsViewport).Contains(Bounds(Assert.IsType<Grid>(header)))));
        Assert.True(Bounds(itemHeaders[0]!).Bottom <= Bounds(itemHeaders[1]!).Top);
        Assert.True(Bounds(itemHeaders[1]!).Bottom <= Bounds(itemHeaders[2]!).Top);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-browse-items-700.png", shell.ContentRoot)));

        // Enter on a selected map row switches from Raw to Tree, but does not select a tree owner.
        Click(Assert.Single(tabs.Items.OfType<TabItem>(), tab => Equals(tab.Header, "Raw")));
        Click(SheetRow("Codes")!);
        var codes = runspace.ActiveInspectorEntry;
        Press(Key.Enter, PhysicalKey.Enter);
        await AssertRevealedAsync("$.Codes");
        Assert.Same(codes, runspace.ActiveInspectorEntry);
        Assert.Equal("$.Codes", runspace.SelectedPropertyPath);
        Assert.Equal(new[] { ("$.Codes['west']", "7"), ("$.Codes['east']", "3") }, Items("$.Codes"));
        Press(Key.Down, PhysicalKey.ArrowDown);
        Press(Key.Down, PhysicalKey.ArrowDown);
        Press(Key.Enter, PhysicalKey.Enter);
        Assert.Equal("$.Codes['east']", runspace.SelectedPropertyPath);
        Assert.Null(runspace.ActiveInspectorEntry);
        Click(inspector.FindControl<Button>("InspectorCopyValueButton")!);
        Assert.Equal("3", await window.Clipboard!.TryGetTextAsync());

        // A direct name filter may hide other branches, but the matching collection still has all its captured items.
        Assert.True(filter.Focus());
        window.KeyTextInput("Scan items");
        await UiTestHost.WaitForAsync(() => SheetRow("Scan items") is not null && SheetRow("Codes") is null);
        Click(BrowseButton("Scan items"));
        await AssertRevealedAsync(sequencePath);
        Assert.Equal("Scan items", filter.Text);
        Assert.Equal(3, Items(sequencePath).Length);
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        Assert.Null(list.SelectedItem);
        Assert.Null(tree.SelectedItem);
        Assert.Null(runspace.SelectedPropertyPath);

        // With no selection, the focused disclosure is still the origin of the first Down.
        Press(Key.Down, PhysicalKey.ArrowDown);
        var firstPath = sequencePath + "[0]";
        Assert.Equal(firstPath, runspace.SelectedPropertyPath);
        Assert.Same(Row(firstPath)!.DataContext, tree.SelectedItem);
        Assert.True(Row(firstPath)!.IsFocused);
        Assert.True(Bounds(detailsViewport).Contains(Bounds(Header(firstPath)!)));
        Assert.Equal("Zulu", runspace.SelectedPropertyValue);
        Assert.Null(list.SelectedItem);
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-browse-first-item-700.png", shell.ContentRoot)));

        // A newer focus intent wins over the queued reveal.
        var command = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Click(BrowseButton("Scan items"));
            Assert.True(command.Focus());
        });
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.True(command.IsFocused);
        Assert.Same(target, runspace.SelectedInspectorTarget);

        ListBoxItem? SheetRow(string name) => list.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(row =>
            row is { IsEffectivelyVisible: true, Bounds.Height: > 0, DataContext: PropertyEntryViewModel entry } && entry.Name == name);

        Button BrowseButton(string name) => Assert.Single(SheetRow(name)!.GetVisualDescendants().OfType<Button>(),
            button => button.Name == "InspectorBrowseItemsButton" && button.IsEffectivelyVisible);

        TreeViewItem? Row(string path) => tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(row =>
            row is { IsEffectivelyVisible: true, DataContext: PropertyNodeViewModel node } && node.CapturedPath == path);

        Control? Header(string path) => Row(path) is { } row ? row.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(control => control.Name == "PART_Header" && ReferenceEquals(control.TemplatedParent, row)) : null;

        (string, string)[] Items(string path) => Assert.IsType<PropertyNodeViewModel>(Row(path)!.DataContext).Children
            .Select(child => (Assert.IsType<string>(child.CapturedPath), child.DisplayValue)).ToArray();

        async Task AssertRevealedAsync(string path)
        {
            await UiTestHost.WaitForAsync(() => tabs.SelectedIndex == 0 && Row(path) is { IsExpanded: true, IsFocused: true } &&
                Header(path) is { Bounds.Height: > 0 });
            var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(tree, "PART_ContentPresenter");
            await UiTestHost.WaitForAsync(() => Bounds(viewport).Contains(Bounds(Header(path)!)));
            Assert.Same(target, runspace.SelectedInspectorTarget);
            Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        }

        Rect Bounds(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);

        void Click(Control control)
        {
            var point = Bounds(control).Center;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }

        void Press(Key key, PhysicalKey physicalKey)
        {
            window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
            window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
        }
    }

    [AvaloniaFact]
    public async Task BrowseQueuedBeforeSameDispatchRunspaceRoundTripDoesNotReclaimFocus()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.SetInspectorPaneWidth(220);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var tree = inspector.FindControl<TreeView>("InspectorDetailsTree")!;
        var origin = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
        var first = await SeedAsync("[pscustomobject]@{ Samples = @(21, 42) }");
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = await SeedAsync("[pscustomobject]@{ Samples = @(9, 5) }");
        vm.SelectedRunspace = first;
        var firstTree = first.PropertyTree;
        var secondTree = second.PropertyTree;
        var firstSnapshot = first.CurrentInspectorSnapshot;
        var secondSnapshot = second.CurrentInspectorSnapshot;
        var branch = Assert.Single(Assert.Single(firstTree).Children);
        Button? browse = null;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(list.ItemsSource, first.InspectorSheetItems) &&
            (browse = list.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.Name == "InspectorBrowseItemsButton" && button.IsEffectivelyEnabled && button.Bounds.Width > 0)) is not null);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Assert.True(origin.Focus());
            var button = Assert.IsType<Button>(browse);
            // Keep focus unchanged so the runspace round trip, not the pointer, must retire the queued reveal.
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(branch.IsExpanded); // The request was accepted; only its focus move is queued.
            Assert.True(origin.IsFocused);
            vm.SelectedRunspace = second;
            vm.SelectedRunspace = first;
            Assert.True(origin.IsFocused);
            Assert.Same(firstTree, first.PropertyTree);
            Assert.Same(firstSnapshot, first.CurrentInspectorSnapshot);
        });

        await UiTestHost.WaitForAsync(() => ReferenceEquals(tree.ItemsSource, firstTree) &&
            tree.GetVisualDescendants().OfType<TreeViewItem>().Any(row =>
                ReferenceEquals(row.DataContext, branch) && row.Bounds.Height > 0));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Same(origin, window.FocusManager!.GetFocusedElement());
        Assert.Same(first, vm.SelectedRunspace);
        Assert.Same(firstSnapshot, first.CurrentInspectorSnapshot);
        Assert.Same(secondSnapshot, second.CurrentInspectorSnapshot);
        Assert.Same(secondTree, second.PropertyTree);
        Assert.False(Assert.Single(Assert.Single(secondTree).Children).IsExpanded);

        async Task<RunspaceTabViewModel> SeedAsync(string script)
        {
            var runspace = vm.SelectedRunspace!;
            runspace.CommandText = script;
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.CurrentInspectorSnapshot is not null);
            return runspace;
        }
    }

    [AvaloniaFact]
    public async Task BrowseOfPreviouslyCapturedLiveCollectionDoesNotCallGetterOrEnumeratorAgain()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.SetInspectorPaneWidth(220);
        var runspace = shell.ViewModel.SelectedRunspace!;
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        runspace.CommandText = """
            Add-Type -TypeDefinition @'
            using System.Collections;
            public sealed class InspectorBrowseWitness {
                public static int GetterCalls;
                public static int EnumeratorCalls;
                public string Label => "Station North";
                public IEnumerable Samples {
                    get { ++GetterCalls; return new SampleSequence(); }
                }
                private sealed class SampleSequence : IEnumerable {
                    public IEnumerator GetEnumerator() {
                        ++EnumeratorCalls;
                        return new[] { "West", "East" }.GetEnumerator();
                    }
                }
            }
            '@
            Update-TypeData -TypeName InspectorBrowseWitness -DefaultDisplayPropertySet Label -Force
            [InspectorBrowseWitness]::new()
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.CurrentInspectorSnapshot is not null);
        var type = PSObject.AsPSObject(runspace.CurrentInspectorRawValue!).BaseObject.GetType();
        var getter = type.GetField("GetterCalls")!;
        var enumerator = type.GetField("EnumeratorCalls")!;
        var beforeRead = Counts();
        var read = inspector.FindControl<Button>("InspectorReadLiveButton")!;
        await UiTestHost.WaitForAsync(() => read.IsEffectivelyVisible && read.Bounds.Width > 0);
        Click(read);
        Button? browse = null;
        await UiTestHost.WaitForAsync(() => (browse = inspector.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
            button.Name == "InspectorBrowseItemsButton" && button.IsEffectivelyVisible &&
            button.DataContext is PropertyEntryViewModel { Name: "Samples" } && button.IsEffectivelyEnabled)) is { Bounds.Width: > 0 });
        var captured = Counts();
        Assert.True(captured.Getter > beforeRead.Getter && captured.Enumerator > beforeRead.Enumerator);
        var snapshot = runspace.CurrentInspectorSnapshot;
        var target = runspace.SelectedInspectorTarget;
        var selection = runspace.ActiveInspectorEntry;
        Click(browse!);
        var tree = inspector.FindControl<TreeView>("InspectorDetailsTree")!;
        await UiTestHost.WaitForAsync(() => tree.GetVisualDescendants().OfType<TreeViewItem>().Any(row =>
            row is { IsFocused: true, IsExpanded: true, DataContext: PropertyNodeViewModel { CapturedPath: "$.Samples" } }));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Equal(captured, Counts());
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        Assert.Same(target, runspace.SelectedInspectorTarget);
        Assert.Same(selection, runspace.ActiveInspectorEntry);

        (int Getter, int Enumerator) Counts() =>
            (Assert.IsType<int>(getter.GetValue(null)), Assert.IsType<int>(enumerator.GetValue(null)));

        void Click(Control control)
        {
            var point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }
    }
}
