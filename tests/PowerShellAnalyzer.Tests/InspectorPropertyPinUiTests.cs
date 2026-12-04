using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorPropertyPinUiTests
{
    private const string ReadingName = "Reading";

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PinnedPropertiesStayAtTopWithoutEvaluatingOrRetargetingTheInspector(bool docked)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = docked ? 1050 : window.MinWidth;
        window.Height = 680;
        window.SetInspectorPaneWidth(220);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var inspector = window.FindControl<InspectorToolView>("InspectorPropertiesView")!;
        await RunAsync(shell, runspace, """
            $global:pinGetterCalls = 0
            Update-TypeData -TypeName PSA.PinDemo -DefaultDisplayPropertySet Name,Area,State,Reading
            $station = [pscustomobject]@{ PSTypeName = 'PSA.PinDemo'; Name = 'North Quay'; Area = 'West'; State = 'Ready'; Reading = 23 }
            $station | Add-Member ScriptProperty Probe { $global:pinGetterCalls++; 99 }
            $station
            """, "North Quay");
        if (docked)
        {
            runspace.PreferredOutputPropertiesWidth = 220;
            runspace.IsPropertiesDockedInOutput = true;
            var outputDock = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!
                .FindControl<Border>("OutputPropertiesPane")!;
            await UiTestHost.WaitForAsync(() => outputDock.IsEffectivelyVisible && outputDock.IsVisualAncestorOf(inspector));
        }

        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var capture = runspace.CurrentInspectorSnapshot;
        var target = runspace.SelectedInspectorTarget;
        var session = Assert.IsType<PowerShellSession>(runspace.Session);
        Assert.Equal(0, session.NativeRunspace.SessionStateProxy.GetVariable("pinGetterCalls"));
        var name = Entry(runspace, "Name");
        Click(await FindRowAsync(list, name));
        var reading = Entry(runspace, ReadingName);
        var pinReading = await OpenRowActionAsync(window, list, reading, "Pin Property", fromPointer: true);
        var selectedAtMenu = runspace.SelectedInspectorEntry;
        Click(pinReading);
        await UiTestHost.WaitForAsync(() => reading.IsPinned && ReferenceEquals(runspace.InspectorEntries[0], reading));
        Assert.Same(selectedAtMenu, runspace.SelectedInspectorEntry);
        Assert.Same(target, runspace.SelectedInspectorTarget);
        Assert.Same(capture, runspace.CurrentInspectorSnapshot);
        var deferred = Entry(runspace, "Probe");
        Assert.True(deferred.CanReadLive);
        var deferredRow = await FindRowAsync(list, deferred);
        Click(deferredRow);
        Click(await OpenRowActionAsync(window, list, deferred, "Pin Property", fromPointer: false));
        await UiTestHost.WaitForAsync(() => deferred.IsPinned && list.ContainerFromItem(deferred)?.IsKeyboardFocusWithin == true);
        Assert.Same(deferred, runspace.SelectedInspectorEntry);
        Assert.Equal("Not read", deferred.SheetValue);
        Assert.Equal(0, session.NativeRunspace.SessionStateProxy.GetVariable("pinGetterCalls"));
        Assert.Equal(new[] { ReadingName, "Probe" }, runspace.InspectorEntries.Take(2).Select(entry => entry.Name));

        runspace.IsInspectorCategorized = true;
        vm.SetInspectorCategoriesExpanded(runspace, false);
        Assert.Equal(new[] { ReadingName, "Probe" }, runspace.InspectorEntries.Select(entry => entry.Name));
        Assert.All(runspace.InspectorSheetItems.OfType<InspectorCategoryHeader>(), header => Assert.False(header.IsExpanded));
        var row = await FindRowAsync(list, reading);
        var pin = UiTestHost.FindRequiredDescendant<PathIcon>(row, "InspectorPinnedPropertyMarker");
        var label = UiTestHost.FindRequiredDescendant<TextBlock>(row, "InspectorPropertyName");
        Assert.True(pin.IsEffectivelyVisible);
        Assert.True(pin.TranslatePoint(default, row) is { } marker && label.TranslatePoint(default, row) is { } text &&
            text.X + label.Bounds.Width <= marker.X && marker.X + pin.Bounds.Width <= row.Bounds.Width);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window,
            docked ? "inspector-property-pins-output.png" : "inspector-property-pins-sidebar-220.png", shell.ContentRoot)));

        runspace.InspectorSearchText = "State";
        Assert.Equal("State", Assert.Single(runspace.InspectorEntries).Name);
        runspace.InspectorSearchText = string.Empty;
        Assert.Equal(new[] { ReadingName, "Probe" }, runspace.InspectorEntries.Select(entry => entry.Name));
        await RunAsync(shell, runspace, "[pscustomobject]@{ PSTypeName = 'PSA.PinDemo'; Name = 'South Quay'; Area = 'East'; Reading = 72 }", "South Quay");
        var next = Assert.Single(runspace.InspectorEntries);
        Assert.Equal((ReadingName, "72", true), (next.Name, next.DisplayValue, next.IsPinned));
        Click(await OpenRowActionAsync(window, list, next, "Unpin Property", fromPointer: true));
        await UiTestHost.WaitForAsync(() => !next.IsPinned && runspace.InspectorEntries.Count == 0);
        Assert.True(runspace.HasInspectorPropertyPins); // Probe belongs to this type but is absent in this capture.
    }

    [AvaloniaFact]
    public async Task PinsStayWithTheCapturedTypeAndRunspaceAndStaleActionsCannotClearThem()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        var original = Assert.Single(vm.Runspaces);
        var inspector = window.FindControl<InspectorToolView>("InspectorPropertiesView")!;
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var layout = inspector.FindControl<Button>("InspectorPropertyLayoutButton")!;
        await RunAsync(shell, original, "[pscustomobject]@{ Area = 'West'; Name = 'North' }", "North");
        Click(await OpenRowActionAsync(window, list, Entry(original, "Name"), "Pin Property", fromPointer: true));
        await UiTestHost.WaitForAsync(() => Entry(original, "Name").IsPinned);
        var type = original.CurrentInspectorSnapshot!.TypeName;
        await RunAsync(shell, original, "[System.IO.FileInfo]::new('Station-report.txt')", "Station-report.txt");
        Assert.NotEqual(type, original.CurrentInspectorSnapshot!.TypeName);
        Assert.False(Entry(original, "Name").IsPinned);
        Assert.True(original.HasInspectorPropertyPins);

        await RunAsync(shell, original, "[pscustomobject]@{ Area = 'South'; Name = 'Next' }", "Next");
        var old = await OpenRowActionAsync(window, list, Entry(original, "Name"), "Unpin Property", fromPointer: true);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var other = vm.SelectedRunspace!;
        await RunAsync(shell, other, "[pscustomobject]@{ Area = 'East'; Name = 'Peer' }", "Peer");
        old.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.True(Entry(original, "Name").IsPinned);
        Assert.False(Entry(other, "Name").IsPinned);
        Click(await OpenRowActionAsync(window, list, Entry(other, "Name"), "Pin Property", fromPointer: true));
        await UiTestHost.WaitForAsync(() => Entry(other, "Name").IsPinned);

        var clear = await OpenClearAsync();
        vm.SelectedRunspace = original;
        clear.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.True(original.HasInspectorPropertyPins);
        Assert.True(other.HasInspectorPropertyPins);
        layout.Flyout!.Hide();
        Click(await OpenClearAsync());
        await UiTestHost.WaitForAsync(() => !original.HasInspectorPropertyPins);
        Assert.False(Entry(original, "Name").IsPinned);
        Assert.True(Entry(other, "Name").IsPinned);

        async Task<MenuItem> OpenClearAsync()
        {
            Click(layout);
            var menu = Assert.IsType<MenuFlyout>(layout.Flyout);
            var item = Assert.Single(menu.Items.OfType<MenuItem>(), option => Equals(option.Header, "Clear All Property Pins"));
            await UiTestHost.WaitForAsync(() => menu.IsOpen && item.IsEffectivelyEnabled && item.Bounds.Width > 0);
            return item;
        }
    }

    private static PropertyEntryViewModel Entry(RunspaceTabViewModel runspace, string name) =>
        Assert.Single(runspace.CapturedInspectorEntries, entry => entry.Name == name);

    private static async Task RunAsync(UiShellHandle shell, RunspaceTabViewModel runspace, string command, string label)
    {
        runspace.CommandText = command;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.InspectionRequest is null &&
            runspace.CurrentInspectorSnapshot is { IsPreview: false } snapshot &&
            snapshot.SummaryEntries.Any(entry => entry.Name == "Name" && Equals(entry.RawValue, label)));
    }

    private static async Task<ListBoxItem> FindRowAsync(ListBox list, PropertyEntryViewModel entry)
    {
        list.ScrollIntoView(entry);
        ListBoxItem? row = null;
        await UiTestHost.WaitForAsync(() => (row = list.ContainerFromItem(entry) as ListBoxItem) is { IsEffectivelyVisible: true, Bounds.Height: > 0 });
        return row!;
    }

    private static async Task<MenuItem> OpenRowActionAsync(Window window, ListBox list, PropertyEntryViewModel entry, string label, bool fromPointer)
    {
        var row = await FindRowAsync(list, entry);
        if (fromPointer)
        {
            Click(row, MouseButton.Right);
        }
        else
        {
            Assert.True(row.Focus());
            window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            window.KeyRelease(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        }
        MenuItem? option = null;
        await UiTestHost.WaitForAsync(() => row.ContextMenu is { IsOpen: true } menu &&
            (option = menu.Items.OfType<MenuItem>().SingleOrDefault(item => Equals(item.Header, label))) is { Bounds.Width: > 0 });
        return option!;
    }

    private static void Click(Control control, MouseButton button = MouseButton.Left)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseDown(point, button);
        top.MouseUp(point, button);
    }
}
