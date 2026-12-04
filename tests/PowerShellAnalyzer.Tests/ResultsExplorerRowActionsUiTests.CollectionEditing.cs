using System.Collections;
using System.Management.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed partial class ResultsExplorerRowActionsUiTests
{
    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task HierarchyEditsTheExactCollectionWithoutLeavingResults(bool nested, bool dictionary)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = nested ? 1140 : window.MinWidth;
        window.Height = 770;
        var runspace = vm.SelectedRunspace!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.IsHierarchicalResultsMode = true;
        var ratesLiteral = dictionary ? "[ordered]@{ Lower = 12; Upper = 24 }" : "[int[]]@(12, 24)";
        runspace.CommandText = $$"""
            $rates = {{ratesLiteral}}
            $station = [pscustomobject]@{ Rates = $rates }
            $map = [ordered]@{ 'North Pier' = $station }
            [pscustomobject]@{ Report = 'Harbor relay'; Rates = $rates; Stations = $map }
            [pscustomobject]@{ Report = 'Peer'; Rates = $rates }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.HierarchicalResultRoots.Count == 2);
        var execution = runspace.LatestExecutionRequestId;
        var source = runspace.HierarchicalResultsTreeSource!;
        var grid = UiTestHost.FindRequiredDescendant<TreeDataGrid>(window, "HierarchicalResultsTreeGrid");
        var path = new IndexPath(0);
        var owner = Assert.IsType<PSObject>(runspace.ResultRows[0]);
        if (nested)
        {
            path = await ExpandForChildAsync(path, "Stations");
            path = await ExpandForChildAsync(path, "North Pier");
            var map = Assert.IsAssignableFrom<IDictionary>(owner.Properties["Stations"].Value);
            owner = Assert.IsType<PSObject>(map["North Pier"]);
        }
        path = await ExpandForChildAsync(path, "Rates");
        Assert.True(source.TryGetModelAt(path, out var rates));
        var original = owner.Properties["Rates"].Value;
        var row = Assert.IsType<TreeDataGridRow>(grid.RowsPresenter!.BringIntoView(source.Rows.ModelIndexToRowIndex(path)));
        await UiTestHost.WaitForAsync(() => row.TryGetCell(0) is { Bounds.Width: > 0 });
        Click(window, row.TryGetCell(0)!);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.CurrentInspectorRawValue, original));
        if (dictionary) runspace.SetInspectorSelectionLock(true);
        var menuItem = await OpenMenuAsync();
        Assert.True(menuItem.IsEnabled);
        await ClickMenuItemAsync(row, "Edit Collection Items...");
        var dialog = await FindDialogAsync();
        Assert.Equal(nested ? "$.Stations['North Pier'].Rates" : "$.Rates",
            dialog.FindControl<TextBlock>("CollectionPropertyName")!.Text);
        Assert.Equal("RESULTS / OUTPUT 1", dialog.FindControl<TextBlock>("CollectionContextLabel")!.Text);
        var value = dialog.FindControl<TextBox>("CollectionValue")!;
        value.Text = "36";
        if (nested)
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "results-hierarchy-collection-edit.png", shell.ContentRoot)));
        Click(dialog, dialog.FindControl<Button>("CollectionApply")!);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && !ReferenceEquals(original, owner.Properties["Rates"].Value));
        AssertAppliedValues();
        Assert.Same(original, Assert.IsType<PSObject>(runspace.ResultRows[1]).Properties["Rates"].Value);
        Assert.Same(rates, source.RowSelection!.SelectedItem);
        Assert.True(runspace.IsHierarchicalResultsMode);
        Assert.Equal(execution, runspace.LatestExecutionRequestId);
        Assert.Same(source, runspace.HierarchicalResultsTreeSource);
        if (dictionary)
        {
            Assert.True(runspace.IsInspectorSelectionLocked);
            Assert.Same(original, runspace.SelectedInspectorTarget!.RawValue);
        }
        else
        {
            var replacement = owner.Properties["Rates"].Value;
            await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.CurrentInspectorRawValue, replacement) &&
                runspace.CurrentInspectorSnapshot is { IsPreview: false });
        }
        source.Expand(path);
        await UiTestHost.WaitForAsync(() => rates!.Children.Any(child => child.Contents == "36"));
        if (nested)
        {
            grid.RowsPresenter.BringIntoView(source.Rows.ModelIndexToRowIndex(path.Append(1)));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-hierarchy-collection-applied.png", shell.ContentRoot)));
        }

        // Switching the result mode retires a staged change rather than following the current selection.
        row = Assert.IsType<TreeDataGridRow>(grid.RowsPresenter.BringIntoView(source.Rows.ModelIndexToRowIndex(path)));
        await OpenMenuAsync();
        await ClickMenuItemAsync(row, "Edit Collection Items...");
        dialog = await FindDialogAsync();
        var pendingApply = dialog.FindControl<Button>("CollectionApply")!;
        dialog.FindControl<TextBox>("CollectionValue")!.Text = "72";
        runspace.IsHierarchicalResultsMode = false;
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible);
        pendingApply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        AssertAppliedValues();

        void AssertAppliedValues()
        {
            var replacement = owner.Properties["Rates"].Value;
            if (dictionary)
            {
                var map = Assert.IsAssignableFrom<IDictionary>(replacement);
                Assert.Equal(new[] { "Lower", "Upper" }, map.Keys.Cast<string>());
                Assert.Equal(36, map["Lower"]);
                Assert.Equal(24, map["Upper"]);
            }
            else Assert.Equal([36, 24], Assert.IsType<int[]>(replacement));
        }

        async Task<MenuItem> OpenMenuAsync()
        {
            if (nested) Click(window, row.TryGetCell(0)!, MouseButton.Right);
            else
            {
                Assert.True(row.TryGetCell(0)!.Focus());
                Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
            }
            await UiTestHost.WaitForAsync(() => row.ContextMenu?.IsOpen == true);
            return Assert.Single(row.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Edit Collection Items..."));
        }

        async Task<InspectorCollectionEditorWindow> FindDialogAsync()
        {
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<InspectorCollectionEditorWindow>().Any(dialog => dialog.IsVisible));
            return Assert.Single(window.OwnedWindows.OfType<InspectorCollectionEditorWindow>(), dialog => dialog.IsVisible);
        }

        async Task<IndexPath> ExpandForChildAsync(IndexPath parentPath, string name)
        {
            Assert.True(source.TryGetModelAt(parentPath, out var parent));
            source.Expand(parentPath);
            await UiTestHost.WaitForAsync(() => parent.Children.Any(child => child.Name == name));
            var child = Assert.Single(parent.Children, child => child.Name == name);
            return parentPath.Append(parent.Children.IndexOf(child));
        }
    }
}
