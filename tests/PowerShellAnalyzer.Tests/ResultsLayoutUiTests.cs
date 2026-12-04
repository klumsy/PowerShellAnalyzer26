using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsLayoutUiTests
{
    private const string First = "[pscustomobject]@{Station='SampleWest';Zone='West';Rate=7;Detail='Source note'}";
    private const string Second = """
        [pscustomobject]@{Station='North';Zone='West';Rate=12;Health='Ready'}
        [pscustomobject]@{Station='Hill';Zone='West';Rate=34;Health='Ready'}
        [pscustomobject]@{Station='East';Zone='East';Rate=55;Health='Held'}
        """;

    [AvaloniaFact]
    public async Task ExplicitFilterOptInReusesExactCriteriaAcrossRunspacesWithoutReplacingRows()
    {
        var folder = Directory.CreateTempSubdirectory("psa-layout-filter-ui-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var path = Path.Combine(folder.FullName, "ready-relays.psa-layout.json");
            var savePath = path;
            var picker = new LayoutPicker { Save = () => Task.FromResult<string?>(savePath), OpenPath = path };
            await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
            var vm = shell.ViewModel;
            var first = Assert.Single(vm.Runspaces);
            await RunAsync(vm, first, """
                [pscustomobject]@{Station='Sample'; Status='Ready'; Rate=1; Score=6; Detail='Internal'; Secret='Not a filter value'}
                [pscustomobject]@{Station='Other'; Status='Ready'; Rate='1'; Score=5; Detail='Public'; Secret='Not a filter value'}
                """);
            var samples = first.CachedResultProjection!.Rows;
            var predicates = new[]
            {
                ResultColumnPredicate.Keep("Rate", ResultFacetKey.Read(samples[0], "Rate")),
                ResultColumnPredicate.Exclude("Score", ResultFacetKey.Read(samples[1], "Score"),
                    new("Score", ResultColumnRange.Parse(ResultRangeKind.Number, "3", "8").Range!)),
                ResultColumnPredicate.Keep("Detail", ResultFacetKey.Read(samples[0], "Detail"))
            };
            Assert.True(await vm.SetGroupedResultFilterAsync(first, "Ready", predicates, static () => true, token, keep: true));
            ClickMenu(shell.Window, "SaveResultsLayoutWithFilterMenuItem");
            var export = await ReviewAsync();
            var include = export.FindControl<CheckBox>("ResultsLayoutIncludeFilter")!;
            var save = export.FindControl<Button>("ResultsLayoutApplyButton")!;
            await UiTestHost.WaitForAsync(() => include.IsVisible && !save.IsEnabled);
            Assert.False(picker.PickingSave);
            include.IsChecked = true;
            await UiTestHost.WaitForAsync(() => save.IsEnabled);
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UiTestHost.WaitForAsync(() => File.Exists(path) && vm.StatusText.Contains("Saved results layout", StringComparison.Ordinal));
            var json = await File.ReadAllTextAsync(path, token);
            Assert.Contains("\"version\": 3", json);
            Assert.Contains("\"query\": \"Ready\"", json);
            Assert.DoesNotContain("Not a filter value", json);
            savePath = Path.Combine(folder.FullName, "layout-only.psa-layout.json");
            ClickMenu(shell.Window, "SaveResultsLayoutMenuItem");
            await UiTestHost.WaitForAsync(() => File.Exists(savePath) && vm.StatusText.Contains("layout-only", StringComparison.Ordinal));
            var plainLayout = await File.ReadAllTextAsync(savePath, token);
            Assert.Contains("\"version\": 1", plainLayout);
            Assert.DoesNotContain("\"filter\"", plainLayout);
            Assert.DoesNotContain("Ready", plainLayout);

            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var second = vm.SelectedRunspace!;
            const string destination = """
                [pscustomobject]@{Station='North'; Status='Ready'; Rate=1; Score=6}
                [pscustomobject]@{Station='East'; Status='Ready'; Rate='1'; Score=6}
                [pscustomobject]@{Station='Hill'; Status='Ready'; Rate=1; Score=5}
                [pscustomobject]@{Station='Bay'; Status='Ready'; Rate=1; Score=9}
                [pscustomobject]@{Station='Ridge'; Status='Held'; Rate=1; Score=4}
                """;
            await RunAsync(vm, second, destination);
            Assert.True(await vm.SetGroupedResultFilterAsync(second, "East", static () => true, token));
            var existing = second.GroupedFilter;
            var values = second.ResultRows.ToArray();
            var execution = second.LatestExecutionRequestId;
            ClickMenu(shell.Window, "ApplyResultsLayoutMenuItem");
            var withoutFilter = await ReviewAsync();
            Assert.NotEqual(true, withoutFilter.FindControl<CheckBox>("ResultsLayoutIncludeFilter")!.IsChecked);
            await ApplyAsync(withoutFilter);
            Assert.Same(existing, second.GroupedFilter);
            Assert.Equal("East", Assert.Single(second.VisibleResultRows)["Station"]);

            ClickMenu(shell.Window, "ApplyResultsLayoutMenuItem");
            var withFilter = await ReviewAsync();
            var view = Assert.IsType<ResultsLayoutReview>(withFilter.DataContext);
            Assert.Contains("1 unavailable", view.FilterSummary);
            Assert.Contains(view.FilterDetails, detail => detail.Contains("Detail", StringComparison.Ordinal) &&
                detail.Contains("unavailable", StringComparison.Ordinal));
            withFilter.FindControl<CheckBox>("ResultsLayoutIncludeFilter")!.IsChecked = true;
            var details = withFilter.FindControl<Expander>("ResultsLayoutFilterDetails")!;
            details.IsExpanded = true;
            var apply = withFilter.FindControl<Button>("ResultsLayoutApplyButton")!;
            await UiTestHost.WaitForAsync(() => view.IncludeFilter && details.Bounds.Height > 80 &&
                withFilter.FindControl<DataGrid>("ResultsLayoutColumns")!.Bounds.Width > 0 && apply.Bounds.Width > 0);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(withFilter, "results-layout-with-filter-review.png", shell.ContentRoot)));
            await ApplyAsync(withFilter);
            await UiTestHost.WaitForAsync(() => second.VisibleResultRows.Count == 1 && second.VisibleResultRows[0]["Station"] == "North");
            Assert.Equal(execution, second.LatestExecutionRequestId);
            Assert.Equal(values, second.ResultRows);
            Assert.True(second.KeepGroupedResultFilter);
            Assert.Equal(["Rate", "Score"], second.GroupedFilter!.Columns.Select(rule => rule.Column));
            Assert.Same(predicates[0], first.GroupedFilter!.Columns[0]);

            await RunAsync(vm, second, destination.Replace("'North'", "'North rerun'", StringComparison.Ordinal));
            Assert.Equal("North rerun", Assert.Single(second.VisibleResultRows)["Station"]);

            async Task<ResultsLayoutReviewWindow> ReviewAsync()
            {
                await UiTestHost.WaitForAsync(() => shell.Window.OwnedWindows.OfType<ResultsLayoutReviewWindow>().Any(window => window.IsVisible));
                return Assert.Single(shell.Window.OwnedWindows.OfType<ResultsLayoutReviewWindow>(), window => window.IsVisible);
            }

            async Task ApplyAsync(ResultsLayoutReviewWindow dialog)
            {
                dialog.FindControl<Button>("ResultsLayoutApplyButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.CanUseResultsLayout);
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task SavesAndReviewsLayoutAcrossResultsWithoutRunningOrReplacingObjects()
    {
        var folder = Directory.CreateTempSubdirectory("psa-results-layout-ui-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var path = Path.Combine(folder.FullName, "relay-survey.psa-layout.json");
            var picker = new LayoutPicker { Save = () => Task.FromResult<string?>(path), OpenPath = path };
            await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
            var vm = shell.ViewModel;
            Assert.False(vm.CanUseResultsLayout);
            var first = Assert.Single(vm.Runspaces);
            await RunAsync(vm, first, First);
            Assert.True(vm.MoveGroupedResultColumn(first, "Station", "Type", after: false));
            vm.SetGroupedResultColumnVisible(first, "Type", visible: false);
            first.GroupedResultsTreeSource!.Columns.SetColumnWidth(0, new GridLength(205));
            first.SetResultGroupingKeys(["Zone", "Detail"]);
            first.SetResultSort([new("Rate", true), new("Station")]);

            ClickMenu(shell.Window, "SaveResultsLayoutMenuItem");
            await UiTestHost.WaitForAsync(() => File.Exists(path) && vm.StatusText.Contains("Saved results layout", StringComparison.Ordinal));
            var json = await File.ReadAllTextAsync(path, token);
            Assert.DoesNotContain("SampleWest", json, StringComparison.Ordinal);
            Assert.DoesNotContain("Source note", json, StringComparison.Ordinal);

            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var second = Assert.IsType<RunspaceTabViewModel>(vm.SelectedRunspace);
            await RunAsync(vm, second, Second);
            Assert.True(await vm.SetGroupedResultFilterAsync(second, "Ready", static () => true, token));
            Assert.True(vm.TryChangeResultMark(second, 2, marked: true));
            var initialSource = second.GroupedResultsTreeSource!;
            Assert.True(vm.TryGetGroupedOutputPath(initialSource, 0, out var north));
            initialSource.Expand(north.Slice(0, north.Count - 1));
            initialSource.RowSelection!.SelectedIndex = north;
            await UiTestHost.WaitForAsync(() => second.SelectedInspectorTarget is not null && second.SelectedResultRow?["Station"] == "North");
            var inspector = second.SelectedInspectorTarget;
            var values = second.ResultRows.ToArray();
            var transcript = second.TranscriptBlocks.ToArray();
            var execution = second.LatestExecutionRequestId;
            var filter = second.GroupedFilter;
            initialSource.Columns.SetColumnWidth(4, new GridLength(178));

            ClickMenu(shell.Window, "ApplyResultsLayoutMenuItem");
            await UiTestHost.WaitForAsync(() => shell.Window.OwnedWindows.OfType<ResultsLayoutReviewWindow>().Any());
            var dialog = Assert.Single(shell.Window.OwnedWindows.OfType<ResultsLayoutReviewWindow>());
            dialog.Width = dialog.MinWidth;
            dialog.Height = dialog.MinHeight;
            var review = Assert.IsType<ResultsLayoutReview>(dialog.DataContext);
            Assert.Equal(second.Name, review.Target);
            Assert.Equal("4 matching / 1 unavailable / 1 kept", review.Summary);
            Assert.Contains(review.Columns, row => row is { Name: "Detail", Unavailable: true });
            Assert.Contains(review.Columns, row => row is { Name: "Health", State: "Keep", Width: "178" });
            Assert.Equal("Zone", review.Grouping);
            Assert.Same(initialSource, second.GroupedResultsTreeSource);
            var grid = dialog.FindControl<DataGrid>("ResultsLayoutColumns")!;
            await UiTestHost.WaitForAsync(() => grid.Bounds.Width > 0 && grid.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.Text == "Unavailable" && text.Bounds.Height > 0));
            foreach (var label in new[] { "Column", "Visibility", "Width", "Action" })
            {
                var header = Assert.Single(grid.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == label && text.Bounds.Width > 0);
                var measure = new TextBlock { Text = label, FontFamily = header.FontFamily, FontSize = header.FontSize };
                measure.Measure(new Avalonia.Size(double.PositiveInfinity, double.PositiveInfinity));
                Assert.True(header.Bounds.Width >= measure.DesiredSize.Width, $"'{label}' is clipped at the minimum width.");
            }
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "results-layout-review-520.png", shell.ContentRoot)));

            dialog.FindControl<Button>("ResultsLayoutApplyButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && !ReferenceEquals(second.GroupedResultsTreeSource, initialSource));
            Assert.Equal(["Station", "Zone", "Rate", "Health"], second.GetDisplayedGroupedResultColumns());
            Assert.Equal(new GridLength(205), second.GroupedResultsTreeSource!.Columns[0].Width);
            Assert.Equal(new GridLength(178), second.GroupedResultsTreeSource.Columns[3].Width);
            Assert.Equal(["Zone"], second.ActiveResultGroupKeys);
            Assert.Equal([new ResultSortCriterion("Rate", true), new("Station")], second.ActiveResultSort);
            Assert.Equal(["Hill", "North"], second.VisibleResultRows.Select(row => row["Station"]));
            Assert.Equal("North", second.SelectedResultRow?["Station"]);
            Assert.Same(inspector, second.SelectedInspectorTarget);
            Assert.Same(filter, second.GroupedFilter);
            Assert.True(second.IsResultMarked(2));
            Assert.Equal(execution, second.LatestExecutionRequestId);
            Assert.Equal(transcript, second.TranscriptBlocks.ToArray());
            Assert.All(second.ResultRows.Select((value, index) => (value, index)), pair => Assert.Same(values[pair.index], pair.value));
            Assert.Equal(["Zone", "Detail"], first.ActiveResultGroupKeys);

            ClickMenu(shell.Window, "ApplyResultsLayoutMenuItem");
            await UiTestHost.WaitForAsync(() => shell.Window.OwnedWindows.OfType<ResultsLayoutReviewWindow>().Any());
            var stale = Assert.Single(shell.Window.OwnedWindows.OfType<ResultsLayoutReviewWindow>());
            second.GroupedResultsTreeSource.Columns.SetColumnWidth(0, new GridLength(248));
            stale.FindControl<Button>("ResultsLayoutApplyButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UiTestHost.WaitForAsync(() => !stale.IsVisible && vm.StatusText.Contains("Nothing was applied", StringComparison.Ordinal));
            Assert.Equal(new GridLength(248), second.GroupedResultsTreeSource.Columns[0].Width);
        }
        finally { folder.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task SwitchingRunspacesDuringSaveAndReturningCannotPublishTheOldLayout()
    {
        var folder = Directory.CreateTempSubdirectory("psa-layout-retired-");
        try
        {
            var file = Path.Combine(folder.FullName, "retired.psa-layout.json");
            var reply = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var picker = new LayoutPicker { Save = () => reply.Task };
            await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
            var vm = shell.ViewModel;
            var first = Assert.Single(vm.Runspaces);
            await RunAsync(vm, first, First);
            var pending = shell.Window.UseResultsLayoutAsync(save: true);
            await UiTestHost.WaitForAsync(() => picker.PickingSave);
            await vm.NewRunspaceCommand.ExecuteAsync(null);
            vm.SelectedRunspace = first;
            reply.SetResult(file);
            await pending;
            Assert.False(File.Exists(file));
        }
        finally { folder.Delete(recursive: true); }
    }

    private static async Task RunAsync(MainWindowViewModel vm, RunspaceTabViewModel runspace, string command)
    {
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = command;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => vm.CanUseResultsLayout);
    }

    private static void ClickMenu(Window owner, string name) =>
        owner.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private sealed class LayoutPicker : IWorkspacePathPicker
    {
        public Func<Task<string?>>? Save { get; init; }
        public string? OpenPath { get; init; }
        public bool PickingSave { get; private set; }
        public Task<string?> PickFolderAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickFileAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickSavePathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);
        public Task<string?> PickResultsLayoutPathAsync(Window owner, bool save)
        {
            if (!save) return Task.FromResult(OpenPath);
            PickingSave = true;
            return Save?.Invoke() ?? Task.FromResult<string?>(null);
        }
    }
}
