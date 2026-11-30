using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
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
}
