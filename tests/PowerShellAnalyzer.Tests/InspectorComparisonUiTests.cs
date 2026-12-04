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
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorComparisonUiTests
{
    [AvaloniaFact]
    public async Task NestedComparisonUsesExactPathsAndFiltersWithoutChangingTheInspector()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var menu = shell.Window.FindControl<InspectorToolView>("InspectorPropertiesView")!
            .FindControl<Button>("InspectorPropertyLayoutButton")!;
        await RunAsync(shell, runspace, """
            $global:nestedCompareReads = 0
            $phase = [pscustomobject]@{ State = 'Warm'; Owner = 'Field Ops'
                'Service notes' = "Harbor relay 07`r`nCheck the north cabinet.`r`nAwait the permit.  `r`n"
                Narrative = ('x' * 1500) + 'permit pending' }
            $phase | Add-Member ScriptProperty LiveProbe { $global:nestedCompareReads++; 123 }
            [pscustomobject]@{ Name = 'Relay before'; Phase = $phase; Samples = @(9,12,15)
                Metrics = [ordered]@{ East = 32; West = 41 } }
            """, "Relay before");
        Click(await OpenMenuAsync(menu, "Set Comparison Baseline"));
        await UiTestHost.WaitForAsync(() => runspace.InspectorBaseline is not null);

        await RunAsync(shell, runspace, """
            $phase = [pscustomobject]@{ State = 'Ready'; Owner = 'Field Ops'
                'Service notes' = "Harbor relay 07`r`nCheck the south cabinet.`r`nPermit approved.  `r`n"
                Narrative = ('x' * 1500) + 'permit printed' }
            $phase | Add-Member ScriptProperty LiveProbe { $global:nestedCompareReads++; 456 }
            [pscustomobject]@{ Name = 'Relay follow-up'; Phase = $phase; Samples = @(9,18,15)
                Metrics = [ordered]@{ West = 41; East = 37 } }
            """, "Relay follow-up");
        var target = runspace.SelectedInspectorTarget;
        var snapshot = runspace.CurrentInspectorSnapshot;
        var session = Assert.IsType<PowerShellSession>(runspace.Session);
        var readCount = session.NativeRunspace.SessionStateProxy.GetVariable("nestedCompareReads");
        Click(await OpenMenuAsync(menu, "Compare with Baseline..."));
        await UiTestHost.WaitForAsync(() => shell.Window.OwnedWindows.OfType<InspectorComparisonWindow>().Any());
        var dialog = Assert.Single(shell.Window.OwnedWindows.OfType<InspectorComparisonWindow>());
        dialog.Width = dialog.MinWidth;
        dialog.Height = 410;
        var model = Assert.IsType<InspectorComparisonViewModel>(dialog.DataContext);
        Assert.True(model.HasNestedPaths);
        Assert.Contains(model.VisibleRows, row => row is { Name: "$.Samples[1]", BaselineValue: "12", CurrentValue: "18", IsChanged: true });
        Assert.Contains(model.VisibleRows, row => row is { Name: "$.Metrics['East']", BaselineValue: "32", CurrentValue: "37", IsChanged: true });
        Assert.Contains(model.VisibleRows, row => row is { Name: "$.Phase.LiveProbe", Kind: CapturedPropertyComparison.Difference.Unavailable });
        Assert.DoesNotContain(model.VisibleRows, row => row.Name == "$.Metrics['West']");
        var grid = dialog.FindControl<DataGrid>("ComparisonGrid")!;
        await UiTestHost.WaitForAsync(() => grid.GetVisualDescendants().OfType<DataGridRow>()
            .Any(row => row.DataContext is CapturedPropertyComparison.Row { Name: "$.Samples[1]" } && row.Bounds.Height > 0));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "inspector-compare-nested-paths-590.png", shell.ContentRoot)));

        var filter = dialog.FindControl<TextBox>("ComparisonFilter")!;
        filter.Text = "permit printed";
        await UiTestHost.WaitForAsync(() => model.VisibleRows.Count == 1);
        Assert.Equal("$.Phase.Narrative", model.VisibleRows[0].Path);
        Assert.True(model.VisibleRows[0].IsChanged);

        var viewValues = dialog.FindControl<Button>("ComparisonViewValues")!;
        filter.Text = "Service notes";
        await UiTestHost.WaitForAsync(() => model.VisibleRows.Count == 1);
        var notes = model.VisibleRows[0];
        grid.SelectedItem = notes;
        Assert.True(viewValues.IsEnabled);
        Assert.True(grid.Focus());
        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => dialog.OwnedWindows.OfType<ComparedFieldValuesWindow>().Any(window => window.IsVisible));
        var detail = Assert.Single(dialog.OwnedWindows.OfType<ComparedFieldValuesWindow>());
        detail.Width = detail.MinWidth;
        const string path = "$.Phase.'Service notes'";
        const string original = "Harbor relay 07\r\nCheck the north cabinet.\r\nAwait the permit.  \r\n";
        const string revised = "Harbor relay 07\r\nCheck the south cabinet.\r\nPermit approved.  \r\n";
        var before = detail.FindControl<TextBox>("ComparedFieldBaselineValue")!;
        var after = detail.FindControl<TextBox>("ComparedFieldCurrentValue")!;
        Assert.True(before.IsReadOnly && after.IsReadOnly);
        Assert.Equal(original, before.Text);
        Assert.Equal(revised, after.Text);
        Assert.Equal(path, detail.FindControl<TextBox>("ComparedFieldPath")!.Text);
        await UiTestHost.WaitForAsync(() => detail.ClientSize.Width == detail.MinWidth && before.Bounds.Width > 190 && after.Bounds.Width > 190);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(detail, "inspector-compare-full-values.png", shell.ContentRoot)));
        await ExpectCopy("ComparedFieldCopyBaseline", "baseline value", original);
        await ExpectCopy("ComparedFieldCopyCurrent", "current value", revised);
        await ExpectCopy("ComparedFieldCopyPath", "field path", path);
        detail.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => !detail.IsVisible && grid.IsKeyboardFocusWithin);
        Assert.Same(notes, grid.SelectedItem);

        filter.Text = "LiveProbe";
        await UiTestHost.WaitForAsync(() => model.VisibleRows.Count == 1);
        grid.SelectedItem = model.VisibleRows[0];
        Click(viewValues);
        await UiTestHost.WaitForAsync(() => dialog.OwnedWindows.OfType<ComparedFieldValuesWindow>().Any(window => window.IsVisible));
        var unavailable = Assert.Single(dialog.OwnedWindows.OfType<ComparedFieldValuesWindow>());
        Assert.False(unavailable.FindControl<Button>("ComparedFieldCopyBaseline")!.IsEnabled);
        Assert.False(unavailable.FindControl<Button>("ComparedFieldCopyCurrent")!.IsEnabled);
        unavailable.Close();

        filter.Text = "samples";
        await UiTestHost.WaitForAsync(() => model.VisibleRows.Count == 1);
        Assert.Equal("$.Samples[1]", model.VisibleRows[0].Name);
        Click(dialog.FindControl<CheckBox>("ComparisonShowSame")!);
        await UiTestHost.WaitForAsync(() => model.VisibleRows.Count == 3);
        Assert.Equal(["$.Samples[0]", "$.Samples[1]", "$.Samples[2]"], model.VisibleRows.Select(row => row.Name));
        Assert.Same(target, runspace.SelectedInspectorTarget);
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        Assert.Equal(readCount, session.NativeRunspace.SessionStateProxy.GetVariable("nestedCompareReads"));
        dialog.Close();

        async Task ExpectCopy(string button, string label, string expected)
        {
            await detail.Clipboard!.SetTextAsync("Other clipboard contents");
            Click(detail.FindControl<Button>(button)!);
            await UiTestHost.WaitForAsync(() => detail.FindControl<TextBlock>("ComparedFieldNotice")!.Text == $"Copied {label}.");
            Assert.Equal(expected, await detail.Clipboard.TryGetTextAsync());
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ComparedPropertiesAreFrozenAcrossRerunsAndNeverInvokeAGetter(bool docked)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var window = shell.Window;
        window.Width = 1050;
        window.Height = 710;
        var inspector = window.FindControl<InspectorToolView>("InspectorPropertiesView")!;
        var menu = inspector.FindControl<Button>("InspectorPropertyLayoutButton")!;
        await RunAsync(shell, runspace, """
            $global:comparisonGetterCalls = 0
            $reading = [pscustomobject]@{ Name = 'Harbor baseline'; State='Stable'; Reading=23; Retired='North sensor'; Location='West Dock' }
            $reading | Add-Member ScriptProperty RawProbe { $global:comparisonGetterCalls++; 99 }
            $reading
            """, "Harbor baseline");
        if (docked)
        {
            var workbench = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            Click(workbench.FindControl<ToggleButton>("DockPropertiesButton")!);
            var pane = workbench.FindControl<Border>("OutputPropertiesPane")!;
            await UiTestHost.WaitForAsync(() => pane.IsEffectivelyVisible && pane.IsVisualAncestorOf(inspector));
        }

        var session = Assert.IsType<PowerShellSession>(runspace.Session);
        var reads = session.NativeRunspace.SessionStateProxy.GetVariable("comparisonGetterCalls");
        Click(await OpenMenuAsync(menu, "Set Comparison Baseline"));
        await UiTestHost.WaitForAsync(() => runspace.InspectorBaseline is not null);
        var frozen = runspace.InspectorBaseline!;
        Assert.Equal(reads, session.NativeRunspace.SessionStateProxy.GetVariable("comparisonGetterCalls"));
        Assert.Equal("23", frozen.Properties["Reading"].Display);
        Assert.True(frozen.Properties["RawProbe"].IsUnavailable);
        await RunAsync(shell, runspace, """
            $reading = [pscustomobject]@{ Name = 'Harbor latest'; State='Stable'; Reading=37; Alerts=2; Location='West Dock' }
            $reading | Add-Member ScriptProperty RawProbe { $global:comparisonGetterCalls++; 42 }
            $reading
            """, "Harbor latest");
        reads = session.NativeRunspace.SessionStateProxy.GetVariable("comparisonGetterCalls");
        var live = runspace.SelectedInspectorTarget;
        Assert.Same(frozen, runspace.InspectorBaseline);

        Click(await OpenMenuAsync(menu, "Compare with Baseline..."));
        InspectorComparisonWindow? dialog = null;
        await UiTestHost.WaitForAsync(() => (dialog = window.OwnedWindows.OfType<InspectorComparisonWindow>().SingleOrDefault()) is
            { IsVisible: true, Bounds.Width: > 0 });
        var comparison = Assert.IsType<InspectorComparisonViewModel>(dialog!.DataContext);
        var grid = dialog.FindControl<DataGrid>("ComparisonGrid")!;
        Assert.True(grid.IsReadOnly);
        Assert.Contains("Harbor baseline", comparison.BaselineLabel, StringComparison.Ordinal);
        Assert.Contains("Harbor latest", comparison.CurrentLabel, StringComparison.Ordinal);
        Assert.Equal(new[] { "Alerts", "Name", "RawProbe", "Reading", "Retired" }, comparison.VisibleRows.Select(row => row.Name));
        var change = comparison.VisibleRows.Single(row => row.Name == "Reading");
        Assert.Equal(("Changed", "23", "37"), (change.Status, change.BaselineValue, change.CurrentValue));
        var deferred = comparison.VisibleRows.Single(row => row.Name == "RawProbe");
        Assert.Equal(("Unavailable", "Not read", "Not read"), (deferred.Status, deferred.BaselineValue, deferred.CurrentValue));
        Assert.Equal("2 changed  /  1 added  /  1 removed  /  1 unavailable", comparison.Summary);
        if (docked)
        {
            dialog.Width = dialog.MinWidth;
            dialog.Height = dialog.MinHeight;
        }
        await UiTestHost.WaitForAsync(() => grid.GetVisualDescendants().OfType<DataGridRow>().Count() >= 5);
        if (!docked)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "inspector-compare-captured-properties.png", shell.ContentRoot)));
        }
        grid.SelectedItem = change;
        Assert.True(grid.Focus());
        var copy = Assert.Single(dialog.GetPlatformSettings()!.HotkeyConfiguration.Copy, gesture => gesture.Key == Key.C);
        dialog.KeyPress(copy.Key, copy.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control,
            PhysicalKey.C, null);
        Assert.Contains("\"Changed\"\t\"Reading\"\t\"23\"\t\"37\"", await dialog.Clipboard!.TryGetTextAsync());

        Click(dialog.FindControl<CheckBox>("ComparisonShowSame")!);
        await UiTestHost.WaitForAsync(() => comparison.ShowSameDisplay && comparison.VisibleRows.Count == 7);
        Assert.Equal("Same display", comparison.VisibleRows.Single(row => row.Name == "State").Status);
        dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible);
        Assert.Same(frozen, runspace.InspectorBaseline);
        Assert.Same(live, runspace.SelectedInspectorTarget);
        Assert.Equal(reads, session.NativeRunspace.SessionStateProxy.GetVariable("comparisonGetterCalls"));
    }

    [AvaloniaFact]
    public async Task AStaleMenuCannotChangeTheBaselineInEitherRunspace()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var original = Assert.Single(vm.Runspaces);
        var menu = shell.Window.FindControl<InspectorToolView>("InspectorPropertiesView")!
            .FindControl<Button>("InspectorPropertyLayoutButton")!;
        await RunAsync(shell, original, "[pscustomobject]@{ Name='North' }", "North");
        Click(await OpenMenuAsync(menu, "Set Comparison Baseline"));
        await UiTestHost.WaitForAsync(() => original.InspectorBaseline is not null);
        var baseline = original.InspectorBaseline;
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var peer = vm.SelectedRunspace!;
        await RunAsync(shell, peer, "[pscustomobject]@{ Name='South' }", "South");
        Assert.False((await OpenMenuAsync(menu, "Compare with Baseline...")).IsEffectivelyEnabled);
        Click(FindChoice(menu, "Set Comparison Baseline"));
        await UiTestHost.WaitForAsync(() => peer.InspectorBaseline is not null);
        var peerBaseline = peer.InspectorBaseline;
        var clear = await OpenMenuAsync(menu, "Clear Comparison Baseline");
        vm.SelectedRunspace = original;
        clear.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Same(baseline, original.InspectorBaseline);
        Assert.Same(peerBaseline, peer.InspectorBaseline);
        menu.Flyout!.Hide();
        Click(await OpenMenuAsync(menu, "Clear Comparison Baseline"));
        Assert.Null(original.InspectorBaseline);
        Assert.Same(peerBaseline, peer.InspectorBaseline);
    }

    private static async Task RunAsync(UiShellHandle shell, RunspaceTabViewModel runspace, string command, string name)
    {
        runspace.CommandText = command;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.InspectionRequest is null &&
            runspace.CurrentInspectorSnapshot is { IsPreview: false } snapshot &&
            snapshot.SummaryEntries.Any(entry => entry.Name == "Name" && Equals(entry.RawValue, name)));
    }

    private static async Task<MenuItem> OpenMenuAsync(Button button, string header)
    {
        Click(button);
        var item = FindChoice(button, header);
        await UiTestHost.WaitForAsync(() => button.Flyout!.IsOpen && item.IsEffectivelyVisible && item.Bounds.Width > 0);
        return item;
    }

    private static MenuItem FindChoice(Button button, string header) =>
        Assert.Single(((MenuFlyout)button.Flyout!).Items.OfType<MenuItem>(), item => Equals(item.Header, header));

    private static void Click(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseDown(point, MouseButton.Left);
        top.MouseUp(point, MouseButton.Left);
    }
}
