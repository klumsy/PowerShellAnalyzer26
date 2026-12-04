using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.Infrastructure;
using PowerShellAnalyzer.PowerShell;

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
    public async Task SearchesUnopenedLiveBranchesAndRevealsTheExactRowInARetainedCapture()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (main, vm) = (shell.Window, shell.ViewModel);
        var runspace = Assert.Single(vm.Runspaces);
        var session = Assert.IsType<PowerShellSession>(runspace.Session);
        var workspace = main.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("HierarchicalResultsTreeGrid")!;
        runspace.IsHierarchicalResultsMode = true;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = """
            $global:storedSearchGetterCalls = 0
            $readings = @(0..75 | ForEach-Object {
                $item = [pscustomobject]@{ State = ('relay-west-{0:000}' -f $_); Signal = $_ - 100 }
                $item | Add-Member ScriptProperty Derived { $global:storedSearchGetterCalls++; 'not a stored value' }
                $item
            })
            [pscustomobject]@{ Station = 'West Pier'; Survey = [ordered]@{ "O'Brien" = $readings }; Status = 'Ready' }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && vm.CanSearchStoredResults && grid.IsEffectivelyVisible &&
            runspace.HierarchicalResultRoots.Count == 1);
        var root = Assert.Single(runspace.HierarchicalResultRoots);
        var placeholder = Assert.Single(root.Children);
        Assert.True(placeholder.IsPlaceholder);
        var before = runspace.LatestExecutionRequestId;
        var reads = session.NativeRunspace.SessionStateProxy.GetVariable("storedSearchGetterCalls");
        Assert.True(grid.Focus());
        Press(main, Key.F, PhysicalKey.F, RawInputModifiers.Control);
        var input = workspace.FindControl<TextBox>("ResultsFindInput")!;
        var count = workspace.FindControl<TextBlock>("ResultsFindCount")!;
        Assert.True(input.IsFocused);
        input.Text = "relay-west-042";
        await UiTestHost.WaitForAsync(() => count.Text == "No matches");
        Click(workspace.FindControl<Button>("ResultsFindStored")!);
        await UiTestHost.WaitForAsync(() => main.OwnedWindows.OfType<ResultsSnapshotWindow>().Any());
        var viewer = Assert.Single(main.OwnedWindows.OfType<ResultsSnapshotWindow>());
        var captureGrid = viewer.FindControl<TreeDataGrid>("SnapshotGrid")!;
        var tree = Assert.IsType<HierarchicalTreeDataGridSource<ResultSnapshotNode>>(captureGrid.Source);
        var find = viewer.FindControl<TextBox>("SnapshotSearchInput")!;
        var status = viewer.FindControl<TextBlock>("SnapshotSearchStatus")!;
        var heading = viewer.FindControl<TextBlock>("SnapshotSelection")!;
        Assert.Equal("relay-west-042", find.Text);
        await UiTestHost.WaitForAsync(() => find.IsFocused && status.Text == "1 match");
        var exactIndex = new IndexPath(0, 1, 0, 42, 0);
        Assert.Equal(-1, tree.Rows.ModelIndexToRowIndex(exactIndex));
        Press(viewer, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => tree.RowSelection!.SelectedIndex == exactIndex &&
            captureGrid.TryGetRow(tree.Rows.ModelIndexToRowIndex(exactIndex)) is { });
        const string path = "Output[0].Survey['O''Brien'][42].State";
        Assert.StartsWith(path, heading.Text, StringComparison.Ordinal);
        Assert.Equal("relay-west-042", viewer.FindControl<TextBox>("SnapshotValue")!.Text);
        Assert.True(find.IsFocused);
        Click(viewer.FindControl<Button>("SnapshotCopyPath")!);
        Assert.Equal(path, await viewer.Clipboard!.TryGetTextAsync());
        Assert.Same(placeholder, Assert.Single(root.Children));
        Assert.Equal(before, runspace.LatestExecutionRequestId);
        Assert.Equal(reads, session.NativeRunspace.SessionStateProxy.GetVariable("storedSearchGetterCalls"));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(viewer, "results-stored-branch-search.png", shell.ContentRoot)));
        viewer.Width = viewer.MinWidth;
        await UiTestHost.WaitForAsync(() => viewer.ClientSize.Width <= viewer.MinWidth + 1 && find.Bounds.Width >= 100);

        runspace.CommandText = "'new live run'";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.LatestExecutionRequestId != before);
        var scope = viewer.FindControl<ComboBox>("SnapshotSearchField")!;
        scope.SelectedIndex = 1;
        find.Text = "[43].signal";
        await UiTestHost.WaitForAsync(() => status.Text == "1 match");
        Click(viewer.FindControl<Button>("SnapshotFindNext")!);
        Assert.Equal("-57", viewer.FindControl<TextBox>("SnapshotValue")!.Text);
        Assert.StartsWith("Output[0].Survey['O''Brien'][43].Signal", heading.Text, StringComparison.Ordinal);
        viewer.Close();
    }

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
            Press(viewer, Key.F, PhysicalKey.F, RawInputModifiers.Control);
            var find = viewer.FindControl<TextBox>("SnapshotSearchInput")!;
            Assert.True(find.IsFocused);
            viewer.FindControl<ComboBox>("SnapshotSearchField")!.SelectedIndex = 2;
            find.Text = "North Ridge";
            await UiTestHost.WaitForAsync(() => viewer.FindControl<TextBlock>("SnapshotSearchStatus")!.Text == "1 match");
            Press(viewer, Key.F3, PhysicalKey.F3);
            Assert.Equal("North Ridge", value.Text);
            Assert.StartsWith("Output[0].Station", heading.Text, StringComparison.Ordinal);
            Press(viewer, Key.Escape, PhysicalKey.Escape);
            Assert.False(find.IsEffectivelyVisible);
            Assert.True(viewer.IsVisible);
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

    [AvaloniaFact]
    public async Task ComparesTwoRealExportsAfterRelaunchUsingTypedKeysAndNestedFields()
    {
        var folder = Directory.CreateTempSubdirectory("psa-results-snapshot-compare-");
        try
        {
            var beforePath = Path.Combine(folder.FullName, "survey-before.psa-results.json");
            var afterPath = Path.Combine(folder.FullName, "survey-after.psa-results.json");
            var savePath = beforePath;
            var openPath = beforePath;
            var openedFrom = new List<Window>();
            var picker = new SnapshotPicker
            {
                SelectSave = () => Task.FromResult<string?>(savePath),
                SelectOpen = owner =>
                {
                    openedFrom.Add(owner);
                    return Task.FromResult<string?>(openPath);
                }
            };
            await using (var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker))
            {
                await SaveAsync(shell.ViewModel, """
                    [pscustomobject]@{ Station = 'Ridge'; Survey = [ordered]@{ Readings = @(18, 24); State = 'Scheduled'; LegacyBand = 'VHF' }; Calibration = [object]::new() }
                    [pscustomobject]@{ Station = 'Harbor'; Survey = [ordered]@{ Readings = @(20); State = 'Ready' } }
                    [pscustomobject]@{ Station = 'Retired'; Survey = [ordered]@{ Readings = @(7); State = 'Closed' } }
                    """);
                savePath = afterPath;
                await SaveAsync(shell.ViewModel, """
                    [pscustomobject]@{ Station = 'Harbor'; Survey = [ordered]@{ State = 'Ready'; Readings = @(20) } }
                    [pscustomobject]@{ Station = 'Ridge'; Survey = [ordered]@{ State = 'Ready'; Readings = @(18, 31); Channel = 'UHF-04' }; Calibration = [object]::new() }
                    [pscustomobject]@{ Station = 'Orchard'; Survey = [ordered]@{ Readings = @(9); State = 'New' } }
                    """);
            }

            await using var reopened = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
            var main = reopened.Window;
            var runspace = Assert.Single(reopened.ViewModel.Runspaces);
            var initial = runspace.LatestExecutionRequestId;
            runspace.CommandText = "# unsent draft";
            main.FindControl<MenuItem>("OpenResultsSnapshotMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await UiTestHost.WaitForAsync(() => main.OwnedWindows.OfType<ResultsSnapshotWindow>().Any(viewer => viewer.IsVisible));
            var viewer = Assert.Single(main.OwnedWindows.OfType<ResultsSnapshotWindow>());
            var compare = viewer.FindControl<Button>("SnapshotCompare")!;
            await UiTestHost.WaitForAsync(() => compare.Bounds.Width > 0);
            openPath = Path.Combine(folder.FullName, "missing.psa-results.json");
            Click(compare);
            var notice = viewer.FindControl<TextBlock>("SnapshotCompareNotice")!;
            await UiTestHost.WaitForAsync(() => notice.IsVisible && compare.IsEffectivelyEnabled);
            Assert.Contains("Could not compare", notice.Text, StringComparison.Ordinal);
            Assert.Empty(viewer.OwnedWindows);

            openPath = afterPath;
            Click(compare);
            await UiTestHost.WaitForAsync(() => viewer.OwnedWindows.OfType<OutputHistoryComparisonWindow>().Any(dialog => dialog.IsVisible));
            var dialog = Assert.Single(viewer.OwnedWindows.OfType<OutputHistoryComparisonWindow>());
            dialog.Height = 675;
            var view = Assert.IsType<OutputHistoryComparisonViewModel>(dialog.DataContext);
            Assert.Equal("Compare Results Snapshots", dialog.Title);
            Assert.Equal(Path.GetFileName(beforePath), view.Baseline!.Label);
            Assert.Equal(Path.GetFileName(afterPath), view.Current!.Label);
            await UiTestHost.WaitForAsync(() => view.CanChooseMatch && view.Rows.Count == 3);
            dialog.FindControl<ComboBox>("CompareMatchPicker")!.SelectedItem =
                Assert.Single(view.MatchChoices, option => option.PropertyName == "Station");
            await UiTestHost.WaitForAsync(() => view.Rows.Any(row => row.IsAdded) && view.Rows.Any(row => row.IsRemoved));
            var ridge = Assert.Single(view.Rows, row => row.IsChanged);
            var grid = dialog.FindControl<DataGrid>("CompareRows")!;
            grid.SelectedItem = ridge;
            await UiTestHost.WaitForAsync(() => ReferenceEquals(view.SelectedRow, ridge) && view.SelectedFields.Count == 5);
            const string readingPath = "$.Survey[\"Readings\"][1]";
            var reading = Assert.Single(view.SelectedFields, detail => detail.Name == readingPath);
            Assert.Equal(("24", "31"), (reading.BeforeText, reading.AfterText));
            Assert.Contains(view.SelectedFields, field => field.Name == "$.Survey[\"Channel\"]" &&
                field.Difference == CapturedOutputComparison.Status.Added && field.AfterText == "UHF-04");
            Assert.Contains(view.SelectedFields, field => field.Name == "$.Survey[\"LegacyBand\"]" &&
                field.Difference == CapturedOutputComparison.Status.Removed && field.BeforeText == "VHF");
            Assert.Contains(view.SelectedFields, field => field.Name == "$.Calibration" &&
                field.Difference == CapturedOutputComparison.Status.Unavailable);
            Assert.Contains("Partial snapshot", view.Coverage);
            Assert.DoesNotContain(view.Rows, row => row.Identity == "Harbor  [String]");
            Assert.Equal(("#1", "#2"), (ridge.BeforeRow, ridge.AfterRow));
            await UiTestHost.WaitForAsync(() => dialog.ClientSize.Height >= 650);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "results-snapshot-branch-coverage.png", reopened.ContentRoot)));

            var currentRowButton = dialog.FindControl<Button>("CompareInspectCurrent")!;
            await UiTestHost.WaitForAsync(() => currentRowButton.IsEnabled);
            Click(currentRowButton);
            var capturedRow = Assert.Single(dialog.OwnedWindows.OfType<ResultsSnapshotWindow>());
            var capturedGrid = capturedRow.FindControl<TreeDataGrid>("SnapshotGrid")!;
            var selection = ((HierarchicalTreeDataGridSource<ResultSnapshotNode>)capturedGrid.Source!).RowSelection!;
            await UiTestHost.WaitForAsync(() => capturedGrid.IsKeyboardFocusWithin);
            Assert.Equal(new IndexPath(1), selection.SelectedIndex);
            Assert.Contains(selection.SelectedItem!.Children, node => node.Name == "Station" && node.Text == "Ridge");
            Assert.False(capturedRow.FindControl<Button>("SnapshotCompare")!.IsVisible);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(capturedRow, "results-comparison-current-capture.png", reopened.ContentRoot)));
            capturedRow.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await UiTestHost.WaitForAsync(() => !capturedRow.IsVisible && currentRowButton.IsFocused);
            Assert.Same(ridge, view.SelectedRow);

            dialog.FindControl<DataGrid>("CompareFields")!.SelectedItem = reading;
            var valuesButton = dialog.FindControl<Button>("CompareViewFieldValues")!;
            await UiTestHost.WaitForAsync(() => valuesButton.IsEnabled);
            Click(valuesButton);
            var valueViewer = Assert.Single(dialog.OwnedWindows.OfType<ComparedFieldValuesWindow>());
            Assert.Equal(readingPath, valueViewer.FindControl<TextBox>("ComparedFieldPath")!.Text);
            Assert.Equal("24", valueViewer.FindControl<TextBox>("ComparedFieldBaselineValue")!.Text);
            Assert.Equal("31", valueViewer.FindControl<TextBox>("ComparedFieldCurrentValue")!.Text);
            await VerifyLocatorAsync("ComparedFieldRevealBaseline", new IndexPath(0, 1, 0, 1), "24");
            await VerifyLocatorAsync("ComparedFieldRevealCurrent", new IndexPath(1, 1, 1, 1), "31");
            valueViewer.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await UiTestHost.WaitForAsync(() => !valueViewer.IsVisible && valuesButton.IsFocused);

            async Task VerifyLocatorAsync(string button, IndexPath index, string value)
            {
                var reveal = valueViewer.FindControl<Button>(button)!;
                await UiTestHost.WaitForAsync(() => reveal.IsVisible && reveal.Bounds.Width > 0);
                Click(reveal);
                var fieldCapture = Assert.Single(valueViewer.OwnedWindows.OfType<ResultsSnapshotWindow>());
                var fieldGrid = fieldCapture.FindControl<TreeDataGrid>("SnapshotGrid")!;
                var fieldSelection = Assert.IsType<HierarchicalTreeDataGridSource<ResultSnapshotNode>>(fieldGrid.Source).RowSelection!;
                await UiTestHost.WaitForAsync(() => fieldGrid.IsKeyboardFocusWithin);
                Assert.Equal(index, fieldSelection.SelectedIndex);
                Assert.Equal(value, fieldCapture.FindControl<TextBox>("SnapshotValue")!.Text);
                if (value == "31")
                    await UiTestHost.CaptureAsync(fieldCapture, "results-comparison-current-field.png", reopened.ContentRoot);
                fieldCapture.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                await UiTestHost.WaitForAsync(() => !fieldCapture.IsVisible && reveal.IsFocused);
            }

            Click(dialog.FindControl<CheckBox>("CompareShowSame")!);
            await UiTestHost.WaitForAsync(() => view.Rows.Any(row => row.Identity == "Harbor  [String]") && view.SelectedFields.Count > 5);
            Click(dialog.FindControl<Button>("CompareSwap")!);
            await UiTestHost.WaitForAsync(() => view.Rows.Any(row => row.IsRemoved && row.Identity == "Orchard  [String]"));
            Assert.Equal([main, viewer, viewer], openedFrom);
            Assert.Empty(runspace.ResultRows);
            Assert.Equal(initial, runspace.LatestExecutionRequestId);
            Assert.Equal("# unsent draft", runspace.CommandText);
            dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await UiTestHost.WaitForAsync(() => viewer.IsVisible && compare.IsFocused);
            viewer.Close();

            static async Task SaveAsync(MainWindowViewModel model, string source)
            {
                var runspace = model.SelectedRunspace!;
                runspace.CommandText = source;
                await model.RunCommandCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 3);
                await model.SaveResultsSnapshotCommand.ExecuteAsync(null);
                Assert.StartsWith("Saved 3 of 3 outputs", model.StatusText);
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task ComparesWithASavedBaselineUsingTheExactRunCapturedBeforeThePicker()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("psa-results-live-compare-");
        try
        {
            var baselinePath = Path.Combine(folder.FullName, "harbor-baseline.psa-results.json");
            var choice = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var openRequested = false;
            var picker = new SnapshotPicker
            {
                SelectSave = () => Task.FromResult<string?>(baselinePath),
                SelectOpen = _ =>
                {
                    openRequested = true;
                    return choice.Task;
                }
            };
            await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
            var (window, vm) = (shell.Window, shell.ViewModel);
            var runspace = Assert.Single(vm.Runspaces);
            var action = window.FindControl<MenuItem>("CompareSavedBaselineMenuItem")!;
            Assert.False(action.IsEnabled);
            await SubmitAsync(vm, """
                [pscustomobject]@{ StationId = 'North Beacon'; Survey = [ordered]@{ Samples = @(17, 24); State = 'Scheduled' } }
                [pscustomobject]@{ StationId = 'Harbor Light'; Survey = [ordered]@{ Samples = @(20); State = 'Ready' } }
                [pscustomobject]@{ StationId = 'West Pier'; Survey = [ordered]@{ Samples = @(7); State = 'Closed' } }
                """);
            await vm.SaveResultsSnapshotCommand.ExecuteAsync(null);
            var baselineBytes = await File.ReadAllBytesAsync(baselinePath, token);

            await SubmitAsync(vm, """
                [pscustomobject]@{ StationId = 'Harbor Light'; Survey = [ordered]@{ Samples = @(20); State = 'Ready' } }
                [pscustomobject]@{ StationId = 'North Beacon'; Survey = [ordered]@{ Samples = @(17, 31); State = 'Ready' } }
                [pscustomobject]@{ StationId = 'Orchard Buoy'; Survey = [ordered]@{ Samples = @(9); State = 'New' } }
                """);
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
            await UiTestHost.WaitForAsync(() => action.IsEnabled);
            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await UiTestHost.WaitForAsync(() => openRequested);
            var chosenRun = runspace.LatestExecutionRequestId;

            await SubmitAsync(vm, "'The REPL can keep working'");
            var laterRun = runspace.LatestExecutionRequestId;
            Assert.NotEqual(chosenRun, laterRun);
            runspace.CommandText = "# unsent draft";
            choice.SetResult(baselinePath);
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<OutputHistoryComparisonWindow>().Any(item => item.IsVisible));
            var comparison = Assert.Single(window.OwnedWindows.OfType<OutputHistoryComparisonWindow>());
            var view = Assert.IsType<OutputHistoryComparisonViewModel>(comparison.DataContext);
            await UiTestHost.WaitForAsync(() => view.CanChooseMatch);
            comparison.FindControl<ComboBox>("CompareMatchPicker")!.SelectedItem =
                Assert.Single(view.MatchChoices, option => option.PropertyName == "StationId");
            await UiTestHost.WaitForAsync(() => view.Rows.Any(row => row.IsAdded && row.Identity == "Orchard Buoy  [String]"));
            Assert.Equal("Compare Results with Saved Baseline", comparison.Title);
            Assert.Equal(Path.GetFileName(baselinePath), view.Baseline!.Label);
            Assert.Equal($"Captured: {runspace.Name}", view.Current!.Label);
            var beacon = Assert.Single(view.Rows, row => row.IsChanged);
            comparison.FindControl<DataGrid>("CompareRows")!.SelectedItem = beacon;
            await UiTestHost.WaitForAsync(() => view.SelectedFields.Any(field => field.Name == "$.Survey[\"Samples\"][1]"));
            Assert.Equal(("#1", "#2"), (beacon.BeforeRow, beacon.AfterRow));
            Assert.Contains(view.SelectedFields, field => field.BeforeText == "24" && field.AfterText == "31");
            Assert.Single(view.Rows, row => row.IsRemoved && row.Identity == "West Pier  [String]");
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(comparison, "results-live-saved-baseline.png", shell.ContentRoot)));

            var currentRowButton = comparison.FindControl<Button>("CompareInspectCurrent")!;
            await UiTestHost.WaitForAsync(() => currentRowButton.IsEnabled && currentRowButton.Bounds.Width > 0);
            currentRowButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var captured = Assert.Single(comparison.OwnedWindows.OfType<ResultsSnapshotWindow>());
            var capturedGrid = captured.FindControl<TreeDataGrid>("SnapshotGrid")!;
            var source = Assert.IsType<HierarchicalTreeDataGridSource<ResultSnapshotNode>>(capturedGrid.Source);
            Assert.Equal(new IndexPath(1), source.RowSelection!.SelectedIndex);
            Assert.Contains(source.RowSelection.SelectedItem!.Children, node => node.Name == "StationId" && node.Text == "North Beacon");
            captured.Close();
            await UiTestHost.WaitForAsync(() => currentRowButton.IsFocused);

            Assert.Equal(baselineBytes, await File.ReadAllBytesAsync(baselinePath, token));
            Assert.Single(folder.EnumerateFiles());
            Assert.Equal(laterRun, runspace.LatestExecutionRequestId);
            Assert.Single(runspace.ResultRows);
            Assert.Equal("# unsent draft", runspace.CommandText);
            comparison.Close();
        }
        finally { folder.Delete(recursive: true); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavedViewerDoesNotReportUnobservedRowsAsRemovedAfterAnErrorOrStop(bool stopAtPrompt)
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("psa-results-live-incomplete-");
        try
        {
            var baselinePath = Path.Combine(folder.FullName, "baseline.psa-results.json");
            var partialPath = Path.Combine(folder.FullName, "partial.psa-results.json");
            var savePath = baselinePath;
            var openCount = 0;
            var picker = new SnapshotPicker
            {
                SelectSave = () => Task.FromResult<string?>(savePath),
                SelectOpen = _ =>
                {
                    openCount++;
                    return Task.FromResult<string?>(baselinePath);
                }
            };
            await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
            var (window, vm) = (shell.Window, shell.ViewModel);
            var first = Assert.Single(vm.Runspaces);
            await SubmitAsync(vm, """
                [pscustomobject]@{ StationId = 'Ridge'; Reading = 18 }
                [pscustomobject]@{ StationId = 'Harbor'; Reading = 20 }
                """);
            await vm.SaveResultsSnapshotCommand.ExecuteAsync(null);

            window.FindControl<MenuItem>("OpenResultsSnapshotMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<ResultsSnapshotWindow>().Any(item => item.IsVisible));
            var baseline = Assert.Single(window.OwnedWindows.OfType<ResultsSnapshotWindow>());
            var live = baseline.FindControl<Button>("SnapshotCompareLive")!;
            Assert.True(live.IsVisible);
            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var active = vm.SelectedRunspace!;
            Assert.NotSame(first, active);
            await UiTestHost.WaitForAsync(() => !live.IsEnabled);

            const string row = "[pscustomobject]@{ StationId = 'Ridge'; Reading = 31 }";
            if (stopAtPrompt)
            {
                active.CommandText = row + "\n$null = Read-Host 'Verify the remaining station'";
                var running = vm.RunCommandCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => active.PendingHostPrompt is not null && active.ResultRows.Count == 1);
                Assert.False(live.IsEnabled);
                await vm.StopCommand.ExecuteAsync(null);
                await running;
            }
            else
                await SubmitAsync(vm, row + "\nthrow 'The survey ended before checking Harbor'");
            await UiTestHost.WaitForAsync(() => live.IsEnabled && live.Bounds.Width > 0);
            var execution = active.LatestExecutionRequestId;
            savePath = partialPath;
            await vm.SaveResultsSnapshotCommand.ExecuteAsync(null);
            var saved = await new JsonResultsSnapshotStore().ReadAsync(partialPath, token);
            Assert.True(saved.OutputIncomplete);
            Assert.False(saved.HasOmissions);

            Click(live);
            await UiTestHost.WaitForAsync(() => baseline.OwnedWindows.OfType<OutputHistoryComparisonWindow>().Any(item => item.IsVisible));
            var comparison = Assert.Single(baseline.OwnedWindows.OfType<OutputHistoryComparisonWindow>());
            var view = Assert.IsType<OutputHistoryComparisonViewModel>(comparison.DataContext);
            await UiTestHost.WaitForAsync(() => view.CanChooseMatch);
            comparison.FindControl<ComboBox>("CompareMatchPicker")!.SelectedItem =
                Assert.Single(view.MatchChoices, option => option.PropertyName == "StationId");
            await UiTestHost.WaitForAsync(() => view.Rows.Any(row => row.Identity == "Harbor  [String]"));
            Assert.Equal($"Captured: {active.Name}", view.Current!.Label);
            Assert.Contains("Incomplete pipeline", view.Coverage);
            Assert.Single(view.Rows, row => row.IsUnavailable && row.Identity == "Harbor  [String]");
            Assert.Single(view.Rows, row => row.IsChanged && row.Identity == "Ridge  [String]");
            Assert.DoesNotContain(view.Rows, row => row.IsRemoved);
            Assert.Equal(1, openCount);
            Assert.Equal(execution, active.LatestExecutionRequestId);
            Assert.Equal(2, first.ResultRows.Count);
            comparison.Close();
            baseline.Close();
        }
        finally { folder.Delete(recursive: true); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyRunCanCompareAndOnlySuccessfulCompletionProvesRemoval(bool stopBeforeOutput)
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("psa-results-live-empty-");
        try
        {
            var path = Path.Combine(folder.FullName, "stations.psa-results.json");
            var picker = new SnapshotPicker { OpenPath = path, SelectSave = () => Task.FromResult<string?>(path) };
            await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
            var (window, vm) = (shell.Window, shell.ViewModel);
            await SubmitAsync(vm, "[pscustomobject]@{ StationId = 'Ridge'; Reading = 18 }");
            await vm.SaveResultsSnapshotCommand.ExecuteAsync(null);

            var runspace = vm.SelectedRunspace!;
            runspace.CommandText = stopBeforeOutput ? "$null = Read-Host 'Start survey'" : "1..10 | Where-Object { $false }";
            var running = vm.RunCommandCommand.ExecuteAsync(null);
            if (stopBeforeOutput)
            {
                await UiTestHost.WaitForAsync(() => runspace.PendingHostPrompt is not null);
                await vm.StopCommand.ExecuteAsync(null);
            }
            await running;
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 0 && vm.CanCompareCurrentResults);
            Assert.False(vm.CanSearchStoredResults);
            Assert.False(vm.SaveResultsSnapshotCommand.CanExecute(null));

            var entry = window.FindControl<MenuItem>("CompareSavedBaselineMenuItem")!;
            Assert.True(entry.IsEnabled);
            entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<OutputHistoryComparisonWindow>().Any(item => item.IsVisible));
            var comparison = Assert.Single(window.OwnedWindows.OfType<OutputHistoryComparisonWindow>());
            var view = Assert.IsType<OutputHistoryComparisonViewModel>(comparison.DataContext);
            await UiTestHost.WaitForAsync(() => view.CanChooseMatch);
            comparison.FindControl<ComboBox>("CompareMatchPicker")!.SelectedItem =
                Assert.Single(view.MatchChoices, option => option.PropertyName == "StationId");
            await UiTestHost.WaitForAsync(() => view.Rows.Any(row => row.Identity == "Ridge  [String]"));
            var missing = Assert.Single(view.Rows);
            Assert.Equal(!stopBeforeOutput, missing.IsRemoved);
            Assert.Equal(stopBeforeOutput, missing.IsUnavailable);
            comparison.Close();
        }
        finally { folder.Delete(recursive: true); }
    }

    private static async Task SubmitAsync(MainWindowViewModel vm, string source)
    {
        var runspace = vm.SelectedRunspace!;
        runspace.CommandText = source;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && vm.CanSearchStoredResults);
    }

    [AvaloniaFact]
    public async Task ClosingSnapshotViewerRetiresAnOutstandingComparisonPicker()
    {
        var reply = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var picker = new SnapshotPicker { SelectOpen = _ => reply.Task };
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var viewer = new ResultsSnapshotWindow("baseline.psa-results.json", new(DateTimeOffset.UtcNow, 1,
            [new("0", "Int32", "1", ResultSnapshotKind.Scalar, [])], false), picker,
            (_, _) =>
            {
                reads++;
                throw new InvalidOperationException("A retired picker must not read the file.");
            });
        viewer.Show(shell.Window);
        var compare = viewer.FindControl<Button>("SnapshotCompare")!;
        await UiTestHost.WaitForAsync(() => compare.Bounds.Width > 0);
        Click(compare);
        Assert.False(compare.IsEnabled);
        viewer.Close();
        reply.SetResult("candidate.psa-results.json");
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await UiTestHost.WaitForAsync(() => !shell.Window.OwnedWindows.Contains(viewer));
        Assert.Equal(0, reads);
        Assert.False(viewer.FindControl<TextBlock>("SnapshotCompareNotice")!.IsVisible);
    }

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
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
        public Func<Window, Task<string?>>? SelectOpen { get; init; }
        public bool SaveRequested { get; private set; }
        public Task<string?> PickFileAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickFolderAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickSavePathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);

        public Task<string?> PickResultsSnapshotPathAsync(Window owner, string? suggestedName)
        {
            if (suggestedName is null)
                return SelectOpen?.Invoke(owner) ?? Task.FromResult(OpenPath);
            Assert.EndsWith(".psa-results.json", suggestedName);
            SaveRequested = true;
            return SelectSave?.Invoke() ?? Task.FromResult<string?>(null);
        }
    }
}
