using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsSnapshotUiTests
{
    private const string Fixture = """
        $typed = [pscustomobject]@{
            Station = 'North Ridge'
            Survey = [ordered]@{ State = 'Scheduled'; Readings = @(18, 24, 37) }
            Ready = $true
        }
        $typed | Add-Member -MemberType ScriptProperty -Name LiveStatus -Value { throw 'Must not run during snapshot' }
        $typed
        """;

    [AvaloniaFact]
    public async Task SaveFromTheFileMenuAndOpenFromAnEmptyWorkbenchWithNoPipelineReplay()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("psa-results-snapshot-ui-");
        try
        {
            var file = Path.Combine(folder.FullName, "North-Ridge-Survey.psa-results.json");
            var picker = new SnapshotPicker { SelectSave = () => Task.FromResult<string?>(file), OpenPath = file };
            await using (var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker))
            {
                var vm = shell.ViewModel;
                var runspace = Assert.Single(vm.Runspaces);
                Assert.False(vm.SaveResultsSnapshotCommand.CanExecute(null));
                runspace.CommandText = Fixture;
                await vm.RunCommandCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.HierarchicalResultRoots.Count == 1);
                var liveRoot = Assert.Single(runspace.HierarchicalResultRoots);
                Assert.True(Assert.Single(liveRoot.Children).IsPlaceholder);
                var request = runspace.LatestExecutionRequestId;
                var transcript = runspace.TranscriptBlocks.ToArray();
                var fileMenu = shell.Window.FindControl<MenuItem>("FileMenu")!;
                var save = shell.Window.FindControl<MenuItem>("SaveResultsSnapshotMenuItem")!;
                Click(fileMenu);
                await UiTestHost.WaitForAsync(() => save.IsEffectivelyVisible && save.Bounds.Width > 0 && save.IsEffectivelyEnabled);
                Click(save);
                await UiTestHost.WaitForAsync(() => File.Exists(file) && !vm.SaveResultsSnapshotCommand.IsRunning);
                Assert.Equal(request, runspace.LatestExecutionRequestId);
                Assert.Equal(transcript, runspace.TranscriptBlocks);
                Assert.True(Assert.Single(liveRoot.Children).IsPlaceholder);
                Assert.Contains("Some data could not be captured", vm.StatusText, StringComparison.Ordinal);
                Assert.DoesNotContain("Must not run during snapshot", await File.ReadAllTextAsync(file, token), StringComparison.Ordinal);
            }

            await using var reopened = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
            var fresh = Assert.Single(reopened.ViewModel.Runspaces);
            var before = fresh.LatestExecutionRequestId;
            var window = reopened.Window;
            window.FindControl<MenuItem>("OpenResultsSnapshotMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<ResultsSnapshotWindow>().Any());
            var viewer = Assert.Single(window.OwnedWindows.OfType<ResultsSnapshotWindow>());
            var grid = viewer.FindControl<TreeDataGrid>("SnapshotGrid")!;
            var tree = Assert.IsType<HierarchicalTreeDataGridSource<ResultSnapshotNode>>(grid.Source);
            var data = Assert.Single(tree.Items);
            Assert.Equal("North Ridge", Assert.Single(data.Children, node => node.Name == "Station").Text);
            Assert.Equal(ResultSnapshotKind.Deferred, Assert.Single(data.Children, node => node.Name == "LiveStatus").Kind);
            tree.Expand(new IndexPath(0, 1));
            tree.Expand(new IndexPath(0, 1, 1));
            tree.RowSelection!.SelectedIndex = new IndexPath(0, 1, 1, 2);
            var value = viewer.FindControl<TextBox>("SnapshotValue")!;
            Assert.Equal("37", value.Text);
            Assert.True(value.IsReadOnly);
            Assert.True(viewer.FindControl<TextBlock>("SnapshotNotice")!.IsVisible);
            Assert.Empty(fresh.ResultRows);
            Assert.Equal(before, fresh.LatestExecutionRequestId);
            var heading = viewer.FindControl<TextBlock>("SnapshotSelection")!;
            await UiTestHost.WaitForAsync(() => heading.Bounds.Height > 0 && value.Bounds.Height > 0);
            var headingBottom = heading.TranslatePoint(new Point(0, heading.Bounds.Height), viewer)!.Value;
            var valueTop = value.TranslatePoint(default, viewer)!.Value;
            Assert.True(valueTop.Y >= headingBottom.Y);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(viewer, "results-snapshot-reopened.png", reopened.ContentRoot)));
            viewer.Close();
        }
        finally { folder.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task SwitchingRunspacesWhileChoosingADestinationRetiresTheExactCapture()
    {
        var folder = Directory.CreateTempSubdirectory("psa-results-snapshot-stale-");
        try
        {
            var file = Path.Combine(folder.FullName, "stale.psa-results.json");
            var reply = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var picker = new SnapshotPicker { SelectSave = () => reply.Task };
            await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
            var vm = shell.ViewModel;
            var original = Assert.Single(vm.Runspaces);
            original.CommandText = "'initial results'";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => vm.SaveResultsSnapshotCommand.CanExecute(null));
            var request = vm.SaveResultsSnapshotCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => picker.SaveRequested);
            await vm.NewRunspaceCommand.ExecuteAsync(null);
            vm.SelectedRunspace = original;
            reply.SetResult(file);
            await request;
            Assert.False(File.Exists(file));
        }
        finally { folder.Delete(recursive: true); }
    }

    private static void Click(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var position = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseDown(position, MouseButton.Left);
        top.MouseUp(position, MouseButton.Left);
    }

    private sealed class SnapshotPicker : IWorkspacePathPicker
    {
        public Func<Task<string?>>? SelectSave { get; init; }
        public string? OpenPath { get; init; }
        public bool SaveRequested { get; private set; }
        public Task<string?> PickFileAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickFolderAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickSavePathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);

        public Task<string?> PickResultsSnapshotPathAsync(Window owner, string? suggestedName)
        {
            if (suggestedName is null)
                return Task.FromResult(OpenPath);
            Assert.EndsWith(".psa-results.json", suggestedName);
            SaveRequested = true;
            return SelectSave?.Invoke() ?? Task.FromResult<string?>(null);
        }
    }
}
