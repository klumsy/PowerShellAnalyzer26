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
