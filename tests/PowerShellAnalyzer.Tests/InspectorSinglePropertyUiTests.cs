using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorSinglePropertyUiTests
{
    private const string Seed = """
        Update-TypeData -TypeName PSA.SingleReadSensor -DefaultDisplayPropertySet Name -Force
        $bag = [pscustomobject]@{
            PSTypeName = 'PSA.SingleReadSensor'
            Name = 'North Sensor'
            Network = [pscustomobject]@{ Address = 'edge-north' }
        }
        $bag | Add-Member ScriptProperty Voltage { '42.5 V' }
        $bag | Add-Member ScriptProperty Temperature { '21 C' }
        $bag
        [pscustomobject]@{ Name = 'South Sensor' }
        """;

    [AvaloniaTheory]
    [InlineData("row", "$.Temperature", "21 C")]
    [InlineData("tree", "$.Network.Address", "edge-north")]
    [InlineData("cleared", null, "")]
    public async Task BulkReadPublishesValuesWithoutRetargetingTheCurrentInspectorSelection(
        string selection, string? expectedPath, string expectedValue)
    {
        using var projection = new GatedInspectionRead(gateBulk: true);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IObjectInspectionService>(projection));
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.SetInspectorPaneWidth(220);
        var runspace = await SeedAsync(shell.ViewModel);
        var before = runspace.CurrentInspectorSnapshot;
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        var readAll = inspector.FindControl<Button>("InspectorReadLiveButton")!;
        var command = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
        var copy = inspector.FindControl<Button>("InspectorCopyValueButton")!;
        var token = TestContext.Current.CancellationToken;
        await UiTestHost.WaitForAsync(() => readAll.Bounds.Width > 0 && PropertyRow("Voltage") is not null);
        Click(window, PropertyRow("Voltage")!);
        Assert.Equal("$.Voltage", runspace.SelectedPropertyPath);
        Assert.True(readAll.Focus());
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        try
        {
            await projection.Acquired.Task.WaitAsync(TimeSpan.FromSeconds(4), token);
            Assert.False(projection.WasOnDispatcher);
            if (selection == "row")
            {
                Click(window, PropertyRow("Temperature")!);
            }
            else
            {
                filter.Text = selection == "tree" ? "edge-north" : "no matching property";
                if (selection == "tree")
                {
                    Assert.True(filter.Focus());
                    await UiTestHost.WaitForAsync(() => SelectedRow() is not null);
                    window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                    window.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                }
            }
            await UiTestHost.WaitForAsync(() => runspace.SelectedPropertyPath == expectedPath);
            Assert.True(command.Focus());
            Assert.False(projection.CapturedToken.IsCancellationRequested);
        }
        finally
        {
            projection.Release();
        }

        await UiTestHost.WaitForAsync(() => runspace.CurrentInspectorSnapshot is { } snapshot &&
            !ReferenceEquals(snapshot, before) && runspace.InspectionRequest is null);
        Assert.Equal(expectedPath, runspace.SelectedPropertyPath);
        Assert.Equal(expectedValue, runspace.SelectedPropertyValue);
        Assert.True(command.IsFocused);
        if (expectedPath is not null)
        {
            await UiTestHost.WaitForAsync(() => SelectedRow() is { Bounds.Height: > 0 });
            Assert.True(SelectedRow()!.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.C, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.C, null);
            Assert.Equal(expectedValue, await window.Clipboard!.TryGetTextAsync());
        }
        else
        {
            Assert.False(copy.IsEffectivelyEnabled);
        }
        Assert.Contains(runspace.CurrentInspectorSnapshot!.SummaryEntries,
            entry => entry.Name == "Temperature" && entry.Value == "21 C");
        if (selection == "row")
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-bulk-keeps-selection-220.png", shell.ContentRoot)));
        }

        ListBoxItem? PropertyRow(string name) => list.GetVisualDescendants().OfType<ListBoxItem>()
            .SingleOrDefault(item => item.DataContext is PropertyEntryViewModel entry && entry.Name == name && item.Bounds.Height > 0);

        Control? SelectedRow() => selection == "row" ? PropertyRow("Temperature")
            : list.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(item => item.IsEffectivelyVisible &&
                item.DataContext is InspectorInlineRowViewModel row && row.Node.CapturedPath == expectedPath);
    }

    [AvaloniaFact]
    public async Task ModifierClickDeselectsTheSheetAcrossABulkReadAndRunspaceSwitch()
    {
        using var projection = new GatedInspectionRead(gateBulk: true);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IObjectInspectionService>(projection));
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.SetInspectorPaneWidth(220);
        var vm = shell.ViewModel;
        var first = await SeedAsync(vm);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = vm.SelectedRunspace!;
        second.CommandText = "[pscustomobject]@{ Temperature = '18 C' }";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !second.IsBusy && second.SelectedPropertyValue == "18 C");
        vm.SelectedRunspace = first;

        var before = first.CurrentInspectorSnapshot;
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var readAll = inspector.FindControl<Button>("InspectorReadLiveButton")!;
        var path = inspector.FindControl<TextBlock>("InspectorSelectedPath")!;
        var copyName = inspector.FindControl<Button>("InspectorCopyNameButton")!;
        var copyPath = inspector.FindControl<Button>("InspectorCopyPathButton")!;
        var copyValue = inspector.FindControl<Button>("InspectorCopyValueButton")!;
        var clipboard = window.Clipboard!;
        Assert.Equal(new Size(700, 560), window.ClientSize);
        await UiTestHost.WaitForAsync(() => readAll.IsEffectivelyVisible && FindPropertyRow(list, Row(first, "Voltage")) is not null);
        var voltage = FindPropertyRow(list, Row(first, "Voltage"))!;
        Click(window, voltage);
        Assert.Equal("$.Voltage", first.SelectedPropertyPath);
        Assert.True(readAll.Focus());
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        try
        {
            await projection.Acquired.Task.WaitAsync(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
            Click(window, voltage, SelectionModifier(window));
            // The framework really removed the selection; do not simulate a model or binding clear.
            Assert.Null(list.SelectedItem);
            Assert.False(voltage.IsSelected);
            AssertCleared();
            Assert.False(projection.CapturedToken.IsCancellationRequested);
            vm.SelectedRunspace = second;
            await UiTestHost.WaitForAsync(() => path.Text == "$.Temperature" &&
                ReferenceEquals(list.SelectedItem, second.SelectedInspectorEntry) && copyValue.IsEffectivelyEnabled);
            Click(window, copyValue);
            Assert.Equal("18 C", await clipboard.TryGetTextAsync());
        }
        finally
        {
            projection.Release();
        }

        await UiTestHost.WaitForAsync(() => first.InspectionRequest is null && !ReferenceEquals(first.CurrentInspectorSnapshot, before));
        Assert.Equal("42.5 V", Row(first, "Voltage").DisplayValue);
        Assert.Equal("18 C", second.SelectedPropertyValue);
        Assert.Same(second, vm.SelectedRunspace);
        Assert.Same(second.SelectedInspectorEntry, list.SelectedItem);
        vm.SelectedRunspace = first;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(list.ItemsSource, first.InspectorEntries));
        AssertCleared();

        await clipboard.SetTextAsync("unchanged");
        await UiTestHost.WaitForAsync(() => FindPropertyRow(list, Row(first, "Voltage")) is not null);
        Assert.True(FindPropertyRow(list, Row(first, "Voltage"))!.Focus(NavigationMethod.Tab));
        AssertCleared();
        window.KeyPress(Key.C, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.C, null);
        Assert.Equal("unchanged", await clipboard.TryGetTextAsync());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-explicit-deselection-700.png", shell.ContentRoot)));

        void AssertCleared()
        {
            Assert.Null(first.SelectedInspectorEntry);
            Assert.Null(first.SelectedPropertyNode);
            Assert.Null(first.SelectedPropertyPath);
            Assert.Null(list.SelectedItem);
            Assert.Equal("No path", path.Text);
            Assert.False(copyName.IsEffectivelyEnabled);
            Assert.False(copyPath.IsEffectivelyEnabled);
            Assert.False(copyValue.IsEffectivelyEnabled);
        }
    }

    [AvaloniaFact]
    public async Task ModifierClickDeselectsTheSheetWithoutClearingAnIndependentTreeSelection()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.SetInspectorPaneWidth(220);
        var runspace = await SeedAsync(shell.ViewModel);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var tree = inspector.FindControl<TreeView>("InspectorDetailsTree")!;
        var voltage = Row(runspace, "Voltage");
        await UiTestHost.WaitForAsync(() => FindPropertyRow(list, voltage) is not null);
        var row = FindPropertyRow(list, voltage)!;
        Click(window, row);
        Click(window, inspector.FindControl<ToggleButton>("InspectorDetailsToggle")!);
        var root = Assert.Single(runspace.PropertyTree);
        var network = Assert.Single(root.Children, node => node.CapturedPath == "$.Network");
        var address = Assert.Single(network.Children);
        root.IsExpanded = network.IsExpanded = true;
        Grid? header = null;
        await UiTestHost.WaitForAsync(() => (header = tree.GetVisualDescendants().OfType<Grid>().FirstOrDefault(grid =>
            grid is { Name: "PART_Header", TemplatedParent: TreeViewItem item } &&
            ReferenceEquals(item.DataContext, address) && grid.IsEffectivelyVisible && grid.Bounds.Height > 0)) is not null);
        header!.BringIntoView();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        Click(window, header!);
        Assert.Equal("$.Network.Address", runspace.SelectedPropertyPath);
        Assert.Same(voltage, list.SelectedItem);

        Click(window, row, SelectionModifier(window));
        Assert.Null(list.SelectedItem);
        Assert.Null(runspace.SelectedInspectorEntry);
        Assert.Same(address, runspace.SelectedPropertyNode);
        Assert.Equal("$.Network.Address", runspace.SelectedPropertyPath);
        Click(window, inspector.FindControl<Button>("InspectorCopyValueButton")!);
        Assert.Equal("edge-north", await window.Clipboard!.TryGetTextAsync());
    }

    [AvaloniaFact]
    public async Task SamePathTreeSelectionSurvivesSheetToggleRefreshAndRunspaceSwitch()
    {
        using var projection = new GatedInspectionRead(gateBulk: true);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IObjectInspectionService>(projection));
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.SetInspectorPaneWidth(220);
        var vm = shell.ViewModel;
        var first = await SeedAsync(vm);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = vm.SelectedRunspace!;
        second.CommandText = "[pscustomobject]@{ Temperature = '18 C' }";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !second.IsBusy && second.SelectedPropertyValue == "18 C");
        vm.SelectedRunspace = first;

        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var tree = inspector.FindControl<TreeView>("InspectorDetailsTree")!;
        var readAll = inspector.FindControl<Button>("InspectorReadLiveButton")!;
        var readSelected = inspector.FindControl<Button>("InspectorReadSelectedButton")!;
        var copy = inspector.FindControl<Button>("InspectorCopyValueButton")!;
        Assert.Equal(new Size(700, 560), window.ClientSize);
        await UiTestHost.WaitForAsync(() => FindPropertyRow(list, Row(first, "Voltage")) is not null);
        Click(window, FindPropertyRow(list, Row(first, "Voltage"))!);
        Assert.True(readSelected.IsEffectivelyVisible);
        Click(window, inspector.FindControl<ToggleButton>("InspectorDetailsToggle")!);
        await ClickTreeRowAsync("$.Name");
        var treeVoltage = await ClickTreeRowAsync("$.Voltage");
        Assert.Same(treeVoltage, tree.SelectedItem);
        Assert.Same(Row(first, "Voltage"), list.SelectedItem);

        Click(window, FindPropertyRow(list, Row(first, "Voltage"))!, SelectionModifier(window));
        Assert.Null(list.SelectedItem);
        Assert.Null(first.SelectedInspectorEntry);
        Assert.Same(treeVoltage, first.SelectedPropertyNode);
        Assert.Equal("$.Voltage", first.SelectedPropertyPath);
        Assert.False(readSelected.IsEffectivelyVisible);

        Click(window, FindPropertyRow(list, Row(first, "Voltage"))!);
        Assert.True(readSelected.IsEffectivelyVisible);
        Assert.True(readAll.Focus());
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        var before = first.CurrentInspectorSnapshot;
        try
        {
            await projection.Acquired.Task.WaitAsync(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
            // Clicking an already highlighted mirror is also an explicit tree choice.
            await ClickTreeRowAsync("$.Voltage");
            Assert.Null(first.ActiveInspectorEntry);
            first.InspectorSearchText = "Voltage";
            Assert.Null(first.ActiveInspectorEntry);
            Assert.Equal("$.Voltage", first.SelectedPropertyPath);
            Assert.Same(Row(first, "Voltage"), first.SelectedInspectorEntry);
            Assert.False(projection.CapturedToken.IsCancellationRequested);
        }
        finally
        {
            projection.Release();
        }

        await UiTestHost.WaitForAsync(() => first.InspectionRequest is null && !ReferenceEquals(first.CurrentInspectorSnapshot, before));
        Assert.Null(first.ActiveInspectorEntry);
        Assert.Equal("42.5 V", first.SelectedPropertyValue);
        Assert.Same(Row(first, "Voltage"), first.SelectedInspectorEntry);
        await UiTestHost.WaitForAsync(() => FindPropertyRow(list, Row(first, "Voltage")) is not null &&
            tree.GetVisualDescendants().OfType<TreeViewItem>().Any(row => ReferenceEquals(row.DataContext, first.SelectedPropertyNode)));
        Assert.True(FindPropertyRow(list, Row(first, "Voltage"))!.Focus(NavigationMethod.Tab));
        Assert.Same(Row(first, "Voltage"), first.ActiveInspectorEntry);
        var treeRow = Assert.Single(tree.GetVisualDescendants().OfType<TreeViewItem>(), row =>
            ReferenceEquals(row.DataContext, first.SelectedPropertyNode));
        Assert.True(treeRow.Focus(NavigationMethod.Tab));
        Assert.Same(Row(first, "Voltage"), first.ActiveInspectorEntry);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Null(first.ActiveInspectorEntry);
        vm.SelectedRunspace = second;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(list.ItemsSource, second.InspectorEntries));
        Assert.Same(Row(second, "Temperature"), second.ActiveInspectorEntry);
        vm.SelectedRunspace = first;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(tree.SelectedItem, first.SelectedPropertyNode) &&
            FindPropertyRow(list, Row(first, "Voltage")) is not null);
        Click(window, FindPropertyRow(list, Row(first, "Voltage"))!, SelectionModifier(window));
        Assert.Null(list.SelectedItem);
        Assert.Equal("$.Voltage", first.SelectedPropertyPath);
        Assert.Same(first.SelectedPropertyNode, tree.SelectedItem);

        // Fit both the parent and the selected child in the min-size evidence capture.
        var grip = inspector.FindControl<Border>("InspectorDetailsGrip")!;
        var shelf = inspector.FindControl<Border>("InspectorDetailsPanel")!;
        Assert.True(grip.Focus(NavigationMethod.Tab));
        for (var step = 0; step < 6 && shelf.Bounds.Height < 100; step++)
        {
            var beforeResize = shelf.Bounds.Height;
            window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
            window.KeyRelease(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
            await UiTestHost.WaitForAsync(() => shelf.Bounds.Height > beforeResize);
        }
        Assert.True(shelf.Bounds.Height >= 100);
        var rootNode = Assert.Single(first.PropertyTree);
        var rootRow = Assert.Single(tree.GetVisualDescendants().OfType<TreeViewItem>(), row => ReferenceEquals(row.DataContext, rootNode));
        rootRow.SetCurrentValue(TreeViewItem.IsExpandedProperty, true);
        await UiTestHost.WaitForAsync(() => tree.GetVisualDescendants().OfType<TreeViewItem>().Any(row =>
            row.IsSelected && row.IsEffectivelyVisible && ReferenceEquals(row.DataContext, first.SelectedPropertyNode)));
        Click(window, copy);
        Assert.Equal("42.5 V", await window.Clipboard!.TryGetTextAsync());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-selection-origin-700.png", shell.ContentRoot)));

        var sheetRow = Row(first, "Voltage");
        Click(window, FindPropertyRow(list, sheetRow)!);
        Assert.Same(sheetRow, first.ActiveInspectorEntry);
        var (mirror, mirrorHeader) = await FindTreeHeaderAsync("$.Voltage");
        Assert.Same(mirror, tree.SelectedItem);
        Click(window, mirrorHeader, SelectionModifier(window));
        Assert.Null(tree.SelectedItem);
        Assert.Null(first.SelectedPropertyNode);
        Assert.Same(sheetRow, first.ActiveInspectorEntry);
        Assert.Equal("$.Voltage", first.SelectedPropertyPath);
        Assert.True(copy.IsEnabled);

        await ClickTreeRowAsync("$.Voltage");
        Assert.Null(first.ActiveInspectorEntry);
        var (_, chosenHeader) = await FindTreeHeaderAsync("$.Voltage");
        Click(window, chosenHeader, SelectionModifier(window));
        Assert.Null(tree.SelectedItem);
        Assert.Null(first.SelectedPropertyNode);
        Assert.Same(sheetRow, first.SelectedInspectorEntry);
        Assert.Null(first.ActiveInspectorEntry);
        Assert.Null(first.SelectedPropertyPath);
        Assert.False(copy.IsEnabled);
        Assert.Equal("42.5 V", await window.Clipboard!.TryGetTextAsync());

        async Task<PropertyNodeViewModel> ClickTreeRowAsync(string path)
        {
            var (node, header) = await FindTreeHeaderAsync(path);
            Click(window, header);
            Assert.Same(node, tree.SelectedItem);
            return node;
        }

        async Task<(PropertyNodeViewModel Node, Grid Header)> FindTreeHeaderAsync(string path)
        {
            var root = Assert.Single(first.PropertyTree);
            root.IsExpanded = true;
            var node = Assert.Single(root.Children, node => node.CapturedPath == path);
            Grid? header = null;
            await UiTestHost.WaitForAsync(() => (header = tree.GetVisualDescendants().OfType<Grid>().FirstOrDefault(grid =>
                grid is { Name: "PART_Header", TemplatedParent: TreeViewItem item } &&
                ReferenceEquals(item.DataContext, node) && grid.IsEffectivelyVisible && grid.Bounds.Height > 0)) is not null);
            header!.BringIntoView();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            return (node, header!);
        }
    }

    [AvaloniaFact]
    public async Task TouchSwipeDoesNotRetireReadSelectedButTapOnTheMirrorDoes()
    {
        using var projection = new GatedInspectionRead();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IObjectInspectionService>(projection));
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.SetInspectorPaneWidth(220);
        var vm = shell.ViewModel;
        var script = Seed.Replace("\n$bag\n", "\n1..12 | ForEach-Object { $bag | Add-Member NoteProperty \"Extra$_\" $_ }\n$bag\n", StringComparison.Ordinal);
        var runspace = await SeedAsync(vm, script);
        var entry = Row(runspace, "Voltage");
        runspace.SelectedInspectorEntry = entry;
        var node = runspace.SelectedPropertyNode;
        Assert.NotNull(node);
        Assert.Equal(new Size(700, 560), window.ClientSize);

        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var tree = inspector.FindControl<TreeView>("InspectorDetailsTree")!;
        inspector.FindControl<ToggleButton>("InspectorDetailsToggle")!.IsChecked = true;
        Assert.Single(runspace.PropertyTree).IsExpanded = true;
        Grid? header = null;
        await UiTestHost.WaitForAsync(() => tree.IsEffectivelyVisible &&
            (header = tree.GetVisualDescendants().OfType<Grid>().FirstOrDefault(grid =>
                grid is { Name: "PART_Header", TemplatedParent: TreeViewItem row } &&
                ReferenceEquals(row.DataContext, node) && grid.IsEffectivelyVisible && grid.Bounds.Height > 0)) is not null);
        var scroll = Assert.Single(tree.GetVisualDescendants().OfType<ScrollViewer>());
        var rowHeader = header!;
        var original = runspace.CurrentInspectorSnapshot;
        var pending = vm.ReadSelectedInspectorPropertyAsync();
        try
        {
            await projection.Acquired.Task.WaitAsync(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
            var start = await RevealHeaderAsync();
            var offset = scroll.Offset.Y;
            Assert.True(scroll.Extent.Height - scroll.Viewport.Height > offset + 20);
            using (var swipe = window.TouchBegin(start))
            {
                AssertReadStillActive();
                var end = start - new Vector(0, 38);
                window.TouchMove(swipe, end);
                await UiTestHost.WaitForAsync(() => scroll.Offset.Y > offset + 10);
                window.TouchEnd(swipe, end);
            }
            AssertReadStillActive();

            start = await RevealHeaderAsync();
            using (var outside = window.TouchBegin(start))
            {
                window.TouchEnd(outside, new Point(Bounds(window, tree).Left - 5, start.Y));
            }
            AssertReadStillActive();

            using (window.TouchBegin(start))
            {
                AssertReadStillActive();
            }
            AssertReadStillActive();

            using (var tap = window.TouchBegin(start))
            {
                AssertReadStillActive();
                window.TouchEnd(tap, start);
            }
            Assert.Null(runspace.ActiveInspectorEntry);
            Assert.Same(entry, runspace.SelectedInspectorEntry);
            Assert.Same(node, tree.SelectedItem);
            Assert.Equal("$.Voltage", runspace.SelectedPropertyPath);
            Assert.True(projection.CapturedToken.IsCancellationRequested);
        }
        finally
        {
            projection.Release();
        }

        Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Same(original, runspace.CurrentInspectorSnapshot);

        async Task<Point> RevealHeaderAsync()
        {
            rowHeader.BringIntoView();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            var point = Bounds(window, rowHeader).Center;
            Assert.True(Bounds(window, scroll).Contains(point));
            Assert.Same(node, tree.SelectedItem);
            return point;
        }

        void AssertReadStillActive()
        {
            Assert.Same(entry, runspace.ActiveInspectorEntry);
            Assert.False(projection.CapturedToken.IsCancellationRequested);
        }
    }

    [AvaloniaFact]
    public async Task NarrowFilterKeepsItsSelectedGetterOrClearsItWithoutChoosingAnother()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 900;
        window.Height = 700;
        window.SetInspectorPaneWidth(220);
        var runspace = await SeedAsync(shell.ViewModel);
        var snapshot = runspace.CurrentInspectorSnapshot;
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        var count = inspector.FindControl<TextBlock>("InspectorPropertyFilterCount")!;
        var clear = inspector.FindControl<Button>("InspectorClearPropertyFilter")!;
        var empty = inspector.FindControl<TextBlock>("InspectorNoMatchingProperties")!;
        var readOne = inspector.FindControl<Button>("InspectorReadSelectedButton")!;
        var voltage = Row(runspace, "Voltage");
        var temperature = Row(runspace, "Temperature");
        var capturedRows = runspace.InspectorEntries.ToArray();
        var capturedCount = capturedRows.Length;

        Click(window, list.GetVisualDescendants().OfType<ListBoxItem>().Single(row => ReferenceEquals(row.DataContext, voltage)));
        Assert.Same(voltage, list.SelectedItem);
        Assert.True(filter.Focus());
        window.KeyTextInput("VOLT");
        await UiTestHost.WaitForAsync(() => count.Text == $"1/{capturedCount}" && clear.IsEffectivelyVisible && clear.Bounds.Width > 0);
        Assert.Same(voltage, Assert.Single(runspace.InspectorEntries));
        Assert.Same(voltage, list.SelectedItem);
        Assert.Equal("$.Voltage", runspace.SelectedPropertyPath);
        Assert.True(readOne.IsEffectivelyVisible);
        var filterBounds = Bounds(inspector, filter);
        var viewport = UiTestHost.FindRequiredDescendant<ScrollViewer>(filter);
        Assert.True(filterBounds.Contains(Bounds(inspector, count)));
        Assert.True(Bounds(inspector, viewport).Right <= Bounds(inspector, count).Left);
        Assert.True(Bounds(inspector, count).Right < Bounds(inspector, clear).Left);
        Assert.True(filterBounds.Contains(Bounds(inspector, clear)));
        Assert.False(Assert.Single(count.TextLayout.TextLines).HasCollapsed);
        var cell = Assert.Single(list.GetVisualDescendants().OfType<TextBlock>(),
            control => control.Name == "InspectorValueDisplay" && control.IsEffectivelyVisible);
        Assert.Equal("Not read", cell.Text);
        Assert.Equal(voltage.DisplayValue, ToolTip.GetTip(cell));
        Assert.False(Assert.Single(cell.TextLayout.TextLines).HasCollapsed);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-property-filter-220.png", shell.ContentRoot)));

        filter.SelectAll();
        window.KeyTextInput("temperature");
        await UiTestHost.WaitForAsync(() => ReferenceEquals(temperature, runspace.InspectorEntries.SingleOrDefault()));
        Assert.Null(list.SelectedItem);
        Assert.Null(runspace.SelectedPropertyPath);
        Assert.False(readOne.IsEffectivelyVisible);
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        await UiTestHost.WaitForAsync(() => list.IsKeyboardFocusWithin && ReferenceEquals(list.SelectedItem, temperature));
        Assert.Equal("$.Temperature", runspace.SelectedPropertyPath);

        Assert.True(filter.Focus());
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => runspace.InspectorEntries.Count == capturedCount &&
            list.GetVisualDescendants().OfType<ListBoxItem>().Count(row => row.IsEffectivelyVisible && row.Bounds.Height > 0) == capturedCount);
        var renderedRows = list.GetVisualDescendants().OfType<ListBoxItem>()
            .Where(row => row.IsEffectivelyVisible && row.Bounds.Height > 0)
            .OrderBy(row => Bounds(list, row).Top).ToArray();
        Assert.Equal(capturedRows, renderedRows.Select(row => Assert.IsType<PropertyEntryViewModel>(row.DataContext)));
        Assert.Equal(capturedRows.Select(row => row.Name), renderedRows.Select(row =>
            Assert.Single(row.GetVisualDescendants().OfType<TextBlock>(), label => label.Name == "InspectorPropertyName").Text));
        Assert.Same(temperature, Assert.Single(renderedRows, row => row.IsSelected).DataContext);
        Assert.Equal("$.Temperature", runspace.SelectedPropertyPath);

        window.KeyTextInput("no matching property");
        await UiTestHost.WaitForAsync(() => empty.IsEffectivelyVisible && count.Text == $"0/{capturedCount}");
        Assert.False(Assert.Single(empty.TextLayout.TextLines).HasCollapsed);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => !empty.IsEffectivelyVisible && runspace.InspectorEntries.Count == capturedCount);
        Assert.True(filter.IsFocused);
        Assert.Null(list.SelectedItem);

        window.KeyTextInput("Name");
        await UiTestHost.WaitForAsync(() => clear.IsEffectivelyVisible && clear.Bounds.Width > 0);
        Click(window, clear);
        await UiTestHost.WaitForAsync(() => runspace.InspectorEntries.Count == capturedCount && !clear.IsEffectivelyVisible);
        Assert.True(filter.IsFocused);
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        Assert.True(voltage.CanReadLive && temperature.CanReadLive);
    }

    [AvaloniaFact]
    public async Task SortingAndFilteringTheSelectedRowDoesNotCancelItsInFlightRead()
    {
        using var projection = new GatedInspectionRead();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IObjectInspectionService>(projection));
        var runspace = await SeedAsync(shell.ViewModel);
        var voltage = Row(runspace, "Voltage");
        runspace.SelectedInspectorEntry = voltage;

        var pending = shell.ViewModel.ReadSelectedInspectorPropertyAsync();
        try
        {
            await projection.Acquired.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            runspace.CycleInspectorNameOrder();
            Assert.Same(voltage, runspace.SelectedInspectorEntry);
            Assert.False(projection.CapturedToken.IsCancellationRequested);
            runspace.InspectorSearchText = "Voltage";
            Assert.Same(voltage, runspace.SelectedInspectorEntry);
            Assert.False(projection.CapturedToken.IsCancellationRequested);
        }
        finally
        {
            projection.Release();
        }
        Assert.True(await pending);
        Assert.Equal("42.5 V", Assert.Single(runspace.InspectorEntries).DisplayValue);
        Assert.Equal("$.Voltage", runspace.SelectedPropertyPath);
    }

    [AvaloniaFact]
    public async Task ReadingAValueThatLeavesTheFilterDoesNotSelectTheNextGetter()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = await SeedAsync(shell.ViewModel);
        runspace.InspectorSearchText = "Not read";
        runspace.SelectedInspectorEntry = Row(runspace, "Voltage");

        Assert.True(await shell.ViewModel.ReadSelectedInspectorPropertyAsync());
        Assert.True(Assert.Single(runspace.InspectorEntries, entry => entry.Name == "Temperature").CanReadLive);
        Assert.DoesNotContain(runspace.InspectorEntries, entry => entry.Name == "Voltage");
        Assert.Null(runspace.SelectedInspectorEntry);
        Assert.Null(runspace.SelectedPropertyPath);
        Assert.False(await shell.ViewModel.ReadSelectedInspectorPropertyAsync());

        runspace.InspectorSearchText = string.Empty;
        Assert.Equal("42.5 V", Row(runspace, "Voltage").DisplayValue);
        Assert.True(Row(runspace, "Temperature").CanReadLive);
    }

    [AvaloniaFact]
    public async Task KeyboardReadSelectedFitsTheNarrowSheetAndLeavesBulkReadLiveAvailable()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 900;
        window.Height = 700;
        window.SetInspectorPaneWidth(220);
        var runspace = await SeedAsync(shell.ViewModel);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var readOne = inspector.FindControl<Button>("InspectorReadSelectedButton")!;
        var readAll = inspector.FindControl<Button>("InspectorReadLiveButton")!;
        var notice = inspector.FindControl<PathIcon>("InspectorDeferredNotice")!;
        Assert.False(readOne.IsEffectivelyVisible);
        var voltage = list.GetVisualDescendants().OfType<ListBoxItem>()
            .Single(row => row.DataContext is PropertyEntryViewModel { Name: "Voltage" });
        Click(window, voltage);
        await UiTestHost.WaitForAsync(() => readOne.IsEffectivelyVisible && readOne.Bounds.Width > 0);
        Assert.Equal(220, window.FindControl<Border>("InspectorPane")!.Bounds.Width);
        Assert.InRange(inspector.Bounds.Width, 218, 220);
        Assert.True(Bounds(inspector, readOne).Right <= Bounds(inspector, readAll).Left);
        Assert.True(Bounds(inspector, readAll).Right <= inspector.Bounds.Width);
        Assert.True(notice.IsEffectivelyVisible);
        Assert.True(Bounds(inspector, notice).Right <= Bounds(inspector, readOne).Left);
        Assert.Equal("Some reads can run code.", ToolTip.GetTip(notice));
        Assert.Equal(ToolTip.GetTip(notice), Avalonia.Automation.AutomationProperties.GetName(notice));
        Assert.False(inspector.FindControl<TextBlock>("InspectorLoadStatus")!.IsEffectivelyVisible);
        Assert.True(readOne.Focus(NavigationMethod.Tab));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-read-selected-220.png", shell.ContentRoot)));
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);

        await UiTestHost.WaitForAsync(() => runspace.SelectedInspectorEntry is { Name: "Voltage", DisplayValue: "42.5 V" } &&
            !readOne.IsEffectivelyVisible && readAll.IsEffectivelyVisible);
        Assert.True(Row(runspace, "Temperature").CanReadLive);
        Assert.Equal("$.Voltage", runspace.SelectedPropertyPath);
        Assert.Equal("42.5 V", runspace.SelectedPropertyValue);
        Assert.Contains("Voltage=42.5 V", runspace.InspectorRawText, StringComparison.Ordinal);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-read-selected-captured-220.png", shell.ContentRoot)));

        Click(window, readAll);
        await UiTestHost.WaitForAsync(() => Row(runspace, "Temperature").DisplayValue == "21 C" && !readAll.IsEffectivelyVisible);
        Assert.Equal("42.5 V", Row(runspace, "Voltage").DisplayValue);
    }

    [AvaloniaTheory]
    [InlineData("row")]
    [InlineData("runspace")]
    [InlineData("target")]
    [InlineData("tree")]
    [InlineData("same-path-tree")]
    public async Task LateSingleReadNeverAppliesAfterItsSelectionWasRetired(string change)
    {
        var ct = TestContext.Current.CancellationToken;
        using var projection = new GatedInspectionRead();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IObjectInspectionService>(projection));
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var secondRunspace = Assert.Single(vm.Runspaces, item => !ReferenceEquals(item, runspace));
        vm.SelectedRunspace = runspace;
        await SeedAsync(vm);
        var target = runspace.SelectedInspectorTarget!;
        var pendingRow = Row(runspace, "Voltage");
        runspace.SelectedInspectorEntry = pendingRow;
        var original = runspace.CurrentInspectorSnapshot;
        var pending = vm.ReadSelectedInspectorPropertyAsync();

        try
        {
            await projection.Acquired.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.False(projection.WasOnDispatcher);
            switch (change)
            {
                case "row":
                    runspace.SelectedInspectorEntry = Row(runspace, "Temperature");
                    runspace.SelectedInspectorEntry = pendingRow;
                    break;
                case "runspace":
                    vm.SelectedRunspace = secondRunspace;
                    vm.SelectedRunspace = runspace;
                    break;
                case "tree":
                    var network = Assert.Single(Assert.Single(runspace.PropertyTree).Children, item => item.Name == "Network");
                    runspace.SelectedPropertyNode = Assert.Single(network.Children, item => item.Name == "Address");
                    Assert.Null(runspace.ActiveInspectorEntry);
                    Assert.Same(pendingRow, runspace.SelectedInspectorEntry);
                    Assert.False(await vm.ReadSelectedInspectorPropertyAsync());
                    break;
                case "same-path-tree":
                    var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(shell.Window);
                    var tree = inspector.FindControl<TreeView>("InspectorDetailsTree")!;
                    var mirrored = runspace.SelectedPropertyNode;
                    Assert.NotNull(mirrored);
                    inspector.FindControl<ToggleButton>("InspectorDetailsToggle")!.IsChecked = true;
                    Assert.Single(runspace.PropertyTree).IsExpanded = true;
                    TreeViewItem? treeRow = null;
                    await UiTestHost.WaitForAsync(() => tree.IsEffectivelyVisible &&
                        (treeRow = tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(item =>
                            ReferenceEquals(item.DataContext, mirrored) && item.IsEffectivelyVisible)) is not null);
                    Assert.Same(pendingRow, runspace.ActiveInspectorEntry);
                    Assert.True(treeRow!.Focus(NavigationMethod.Tab));
                    shell.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    shell.Window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    Assert.Same(mirrored, runspace.SelectedPropertyNode);
                    Assert.Same(pendingRow, runspace.SelectedInspectorEntry);
                    Assert.Equal("$.Voltage", runspace.SelectedPropertyPath);
                    Assert.Null(runspace.ActiveInspectorEntry);
                    Assert.False(await vm.ReadSelectedInspectorPropertyAsync());
                    break;
                default:
                    runspace.SelectedInspectorTarget = runspace.InspectorTargets.Single(item => !ReferenceEquals(item, target));
                    break;
            }

            Assert.True(projection.CapturedToken.IsCancellationRequested);
            projection.Release();
            Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(5), ct));
            if (change == "target")
            {
                await UiTestHost.WaitForAsync(() => runspace.CurrentInspectorSnapshot is { IsPreview: false } &&
                    runspace.InspectorEntries.SingleOrDefault()?.DisplayValue == "South Sensor");
                Assert.DoesNotContain("42.5 V", runspace.InspectorRawText, StringComparison.Ordinal);
            }
            else if (change == "runspace")
            {
                runspace.SelectedInspectorTarget = target;
                await UiTestHost.WaitForAsync(() => runspace.InspectorEntries.Any(row => row.Name == "Voltage" && row.CanReadLive));
                Assert.DoesNotContain("42.5 V", runspace.InspectorRawText, StringComparison.Ordinal);
            }
            else
            {
                Assert.Same(original, runspace.CurrentInspectorSnapshot);
                Assert.Same(pendingRow, Row(runspace, "Voltage"));
                Assert.True(pendingRow.CanReadLive);
                if (change == "tree")
                {
                    Assert.Equal("$.Network.Address", runspace.SelectedPropertyPath);
                    Assert.Equal("edge-north", runspace.SelectedPropertyValue);
                    Assert.False(UiTestHost.FindRequiredDescendant<Button>(shell.Window, "InspectorReadSelectedButton").IsVisible);
                }
            }
            Assert.Empty(secondRunspace.InspectorEntries);
        }
        finally
        {
            projection.Release();
        }
    }

    private static async Task<RunspaceTabViewModel> SeedAsync(MainWindowViewModel viewModel, string script = Seed)
    {
        var runspace = viewModel.SelectedRunspace!;
        runspace.CommandText = script;
        await viewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.InspectorTargets.Count == 2);
        runspace.SelectedInspectorTarget = runspace.InspectorTargets[0];
        await UiTestHost.WaitForAsync(() => runspace.CurrentInspectorSnapshot is { IsPreview: false } &&
            runspace.InspectorEntries.Any(row => row.Name == "Voltage" && row.CanReadLive));
        return runspace;
    }

    private static PropertyEntryViewModel Row(RunspaceTabViewModel runspace, string name) =>
        Assert.Single(runspace.InspectorEntries, row => row.Name == name);

    private static Rect Bounds(Control reference, Control control) => new(control.TranslatePoint(default, reference)!.Value, control.Bounds.Size);

    private static RawInputModifiers SelectionModifier(Window window) =>
        window.GetPlatformSettings()!.HotkeyConfiguration.CommandModifiers switch
        {
            KeyModifiers.Control => RawInputModifiers.Control,
            KeyModifiers.Meta => RawInputModifiers.Meta,
            var modifier => throw new InvalidOperationException($"Unexpected selection modifier: {modifier}")
        };

    private static ListBoxItem? FindPropertyRow(ListBox list, PropertyEntryViewModel entry) =>
        list.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(row =>
            ReferenceEquals(row.DataContext, entry) && row.IsEffectivelyVisible && row.Bounds.Height > 0);

    private static void Click(Window window, Control control, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var point = Bounds(window, control).Center;
        window.MouseDown(point, MouseButton.Left, modifiers);
        window.MouseUp(point, MouseButton.Left, modifiers);
    }

    private sealed class GatedInspectionRead(bool gateBulk = false) : IObjectInspectionService, IDisposable
    {
        private readonly ObjectInspectionService _inner = new();
        private readonly ManualResetEventSlim _release = new();
        public TaskCompletionSource Acquired { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken CapturedToken { get; private set; }
        public bool WasOnDispatcher { get; private set; }

        public ObjectInspectionSnapshot Inspect(object value, int maxDepth = 3, int maxChildren = 20,
            bool previewOnly = false, CancellationToken cancellationToken = default, bool evaluateDeferred = true)
        {
            var result = _inner.Inspect(value, maxDepth, maxChildren, previewOnly, cancellationToken, evaluateDeferred);
            if (gateBulk && evaluateDeferred && !previewOnly)
            {
                Gate(cancellationToken);
            }
            return result;
        }

        public ObjectInspectionSnapshot? ReadDeferredProperty(object value, ObjectInspectionSnapshot snapshot,
            string propertyName, CancellationToken cancellationToken = default)
        {
            var result = _inner.ReadDeferredProperty(value, snapshot, propertyName, cancellationToken);
            if (!gateBulk)
            {
                Gate(cancellationToken);
            }
            return result;
        }

        private void Gate(CancellationToken cancellationToken)
        {
            CapturedToken = cancellationToken;
            WasOnDispatcher = Dispatcher.UIThread.CheckAccess();
            Acquired.TrySetResult();
            if (!_release.Wait(TimeSpan.FromSeconds(5)))
            {
                throw new TimeoutException("Test did not release the read.");
            }
        }

        public void Release() => _release.Set();

        public void Dispose() => _release.Dispose();
    }
}
