using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorInlineBranchesUiTests
{
    [AvaloniaFact]
    public async Task FilterShowsCapturedNestedMatchesInPlaceWithoutChangingDisclosureOrReadingGetters()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1060;
        window.Height = 710;
        window.SetInspectorPaneWidth(245);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var details = inspector.FindControl<ToggleButton>("InspectorDetailsToggle")!;
        var count = inspector.FindControl<TextBlock>("InspectorPropertyFilterCount")!;
        const string primary = "$.Network.Gateway.Address";
        const string backup = "$.Network.Backup.Address";
        runspace.CommandText = """
            $global:psaNetworkGetterReads = 0
            $gateway = [pscustomobject]@{ Address = 'edge-north'; Port = 443 }
            $gateway | Add-Member ScriptProperty ProbeHealth { $global:psaNetworkGetterReads++; 'edge-north' }
            [pscustomobject]@{
                Caption = 'Relay 08'
                Network = [pscustomobject]@{ Gateway = $gateway; Backup = [pscustomobject]@{ Address = 'edge-south' } }
                Storage = [pscustomobject]@{ Tier = 'Archive' }
            }
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && Row("$.Storage") is not null);
        var snapshot = runspace.CurrentInspectorSnapshot;
        Click(UiTestHost.FindRequiredDescendant<Button>(Row("$.Storage")!, "InspectorRootDisclosure"));
        await UiTestHost.WaitForAsync(() => Row("$.Storage.Tier") is not null);
        Assert.Null(Row(primary));
        Assert.False(details.IsChecked);

        Assert.True(filter.Focus());
        window.KeyTextInput("edge-");
        await UiTestHost.WaitForAsync(() => Row(primary) is not null && Row(backup) is not null && count.Text == "2 matches");
        Assert.Null(Row("$.Storage.Tier"));
        Assert.Null(Row("$.Network.Gateway.Port"));
        Assert.Null(Row("$.Network.Gateway.ProbeHealth"));
        Assert.Null(runspace.SelectedPropertyPath);
        Assert.False(details.IsChecked);
        Press(Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => Row(primary)?.IsFocused == true && runspace.SelectedPropertyPath == primary);
        Press(Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal("edge-north", await window.Clipboard!.TryGetTextAsync());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-filter-nested-paths.png", shell.ContentRoot)));

        Press(Key.Left, PhysicalKey.ArrowLeft);
        await UiTestHost.WaitForAsync(() => Row("$.Network.Gateway")?.IsFocused == true);
        Press(Key.Left, PhysicalKey.ArrowLeft);
        await UiTestHost.WaitForAsync(() => Row("$.Network")?.IsFocused == true);
        Assert.NotNull(Row(primary));
        Assert.True(filter.Focus());
        Press(Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => Row("$.Storage.Tier") is not null && Row(primary) is null);
        Assert.True(filter.IsFocused);
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);

        runspace.CommandText = "$global:psaNetworkGetterReads";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.HierarchicalResultRoots.Count == 1);
        Assert.Equal("0", runspace.HierarchicalResultRoots[0].RawValue?.ToString());

        ListBoxItem? Row(string path) => list.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(item =>
            item is { IsEffectivelyVisible: true, Bounds.Height: > 0 } && (item.DataContext switch
            {
                PropertyEntryViewModel root => root.CapturedPath,
                InspectorInlineRowViewModel child => child.Node.CapturedPath,
                _ => null
            }) == path);

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }

        void Click(Control control)
        {
            var point = new Rect(control.TranslatePoint(default, window)!.Value, control.Bounds.Size).Center;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }
    }

    [AvaloniaFact]
    public async Task CompactSheetExpandsCapturedBranchesAndCopiesExactNestedValues()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1000;
        window.Height = 780;
        window.SetInspectorPaneWidth(220);
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var details = inspector.FindControl<TreeView>("InspectorDetailsTree")!;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.CommandText = """
            $global:InlineInspectorReads = 0
            $settings = [pscustomobject]@{
                Name = 'Harbor East'
                Limits = [ordered]@{ 'max watts' = 42; 'min watts' = 8 }
                Zones = @('Pier 1', 'Pier 2', 'Pier 3')
            }
            $settings | Add-Member ScriptProperty LiveReading { $global:InlineInspectorReads++; 99 }
            [pscustomobject]@{ Name = 'Harbor rack'; Settings = $settings; Status = 'Online' }
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && Row("$.Settings") is { DataContext: PropertyEntryViewModel { CanExpandInline: true } });
        var snapshot = runspace.CurrentInspectorSnapshot;
        var detailsVisible = details.IsEffectivelyVisible;

        Click(UiTestHost.FindRequiredDescendant<Button>(Row("$.Settings")!, "InspectorRootDisclosure"));
        await UiTestHost.WaitForAsync(() => Row("$.Settings")?.IsFocused == true && Row("$.Settings.Limits") is not null);
        Press(Key.Right, PhysicalKey.ArrowRight);
        await UiTestHost.WaitForAsync(() => Row("$.Settings.Name")?.IsFocused == true);
        Assert.Equal("Harbor East", runspace.SelectedPropertyValue);
        Assert.Null(runspace.ActiveInspectorEntry);
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);

        Click(Row("$.Settings.Limits")!);
        Press(Key.Right, PhysicalKey.ArrowRight);
        const string nestedPath = "$.Settings.Limits['max watts']";
        await UiTestHost.WaitForAsync(() => Row(nestedPath) is not null && Row("$.Settings.Limits")?.IsFocused == true);
        Press(Key.Right, PhysicalKey.ArrowRight);
        await UiTestHost.WaitForAsync(() => runspace.SelectedPropertyPath == nestedPath && Row(nestedPath)?.IsFocused == true);
        Assert.Equal("42", runspace.SelectedPropertyValue);
        Click(inspector.FindControl<Button>("InspectorCopyPathButton")!);
        Assert.Equal(nestedPath, await window.Clipboard!.TryGetTextAsync());
        Assert.Equal(detailsVisible, details.IsEffectivelyVisible);
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(list, "PART_ContentPresenter");
        Assert.True(Bounds(viewport).Contains(Bounds(Row(nestedPath)!)));
        Assert.True(Bounds(Row("$.Settings.Limits")!).Bottom <= Bounds(Row(nestedPath)!).Top);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-inline-branches-compact.png", shell.ContentRoot)));
        window.Width = 1240;
        window.SetInspectorPaneWidth(310);
        await UiTestHost.WaitForAsync(() => window.FindControl<Border>("InspectorPane")!.Bounds.Width == 310);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "inspector-inline-branches.png", shell.ContentRoot)));

        Click(Row(nestedPath)!);
        Press(Key.Left, PhysicalKey.ArrowLeft);
        await UiTestHost.WaitForAsync(() => Row("$.Settings.Limits")?.IsFocused == true);
        Press(Key.Left, PhysicalKey.ArrowLeft);
        await UiTestHost.WaitForAsync(() => runspace.FindInlineSheetRow(nestedPath) is null && Row("$.Settings.Limits")?.IsFocused == true);

        await shell.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
        Assert.NotSame(runspace, shell.ViewModel.SelectedRunspace);
        shell.ViewModel.SelectedRunspace = runspace;
        await UiTestHost.WaitForAsync(() => Row("$.Settings.Name") is not null);
        Assert.Null(Row(nestedPath));
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);

        runspace.CommandText = "$global:InlineInspectorReads";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.FindInlineSheetRow("$.Settings.Name") is null);
        Assert.Equal("0", Assert.Single(runspace.HierarchicalResultRoots).RawValue?.ToString());

        ListBoxItem? Row(string path) => list.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(item =>
            item is { IsEffectivelyVisible: true, Bounds.Height: > 0 } && (item.DataContext switch
            {
                PropertyEntryViewModel root => root.CapturedPath,
                InspectorInlineRowViewModel child => child.Node.CapturedPath,
                _ => null
            }) == path);

        Rect Bounds(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);

        void Click(Control control)
        {
            var point = Bounds(control).Center;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }

        void Press(Key key, PhysicalKey physical)
        {
            window.KeyPress(key, RawInputModifiers.None, physical, null);
            window.KeyRelease(key, RawInputModifiers.None, physical, null);
        }
    }

    [AvaloniaFact]
    public async Task InlineCollectionPagingAppendsInOrderWithoutOpeningDetails()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var inspector = UiTestHost.FindRequiredDescendant<InspectorToolView>(window);
        var list = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        var tree = inspector.FindControl<TreeView>("InspectorDetailsTree")!;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.CommandText = "[pscustomobject]@{ Name = 'Sensor samples'; Samples = [int[]](1..58) }";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.InspectorEntries.Any(row => row.Name == "Samples" && row.CanExpandInline));
        var samples = Assert.Single(runspace.InspectorEntries, row => row.Name == "Samples");
        await UiTestHost.WaitForAsync(() => list.ContainerFromItem(samples) is { Bounds.Height: > 0 });
        var row = Assert.IsType<ListBoxItem>(list.ContainerFromItem(samples));
        var detailsVisible = tree.IsEffectivelyVisible;
        Assert.True(row.Focus());
        Press(Key.Right, PhysicalKey.ArrowRight);

        var previous = LoadedCount();
        Assert.InRange(previous, 1, 57);
        while (previous < 58)
        {
            var marker = Assert.Single(runspace.InspectorSheetItems.OfType<InspectorInlineRowViewModel>(), row => row.Node.IsCollectionPage);
            list.ScrollIntoView(marker);
            await UiTestHost.WaitForAsync(() => list.ContainerFromItem(marker) is { IsEffectivelyVisible: true, Bounds.Height: > 0 });
            Assert.True(Assert.IsType<ListBoxItem>(list.ContainerFromItem(marker)).Focus());
            Press(Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => LoadedCount() > previous);
            previous = LoadedCount();
        }

        Assert.Equal(Enumerable.Range(1, 58).Select(value => value.ToString()), runspace.InspectorSheetItems
            .OfType<InspectorInlineRowViewModel>().Select(row => row.Node.DisplayValue));
        Assert.Equal(detailsVisible, tree.IsEffectivelyVisible);

        int LoadedCount() => runspace.InspectorSheetItems.OfType<InspectorInlineRowViewModel>().Count(row => !row.Node.IsCollectionPage);
        void Press(Key key, PhysicalKey physical)
        {
            window.KeyPress(key, RawInputModifiers.None, physical, null);
            window.KeyRelease(key, RawInputModifiers.None, physical, null);
        }
    }
}
