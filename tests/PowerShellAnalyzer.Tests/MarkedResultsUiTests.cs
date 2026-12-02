using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class MarkedResultsUiTests
{
    private const string Script = """
        [pscustomobject]@{ Name = 'North relay'; Area = 'North'; Score = 42; Detail = @{ State = 'ready' } }
        [pscustomobject]@{ Name = 'West relay'; Area = 'West'; Score = 90; Detail = @{ State = 'queued' } }
        [pscustomobject]@{ Name = 'East relay'; Area = 'East'; Score = 15; Detail = @{ State = 'watch' } }
        """;

    [AvaloniaFact]
    public async Task MarksFollowExactOutputsAcrossViewChangesAndStoreOriginalObjects()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var token = TestContext.Current.CancellationToken;
        var window = shell.Window;
        var vm = shell.ViewModel;
        var owner = vm.SelectedRunspace!;
        await RunAsync(vm, owner);
        var grouped = Find<TreeDataGrid>(window, "ResultsTreeGrid");
        var hierarchy = Find<TreeDataGrid>(window, "HierarchicalResultsTreeGrid");
        var button = Find<Button>(window, "MarkedResultsButton");
        var first = owner.ResultRows[0];
        var third = owner.ResultRows[2];
        var focus = await FocusOutputAsync(grouped, 2);
        Press(window, Key.Space, PhysicalKey.Space);
        await UiTestHost.WaitForAsync(() => owner.MarkedResultCount == 1 && Stripe(focus, "GroupedResultMark"));

        owner.IsHierarchicalResultsMode = true;
        await UiTestHost.WaitForAsync(() => hierarchy.IsEffectivelyVisible);
        var root = await FocusOutputAsync(hierarchy, 0);
        Press(window, Key.Space, PhysicalKey.Space);
        await UiTestHost.WaitForAsync(() => owner.MarkedResultCount == 2 && Stripe(root, "HierarchyResultMark"));
        Assert.Equal([0, 2], owner.MarkedResultIndexes);
        Assert.True(owner.HierarchicalResultRoots[2].IsMarked);

        owner.IsHierarchicalResultsMode = false;
        owner.SetResultGroupingKeys(["Area"]);
        owner.SetResultSort([new("Score", true)]);
        Assert.True(await vm.SetGroupedResultFilterAsync(owner, "East", static () => true, token));
        Assert.Equal(2, owner.MarkedResultCount);
        var group = Assert.Single(owner.GroupedResultsTreeSource!.Items);
        Assert.True(Assert.Single(group.Children).IsMarked);
        Assert.True(await vm.SetGroupedResultFilterAsync(owner, "", static () => true, token));
        Assert.Equal(2, owner.MarkedResultCount);
        foreach (var (branch, index) in owner.GroupedResultsTreeSource!.Items.Select((node, index) => (node, index)))
            if (branch.Children.Any(child => child.IsMarked))
                owner.GroupedResultsTreeSource.Expand(new IndexPath(index));
        await FocusOutputAsync(grouped, 2);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-marked-rows.png", shell.ContentRoot)));

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var peer = vm.SelectedRunspace!;
        Assert.NotSame(peer, owner);
        Assert.Equal(0, peer.MarkedResultCount);
        vm.SelectedRunspace = owner;
        await UiTestHost.WaitForAsync(() => button.IsEffectivelyVisible);
        Assert.True(await vm.SetGroupedResultFilterAsync(owner, "East", static () => true, token));
        owner.CommandText = "# leave this draft alone";
        var selected = owner.SelectedResultRow;
        var inspector = owner.SelectedInspectorTarget;
        var review = await OpenReviewAsync(window);
        var list = review.FindControl<ListBox>("MarkedResultList")!;
        Assert.Equal([1, 3], list.Items.Cast<MarkedResultListItem>().Select(row => row.Ordinal));
        Assert.Equal(["North relay", "East relay"], list.Items.Cast<MarkedResultListItem>().Select(row => row.Caption));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(review, "results-marked-review.png", shell.ContentRoot)));
        Raise(review.FindControl<Button>("StoreMarks")!);
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<ResultVariableWindow>().Any());
        var dialog = Assert.Single(window.OwnedWindows.OfType<ResultVariableWindow>());
        dialog.FindControl<TextBox>("VariableInput")!.Text = "$picked";
        Raise(dialog.FindControl<Button>("StoreResultButton")!);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.StatusText.Contains("Stored 2 results in $picked", StringComparison.Ordinal));
        var values = Assert.IsType<object[]>(Assert.IsType<PowerShellSession>(owner.Session).NativeRunspace.SessionStateProxy.GetVariable("picked"));
        Assert.Collection(values, item => Assert.Same(first, item), item => Assert.Same(third, item));
        Assert.Equal("# leave this draft alone", owner.CommandText);
        Assert.Same(selected, owner.SelectedResultRow);
        Assert.Same(inspector, owner.SelectedInspectorTarget);
        Assert.Equal(2, owner.MarkedResultCount);

        await RunAsync(vm, owner);
        Assert.Equal(0, owner.MarkedResultCount);
        Assert.All(owner.HierarchicalResultRoots, item => Assert.False(item.IsMarked));
        Assert.False(button.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task LiveProjectionRefreshKeepsTheMarkOnItsOriginalOutput()
    {
        var directory = Directory.CreateTempSubdirectory("psa-live-marks-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var runspace = shell.ViewModel.SelectedRunspace!;
            var window = shell.Window;
            runspace.SetResultGroupingKeys([]);
            var gate = Path.Combine(directory.FullName, "continue");
            runspace.CommandText = $$"""
                [pscustomobject]@{ Name = 'First live row'; Score = 42 }
                while (-not [IO.File]::Exists('{{gate.Replace("'", "''", StringComparison.Ordinal)}}')) { Start-Sleep -Milliseconds 25 }
                1..10 | ForEach-Object { [pscustomobject]@{ Name = "Next row $_"; Score = $_ } }
                """;
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
            await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => runspace.IsBusy && runspace.CachedResultProjection?.Rows.Count == 1);
            var grid = Find<TreeDataGrid>(window, "ResultsTreeGrid");
            await FocusOutputAsync(grid, 0);
            Press(window, Key.Space, PhysicalKey.Space);
            await UiTestHost.WaitForAsync(() => runspace.MarkedResultCount == 1);
            var review = Find<Button>(window, "MarkedResultsButton");
            Assert.False(review.IsEnabled);
            var initial = runspace.ResultRows[0];
            var prior = runspace.GroupedResultsTreeSource;

            await File.WriteAllTextAsync(gate, "", token);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.CachedResultProjection?.Rows.Count == 11 &&
                !ReferenceEquals(prior, runspace.GroupedResultsTreeSource) &&
                runspace.GroupedResultsTreeSource?.Items.Count() == 11);
            Assert.Same(initial, Assert.Single(shell.ViewModel.CaptureMarkedResults(runspace)!.Rows).Source);
            Assert.Equal([0], runspace.MarkedResultIndexes);
            Assert.True(Assert.Single(runspace.GroupedResultsTreeSource!.Items, item => item.IsMarked).Row?.OutputIndex == 0);
            Assert.True(review.IsEnabled);
        }
        finally { directory.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task ReviewCanUnmarkAndExportCapturedRowsButAStalePickerCannotWrite()
    {
        var directory = Directory.CreateTempSubdirectory("psa-marked-csv-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var path = Path.Combine(directory.FullName, "marked.csv");
            var latePath = Path.Combine(directory.FullName, "late.csv");
            var picker = new ExportPicker { Reply = () => Task.FromResult<string?>(path) };
            await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
            var window = shell.Window;
            window.Width = 760;
            var vm = shell.ViewModel;
            var owner = vm.SelectedRunspace!;
            await RunAsync(vm, owner);
            vm.SetGroupedResultColumnVisible(owner, "Detail", visible: false);
            var grid = Find<TreeDataGrid>(window, "ResultsTreeGrid");
            var row = await FocusOutputAsync(grid, 0);
            Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
            await UiTestHost.WaitForAsync(() => row.ContextMenu?.IsOpen == true);
            var mark = Assert.Single(row.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Mark Output"));
            mark.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await UiTestHost.WaitForAsync(() => owner.MarkedResultCount == 1);
            Assert.True(vm.TryChangeResultMark(owner, 1, marked: true));
            Assert.True(vm.TryChangeResultMark(owner, 2, marked: true));
            var marker = Find<Button>(window, "MarkedResultsButton");
            var hierarchy = Find<ToggleButton>(window, "ResultHierarchicalToggle");
            await UiTestHost.WaitForAsync(() => marker.Bounds.Width > 0 && hierarchy.Bounds.Width > 0);
            Assert.True(marker.Bounds.Right <= hierarchy.Bounds.Left);
            var review = await OpenReviewAsync(window);
            var list = review.FindControl<ListBox>("MarkedResultList")!;
            list.SelectedIndex = 1;
            Assert.True(list.Focus());
            Press(review, Key.Delete, PhysicalKey.Delete);
            Assert.Equal([0, 2], owner.MarkedResultIndexes);
            Raise(review.FindControl<Button>("ExportMarks")!);
            await UiTestHost.WaitForAsync(() => vm.StatusText.StartsWith("Exported 2 marked results", StringComparison.Ordinal));
            var csv = await File.ReadAllTextAsync(path, token);
            Assert.Contains("North relay", csv, StringComparison.Ordinal);
            Assert.Contains("East relay", csv, StringComparison.Ordinal);
            Assert.DoesNotContain("West relay", csv, StringComparison.Ordinal);
            Assert.DoesNotContain("Detail", csv, StringComparison.Ordinal);
            Assert.True(csv.IndexOf("North relay", StringComparison.Ordinal) < csv.IndexOf("East relay", StringComparison.Ordinal));
            Assert.Equal(2, owner.MarkedResultCount);

            var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            picker.Reply = () => pending.Task;
            review = await OpenReviewAsync(window);
            Raise(review.FindControl<Button>("ExportMarks")!);
            await UiTestHost.WaitForAsync(() => picker.Calls == 2);
            await vm.NewRunspaceCommand.ExecuteAsync(null);
            pending.SetResult(latePath);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
            Assert.False(File.Exists(latePath));
            Assert.Equal(2, owner.MarkedResultCount);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static async Task RunAsync(MainWindowViewModel owner, RunspaceTabViewModel runspace)
    {
        runspace.SetResultGroupingKeys([]);
        runspace.CommandText = Script;
        await owner.RunCommandCommand.ExecuteAsync(null);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.CachedResultProjection?.Rows.Count == 3 &&
            runspace.GroupedResultsTreeSource is not null && !runspace.IsGroupedResultsUpdating);
    }

    private static async Task<TreeDataGridRow> FocusOutputAsync(TreeDataGrid grid, int output)
    {
        TreeDataGridRow? target = null;
        await UiTestHost.WaitForAsync(() =>
        {
            if (!grid.IsEffectivelyVisible || grid.Rows is not { } rows || grid.RowsPresenter is not { } presenter) return false;
            for (var index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                if (row.Model is ResultTreeNodeViewModel { Row.OutputIndex: var found } && found == output ||
                    row is Avalonia.Controls.Models.TreeDataGrid.IModelIndexableRow { ModelIndexPath: { Count: 1 } path,
                        Model: HierarchicalResultNodeViewModel } && path[0] == output)
                {
                    target = presenter.BringIntoView(index) as TreeDataGridRow;
                    return target?.TryGetCell(0)?.Focus() == true;
                }
            }
            return false;
        });
        return target!;
    }

    private static bool Stripe(TreeDataGridRow row, string name) =>
        row.GetVisualDescendants().OfType<Border>().Any(border => border.Name == name && border.IsEffectivelyVisible);

    private static async Task<MarkedResultsWindow> OpenReviewAsync(Window owner)
    {
        Raise(Find<Button>(owner, "MarkedResultsButton"));
        await UiTestHost.WaitForAsync(() => owner.OwnedWindows.OfType<MarkedResultsWindow>().Any());
        return Assert.Single(owner.OwnedWindows.OfType<MarkedResultsWindow>());
    }

    private static T Find<T>(Window window, string name) where T : Control => UiTestHost.FindRequiredDescendant<T>(window, name);
    private static void Raise(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Press(TopLevel window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        if (window.IsVisible) window.KeyRelease(key, modifiers, physical, null);
    }

    private sealed class ExportPicker : IWorkspacePathPicker
    {
        public required Func<Task<string?>> Reply { get; set; }
        public int Calls { get; private set; }
        public Task<string?> PickResultsExportPathAsync(Window owner, string suggestedName)
        {
            Calls++;
            return Reply();
        }
        public Task<string?> PickFolderAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickFileAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickSavePathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);
    }
}
