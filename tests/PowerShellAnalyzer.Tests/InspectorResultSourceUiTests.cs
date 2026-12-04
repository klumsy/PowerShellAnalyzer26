using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorResultSourceUiTests
{
    [AvaloniaFact]
    public async Task PickerCanRevealAUniqueOutputButDoesNotGuessAnUnselectedDuplicate()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        var runspace = owner.SelectedRunspace!;
        runspace.CommandText = """
            [pscustomobject]@{ Name = 'Start' }
            $shared = [pscustomobject]@{ Name = 'Duplicate' }
            $shared
            $shared
            [pscustomobject]@{ Name = 'Unique' }
            """;
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 4);
        var menu = window.FindControl<InspectorToolView>("InspectorPropertiesView")!.FindControl<Button>("InspectorPropertyLayoutButton")!;
        var action = ((MenuFlyout)menu.Flyout!).Items.OfType<MenuItem>().Single(item => item.Name == "InspectorRevealSourceMenuItem");
        Assert.Same(runspace.ResultRows[1], runspace.ResultRows[2]);

        await InspectAsync(1);
        Assert.Null(runspace.GetInspectedResultSource());
        Click(menu);
        await UiTestHost.WaitForAsync(() => menu.Flyout!.IsOpen);
        Assert.False(action.IsEffectivelyEnabled);
        menu.Flyout!.Hide();

        await InspectAsync(3);
        Assert.Equal(3, runspace.GetInspectedResultSource()?.OutputIndex);
        Click(menu);
        await UiTestHost.WaitForAsync(() => menu.Flyout!.IsOpen && action.IsEffectivelyEnabled && action.Bounds.Width > 0);
        Click(action);
        await UiTestHost.WaitForAsync(() => runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.ResultsExplorer &&
            runspace.SelectedResultRow?.OutputIndex == 3);

        async Task InspectAsync(int index)
        {
            runspace.SelectedInspectorTarget = runspace.FindInspectorTarget(runspace.ResultRows[index]!)!;
            await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.CurrentInspectorRawValue, runspace.ResultRows[index]) &&
                runspace.CurrentInspectorSnapshot is { IsPreview: false } && runspace.InspectionRequest is null);
        }
    }

    [AvaloniaFact]
    public async Task RetiredOutputEntryAndStaleMenuDoNotLinkToANewerCaptureOfTheSameObject()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var owner = shell.ViewModel;
        var runspace = owner.SelectedRunspace!;
        runspace.CommandText = "$global:relay = [pscustomobject]@{ Name = 'Retained' }; $relay";
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.GetInspectedResultSource()?.OutputIndex == 0);
        var oldEntry = runspace.SelectedOutput!;
        var origin = runspace.GetInspectedResultSource()!;
        var menu = shell.Window.FindControl<InspectorToolView>("InspectorPropertiesView")!.FindControl<Button>("InspectorPropertyLayoutButton")!;
        var action = ((MenuFlyout)menu.Flyout!).Items.OfType<MenuItem>().Single(item => item.Name == "InspectorRevealSourceMenuItem");
        Click(menu);
        await UiTestHost.WaitForAsync(() => menu.Flyout!.IsOpen && action.IsEffectivelyEnabled);

        runspace.CommandText = "'new first row'; $relay";
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 2);
        Assert.Same(oldEntry.RawValue, runspace.ResultRows[1]);
        Assert.False(origin.IsCurrent(runspace));
        runspace.SelectedOutput = oldEntry;
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.CurrentInspectorRawValue, oldEntry.RawValue) &&
            runspace.CurrentInspectorSnapshot is { IsPreview: false } && runspace.InspectionRequest is null);
        Assert.Null(runspace.GetInspectedResultSource());
        action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(RunspaceWorkspaceTab.Console, runspace.SelectedWorkspaceTab);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NestedPropertiesReturnsToTheExactDuplicateOutputWithoutChangingTheFilter(bool hide)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 1040;
        window.Height = 710;
        window.SetInspectorPaneWidth(240);
        var runspace = owner.SelectedRunspace!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = """
            $relay = [pscustomobject]@{ Name = 'Relay'; Zone = 'Harbor'; Endpoint = [pscustomobject]@{ Code = 'North Pier' } }
            $relay
            [pscustomobject]@{ Name = 'Beacon'; Zone = 'Ridge'; Endpoint = [pscustomobject]@{ Code = 'West Hill' } }
            $relay
            """;
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 3);
        Assert.Same(runspace.ResultRows[0], runspace.ResultRows[2]);
        runspace.SetResultGroupingKeys(["Zone"]);
        await UiTestHost.WaitForAsync(() => runspace.GroupedResultsTreeSource is { } grouped &&
            owner.TryGetGroupedOutputPath(grouped, 2, out var path) && path.Count == 2);
        var source = runspace.GroupedResultsTreeSource!;
        Assert.True(owner.TryGetGroupedOutputPath(source, 2, out var occurrence));
        source.Expand(occurrence[..^1]);
        source.RowSelection!.SelectedIndex = occurrence;
        await UiTestHost.WaitForAsync(() => runspace.SelectedResultRow?.OutputIndex == 2 && !runspace.IsReadingInspectorProperty &&
            runspace.InspectionRequest is null && runspace.InspectorEntries.Any(entry => entry.Name == "Endpoint"));

        var inspector = window.FindControl<InspectorToolView>("InspectorPropertiesView")!;
        var sheet = inspector.FindControl<ListBox>("InspectorPropertySheetList")!;
        ListBoxItem? member = null;
        await UiTestHost.WaitForAsync(() => (member = sheet.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(row =>
            row.IsEffectivelyVisible && row.DataContext is PropertyEntryViewModel { Name: "Endpoint" })) is { Bounds.Height: > 0 });
        Click(member!, MouseButton.Right);
        await UiTestHost.WaitForAsync(() => member!.ContextMenu is { IsOpen: true });
        Click(member!.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Inspect as Object")));
        await UiTestHost.WaitForAsync(() => runspace.CanReturnInspectorParent && runspace.InspectionRequest is null &&
            runspace.InspectorEntries.Any(entry => entry.Name == "Code" && entry.DisplayValue == "North Pier"));
        var target = runspace.SelectedInspectorTarget;

        var textFilter = hide ? "Ridge" : "Harbor";
        Assert.True(await owner.SetGroupedResultFilterAsync(runspace, textFilter, () => true, TestContext.Current.CancellationToken));
        Assert.Same(target, runspace.SelectedInspectorTarget);
        runspace.GroupedResultsTreeSource!.RowSelection!.Clear();
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Console;
        var snapshot = runspace.CurrentInspectorSnapshot;
        var revision = runspace.LatestExecutionRequestId;
        runspace.CommandText = "# unchanged draft";
        var menu = inspector.FindControl<Button>("InspectorPropertyLayoutButton")!;
        Click(menu);
        var action = Assert.Single(((MenuFlyout)menu.Flyout!).Items.OfType<MenuItem>(),
            item => item.Name == "InspectorRevealSourceMenuItem");
        await UiTestHost.WaitForAsync(() => menu.Flyout!.IsOpen && action.IsEffectivelyEnabled && action.Bounds.Width > 0);
        Click(action);

        await UiTestHost.WaitForAsync(() => runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.ResultsExplorer &&
            (hide ? runspace.HierarchicalResultsTreeSource?.RowSelection?.SelectedIndex == new IndexPath(2) :
                runspace.SelectedResultRow?.OutputIndex == 2));
        Assert.Equal(hide, runspace.IsHierarchicalResultsMode);
        Assert.Equal(textFilter, runspace.GroupedFilter?.Query);
        Assert.Equal(["Zone"], runspace.ActiveResultGroupKeys);
        Assert.Same(target, runspace.SelectedInspectorTarget);
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        Assert.True(runspace.CanReturnInspectorParent);
        var grid = UiTestHost.FindRequiredDescendant<TreeDataGrid>(window, hide ? "HierarchicalResultsTreeGrid" : "ResultsTreeGrid");
        await UiTestHost.WaitForAsync(() => grid.IsKeyboardFocusWithin);
        Assert.Equal(revision, runspace.LatestExecutionRequestId);
        Assert.Equal("# unchanged draft", runspace.CommandText);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, $"inspector-output-source-{(hide ? "hierarchy" : "grouped")}.png", shell.ContentRoot)));
    }

    private static void Click(Control control, MouseButton button = MouseButton.Left)
    {
        var host = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, host)!.Value;
        host.MouseDown(point, button);
        host.MouseUp(point, button);
    }
}
