using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class GroupedResultOrderUiTests
{
    [AvaloniaFact]
    public async Task PendingFilterCannotPublishUnderASupersededGroupOrder()
    {
        using var worker = new BlockedFilter();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(
            configureServices: services => services.AddSingleton<GroupedResultLayoutBuilder>(worker));
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var token = TestContext.Current.CancellationToken;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = "[pscustomobject]@{ Zone='A'; Watts=1 }; [pscustomobject]@{ Zone='B'; Watts=3 }";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 2);
        runspace.SetResultGroupingKeys(["Zone"]);
        var pending = vm.SetGroupedResultFilterAsync(runspace, "A", static () => true, token);
        try
        {
            await worker.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            runspace.GroupOrder = new(ResultGroupOrderKind.Sum, true, "Watts");
            var current = runspace.GroupedResultsTreeSource!;
            Assert.Equal("B", current.Items.First().GroupKey);
            worker.Release();
            Assert.False(await pending);
            Assert.Null(runspace.GroupedFilter);
            Assert.Same(current, runspace.GroupedResultsTreeSource);
        }
        finally
        {
            worker.Release();
            await pending;
        }
    }

    [AvaloniaFact]
    public async Task GroupRankDialogOrdersFilteredPipelineResultsWithoutMovingTheSelectedObject()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var owner = shell.Window;
        owner.Width = 1280;
        var runspace = Assert.Single(vm.Runspaces);
        var token = TestContext.Current.CancellationToken;
        runspace.CommandText = """
            [pscustomobject]@{ Zone='Coastal'; Station='Alder Bay'; Watts=22; State='Live' }
            [pscustomobject]@{ Zone='Coastal'; Station='Bower Point'; Watts=80; State='Retired' }
            [pscustomobject]@{ Zone='Harbor'; Station='Shipyard'; Watts=41; State='Live' }
            [pscustomobject]@{ Zone='Harbor'; Station='North Pier'; Watts=30; State='Live' }
            [pscustomobject]@{ Zone='Inland'; Station='Helm Ridge'; Watts=12; State='Live' }
            [pscustomobject]@{ Zone='Unscored'; Station='Legacy Dock'; Watts='950'; State='Live' }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 6);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.SetResultGroupingKeys(["Zone"]);
        runspace.SetResultSort([new("Station")]);
        var source = runspace.GroupedResultsTreeSource!;
        Assert.Equal(["Coastal", "Harbor", "Inland", "Unscored"], Names());
        source.Expand(new IndexPath(0));
        source.RowSelection!.SelectedIndex = new IndexPath(0, 0);
        await UiTestHost.WaitForAsync(() => runspace.SelectedResultRow?["Station"] == "Alder Bay" && runspace.CurrentInspectorRawValue is not null);
        var inspected = runspace.CurrentInspectorRawValue;
        var execution = runspace.LatestExecutionRequestId;
        runspace.CommandText = "# preserved draft";
        var groupKeys = UiTestHost.FindRequiredDescendant<Button>(owner, "ResultGroupKeysButton");
        var view = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(owner);
        groupKeys.Flyout!.ShowAt(groupKeys);
        var button = view.FindControl<Button>("ResultGroupOrderButton")!;
        await UiTestHost.WaitForAsync(() => groupKeys.Flyout.IsOpen && button.IsEffectivelyEnabled);
        Click(button);
        await UiTestHost.WaitForAsync(() => owner.OwnedWindows.OfType<ResultGroupOrderWindow>().Any(dialog => dialog.IsVisible));
        var dialog = Assert.Single(owner.OwnedWindows.OfType<ResultGroupOrderWindow>());
        dialog.Width = dialog.MinWidth;
        dialog.FindControl<ComboBox>("GroupOrderMode")!.SelectedIndex = 2;
        var metric = dialog.FindControl<ComboBox>("GroupOrderMeasure")!;
        Assert.Equal("Watts", Assert.IsType<ResultSummaryColumn>(metric.SelectedItem).Key);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "result-group-order-options.png", shell.ContentRoot)));
        Click(dialog.FindControl<Button>("ApplyGroupOrder")!);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && runspace.GroupOrder?.Kind == ResultGroupOrderKind.Sum);
        Assert.Equal(["Coastal", "Harbor", "Inland", "Unscored"], Names());
        Assert.Equal("102", runspace.GroupedResultsTreeSource!.Items.First().GroupMeasureText);

        Assert.True(await vm.SetGroupedResultFilterAsync(runspace, "Live", static () => true, token));
        Assert.Equal(["Harbor", "Coastal", "Inland", "Unscored"], Names());
        var ranked = runspace.GroupedResultsTreeSource!;
        Assert.Equal("71", ranked.Items.First().GroupMeasureText);
        Assert.True(ranked.Items.Skip(1).First().IsGroupExpanded);
        Assert.Equal("Alder Bay", ranked.RowSelection!.SelectedItem?.Row?["Station"]);
        Assert.Same(inspected, runspace.CurrentInspectorRawValue);
        Assert.Equal(execution, runspace.LatestExecutionRequestId);
        Assert.Equal("# preserved draft", runspace.CommandText);
        Assert.Contains("Groups: Sum of Watts (highest first)", runspace.ResultSummaryText);
        var saved = runspace.CaptureResultsLayout();
        Assert.Equal(runspace.GroupOrder, saved.GroupOrder);
        runspace.GroupOrder = null;
        Assert.Equal(["Coastal", "Harbor", "Inland", "Unscored"], Names());
        var target = vm.CaptureResultsLayoutTarget()!;
        Assert.True(vm.TryApplyResultsLayout(target, new(saved, target.Before, "ranked.psa-layout.json", runspace.Name)));
        Assert.Equal(["Harbor", "Coastal", "Inland", "Unscored"], Names());
        Assert.Equal("Live", runspace.GroupedFilter?.Query);
        Assert.Same(inspected, runspace.CurrentInspectorRawValue);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(owner, "result-group-ranking.png", shell.ContentRoot)));

        string[] Names() => runspace.GroupedResultsTreeSource!.Items.Select(group => group.GroupKey).ToArray();
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private sealed class BlockedFilter : GroupedResultLayoutBuilder, IDisposable
    {
        private readonly ManualResetEventSlim _release = new();
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal override GroupedResultLayout Build(GroupedResultLayoutInput input, CancellationToken token)
        {
            if (input.Filter is not null)
            {
                Entered.TrySetResult();
                if (!_release.Wait(TimeSpan.FromSeconds(15), token))
                    throw new TimeoutException("The test did not release the filter worker.");
            }
            return base.Build(input, token);
        }

        public void Release() => _release.Set();
        public void Dispose() => _release.Dispose();
    }
}
