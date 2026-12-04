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

public sealed class GroupedResultFilterUiTests
{
    [AvaloniaFact]
    public async Task KeptFilterUsesOnlyNewCapturesAndCanBeClearedAfterAnEmptyRun()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = window.MinWidth;
        window.Height = 770;
        var first = Assert.Single(vm.Runspaces);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var (button, flyout, input, apply, clear) = Controls(workspace);
        var keep = workspace.FindControl<CheckBox>("ResultFilterKeep")!;
        var status = workspace.FindControl<TextBlock>("ResultFilterStatus")!;
        await PopulateAsync(shell, first);
        var initial = first.CachedResultProjection!;
        var reading = ResultFacetKey.Read(initial.Rows[0], "Reading");
        Assert.True(await vm.SetGroupedResultFilterAsync(first, "", [ResultColumnPredicate.Keep("Reading", reading)],
            () => true, TestContext.Current.CancellationToken));
        await OpenFilterAsync(button, flyout, input);
        input.Text = "Harbor";
        Assert.False(keep.IsChecked);
        Click(keep);
        Assert.True(keep.IsChecked);
        Assert.False(first.KeepGroupedResultFilter);
        Click(apply);
        await UiTestHost.WaitForAsync(() => first.KeepGroupedResultFilter && !flyout.IsOpen);
        var previous = first.GroupedFilter;
        var originalHistory = first.ResultHistory;

        await RunAsync(first, """
            [pscustomobject]@{ Name='Harbor North'; Reading=42 }
            [pscustomobject]@{ Name='Harbor text'; Reading='42' }
            [pscustomobject]@{ Name='Other'; Reading=42 }
            """, 3);
        Assert.NotSame(originalHistory, first.ResultHistory);
        Assert.NotSame(previous, first.GroupedFilter);
        Assert.Equal("Harbor North", Assert.Single(first.VisibleResultRows)["Name"]);
        Assert.Equal(3, first.HierarchicalResultRoots.Count);
        Assert.Contains("Filter kept.", first.GroupedResultSummaryText);

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var peer = Assert.IsType<RunspaceTabViewModel>(vm.SelectedRunspace);
        await PopulateAsync(shell, peer);
        Assert.False(peer.HasGroupedResultFilter);
        vm.SelectedRunspace = first;
        await RunAsync(first, "[pscustomobject]@{ Name='Harbor without a reading' }", 1);
        Assert.Empty(first.VisibleResultRows);
        await OpenFilterAsync(button, flyout, input);
        Assert.Equal("Harbor", input.Text);
        Assert.True(keep.IsChecked);
        Assert.Contains("Columns not captured: Reading", status.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-filter-kept-across-runs.png", shell.ContentRoot)));
        Click(keep);
        Assert.True(apply.IsEnabled);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen);
        Assert.True(first.KeepGroupedResultFilter);

        await OpenFilterAsync(button, flyout, input);
        Click(workspace.FindControl<Button>("ResultColumnFiltersButton")!);
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<ResultColumnFiltersWindow>().Any(dialog => dialog.IsVisible));
        var editor = window.OwnedWindows.OfType<ResultColumnFiltersWindow>().Single(dialog => dialog.IsVisible);
        var facet = Assert.IsType<ResultColumnFiltersViewModel>(editor.DataContext);
        Assert.Equal("Reading (not captured)", facet.SelectedColumn!.Label);
        Assert.True(facet.CanResetColumn);
        Assert.False(facet.CanSelectValues);
        Click(editor.FindControl<Button>("FacetResetColumn")!);
        Click(editor.FindControl<Button>("FacetApply")!);
        await UiTestHost.WaitForAsync(() => !editor.IsVisible && first.VisibleResultRows.Count == 1);
        Assert.True(first.KeepGroupedResultFilter);
        Assert.Empty(first.GroupedFilter!.Columns);
        Assert.Equal("Harbor", first.GroupedFilter.Query);

        await RunAsync(first, "if ($false) { [pscustomobject]@{ Name='Nothing' } }", 0);
        Assert.True(first.KeepGroupedResultFilter);
        await OpenFilterAsync(button, flyout, input);
        Assert.Contains("No rows in this run", status.Text);
        Assert.False(workspace.FindControl<Button>("ResultColumnFiltersButton")!.IsEnabled);
        Click(clear);
        await UiTestHost.WaitForAsync(() => !first.HasGroupedResultFilter && !flyout.IsOpen);
        Assert.False(first.KeepGroupedResultFilter);
        await PopulateAsync(shell, first);
        Assert.Equal(3, first.VisibleResultRows.Count);

        async Task RunAsync(RunspaceTabViewModel runspace, string command, int rows)
        {
            runspace.CommandText = command;
            await vm.RunCommandCommand.ExecuteAsync(null);
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
            await UiTestHost.WaitForAsync(() => vm.CanEditGroupedResultFilter(runspace) && runspace.ResultRows.Count == rows);
        }
    }

    [AvaloniaFact]
    public async Task RangesStageAcrossHighCardinalityAndDateColumnsInTheCompactDialog()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = 880;
        var runspace = Assert.Single(vm.Runspaces);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var (button, flyout, input, _, clear) = Controls(workspace);
        runspace.CommandText = """
            $start = [datetime]'2026-03-13T23:30:00'
            foreach ($n in 1..540) {
                [pscustomobject]@{ Relay = "Relay $n"; Sector = @('East', 'West')[$n % 2]; Latency = $n; CapturedAt = $start.AddMinutes($n) }
            }
            [pscustomobject]@{ Relay = 'Text reading'; Sector = 'East'; Latency = '520'; CapturedAt = $start.AddMinutes(520) }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        await UiTestHost.WaitForAsync(() => vm.CanFilterGroupedResults(runspace) && runspace.VisibleResultRows.Count == 541);
        runspace.SelectedResultGrouping = "Sector";
        await UiTestHost.WaitForAsync(() => vm.CanFilterGroupedResults(runspace));
        var table = runspace.CachedResultProjection;
        var history = runspace.ResultHistory;
        vm.SetGroupedResultColumnVisible(runspace, "Latency", false);

        await OpenFilterAsync(button, flyout, input);
        Click(workspace.FindControl<Button>("ResultColumnFiltersButton")!);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && window.OwnedWindows.OfType<ResultColumnFiltersWindow>().Any());
        var dialog = Assert.Single(window.OwnedWindows.OfType<ResultColumnFiltersWindow>());
        dialog.Width = dialog.MinWidth;
        dialog.Height = dialog.MinHeight;
        var model = Assert.IsType<ResultColumnFiltersViewModel>(dialog.DataContext);
        var mode = dialog.FindControl<ComboBox>("FacetMode")!;
        var lower = dialog.FindControl<TextBox>("FacetRangeLower")!;
        var upper = dialog.FindControl<TextBox>("FacetRangeUpper")!;
        var apply = dialog.FindControl<Button>("FacetApply")!;
        await SelectColumnAsync("Latency", "Number range");
        Assert.False(model.CanSelectValues);
        Assert.Empty(model.VisibleValues);
        mode.SelectedItem = Assert.Single(model.Modes, choice => choice.Label == "Number range");
        await UiTestHost.WaitForAsync(() => lower.IsEffectivelyVisible && lower.Bounds.Width > 0);
        Assert.True(lower.Focus());
        dialog.KeyTextInput("530");
        Assert.True(upper.Focus());
        dialog.KeyTextInput("525");
        Assert.False(apply.IsEnabled);
        Assert.Contains("minimum", model.RangeError, StringComparison.Ordinal);
        Assert.Equal(541, runspace.VisibleResultRows.Count);

        await SelectColumnAsync("CapturedAt", "Date range");
        mode.SelectedItem = Assert.Single(model.Modes, choice => choice.Label == "Date range");
        lower.Text = "2026-03-14T08:00:00Z";
        upper.Text = "2026-03-14T08:15:00Z";
        Assert.False(model.CanApply);
        await SelectColumnAsync("Latency", "Number range");
        Assert.Equal("530", lower.Text);
        Assert.Equal("525", upper.Text);
        lower.Text = "510";
        upper.Text = "530";
        await UiTestHost.WaitForAsync(() => model.CanApply && apply.IsEnabled && model.ActiveLabel == "2 columns filtered" &&
            mode.SelectedItem is ResultColumnFiltersViewModel.ModeChoice { Label: "Number range" } &&
            mode.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text == "Number range"));
        Assert.Equal(541, runspace.VisibleResultRows.Count);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "results-filter-range-compact.png", shell.ContentRoot)));

        Assert.True(upper.Focus());
        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && runspace.VisibleResultRows.Count == 16);
        Assert.Equal(Enumerable.Range(510, 16), runspace.VisibleResultRows.Select(row => int.Parse(row["Latency"], System.Globalization.CultureInfo.InvariantCulture)).Order());
        Assert.DoesNotContain(runspace.VisibleResultRows, row => row["Relay"] == "Text reading");
        Assert.Same(history, runspace.ResultHistory);
        Assert.Same(table, runspace.CachedResultProjection);
        Assert.DoesNotContain("Latency", runspace.GetDisplayedGroupedResultColumns());
        Assert.Equal("Sector", runspace.SelectedResultGrouping);

        await OpenFilterAsync(button, flyout, input);
        Click(workspace.FindControl<Button>("ResultColumnFiltersButton")!);
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<ResultColumnFiltersWindow>().Any(filter => filter.IsVisible));
        var reopened = window.OwnedWindows.OfType<ResultColumnFiltersWindow>().Single(filter => filter.IsVisible);
        var reopenedModel = Assert.IsType<ResultColumnFiltersViewModel>(reopened.DataContext);
        reopenedModel.SelectedColumn = reopenedModel.Columns.Single(column => column.Label == "Latency");
        var reset = reopened.FindControl<Button>("FacetResetRangeColumn")!;
        await UiTestHost.WaitForAsync(() => reset.IsEffectivelyVisible && reset.IsEnabled && reset.Bounds.Width > 0);
        Assert.Equal("510", reopened.FindControl<TextBox>("FacetRangeLower")!.Text);
        Click(reset);
        Assert.Equal("1 column filtered", reopenedModel.ActiveLabel);
        Click(reopened.FindControl<Button>("FacetApply")!);
        await UiTestHost.WaitForAsync(() => !reopened.IsVisible && runspace.VisibleResultRows.Count == 17);
        Assert.Contains(runspace.VisibleResultRows, row => row["Relay"] == "Text reading");

        await OpenFilterAsync(button, flyout, input);
        Click(clear);
        await UiTestHost.WaitForAsync(() => !runspace.HasGroupedResultFilter && runspace.VisibleResultRows.Count == 541);

        async Task SelectColumnAsync(string name, string expectedMode)
        {
            model.SelectedColumn = Assert.Single(model.Columns, column => column.Label == name);
            await UiTestHost.WaitForAsync(() => model.CanChangeMode && model.Modes.Any(choice => choice.Label == expectedMode));
        }
    }

    [AvaloniaFact]
    public async Task ColumnsStageTypedChoicesWithCountsAndCombineWithTheExistingTextFilter()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = window.MinWidth;
        var runspace = Assert.Single(vm.Runspaces);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var (button, flyout, input, textApply, clear) = Controls(workspace);
        var columnFilters = workspace.FindControl<Button>("ResultColumnFiltersButton")!;
        runspace.CommandText = """
            [pscustomobject]@{ Name='Harbor'; Sector='North'; Status='Ready'; Signal=1 }
            [pscustomobject]@{ Name='Harbor text'; Sector='North'; Status='Ready'; Signal='1' }
            [pscustomobject]@{ Name='Harbor spare'; Sector='South'; Status='Hold'; Signal=1 }
            [pscustomobject]@{ Name='Ridge'; Sector='South'; Status='Ready'; Signal=1 }
            [pscustomobject]@{ Name='Cliff'; Sector='North'; Status='Ready' }
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        await UiTestHost.WaitForAsync(() => vm.CanFilterGroupedResults(runspace) && runspace.VisibleResultRows.Count == 5);
        runspace.SelectedResultGrouping = "Sector";
        var history = runspace.ResultHistory;
        var projection = runspace.CachedResultProjection!;
        var hierarchy = runspace.HierarchicalResultRoots.ToArray();
        vm.SetGroupedResultColumnVisible(runspace, "Signal", false);

        await OpenFilterAsync(button, flyout, input);
        var dialog = await OpenColumnsAsync();
        dialog.Width = dialog.MinWidth;
        dialog.Height = dialog.MinHeight;
        var model = Assert.IsType<ResultColumnFiltersViewModel>(dialog.DataContext);
        await SelectColumnAsync(model, "Signal");
        Assert.Equal(3, Assert.Single(model.VisibleValues, value => value.Kind == "number").Count);
        Assert.Equal(1, Assert.Single(model.VisibleValues, value => value.Kind == "text").Count);
        Assert.Equal(1, Assert.Single(model.VisibleValues, value => value.Kind == "Missing").Count);
        var search = dialog.FindControl<TextBox>("FacetSearch")!;
        await UiTestHost.WaitForAsync(() => search.IsEnabled && search.Bounds.Width > 0);
        Assert.True(search.Focus());
        dialog.KeyTextInput("text");
        var values = dialog.FindControl<ListBox>("FacetValues")!;
        await UiTestHost.WaitForAsync(() => values.Items.Count == 1);
        dialog.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        dialog.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        await UiTestHost.WaitForAsync(() => values.IsKeyboardFocusWithin);
        dialog.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        dialog.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        Assert.False(Assert.Single(model.VisibleValues).IsChecked);
        search.Text = "Missing";
        Click(dialog.FindControl<Button>("FacetClearShown")!);
        Assert.False(Assert.Single(model.VisibleValues).IsChecked);
        await SelectColumnAsync(model, "Status");
        Assert.True(Assert.Single(model.VisibleValues, value => value.Display == "Hold").IsChecked);
        await UiTestHost.WaitForAsync(() => values.GetVisualDescendants().OfType<ListBoxItem>()
            .Any(item => item.DataContext is ResultColumnFiltersViewModel.Choice { Display: "Hold" }));
        var hold = values.GetVisualDescendants().OfType<ListBoxItem>()
            .Single(item => item.DataContext is ResultColumnFiltersViewModel.Choice { Display: "Hold" });
        Click(UiTestHost.FindRequiredDescendant<CheckBox>(hold));
        Assert.False(Assert.Single(model.VisibleValues, value => value.Display == "Hold").IsChecked);
        Assert.Equal(5, runspace.VisibleResultRows.Count);
        Assert.Equal("2 columns filtered", model.ActiveLabel);
        await SelectColumnAsync(model, "Signal");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "results-filter-captured-columns-560.png", shell.ContentRoot)));
        Click(dialog.FindControl<Button>("FacetApply")!);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && runspace.VisibleResultRows.Count == 2);
        Assert.Equal(new[] { "Harbor", "Ridge" }, runspace.VisibleResultRows.Select(row => row["Name"]));
        Assert.Equal(2, runspace.GroupedFilter!.Columns.Count);
        Assert.Equal("Sector", runspace.SelectedResultGrouping);
        Assert.Same(history, runspace.ResultHistory);
        Assert.Same(projection, runspace.CachedResultProjection);
        Assert.Equal(hierarchy, runspace.HierarchicalResultRoots);
        Assert.DoesNotContain("Signal", runspace.GetDisplayedGroupedResultColumns());

        await OpenFilterAsync(button, flyout, input);
        input.Text = "Harbor";
        Click(textApply);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && runspace.VisibleResultRows.Count == 1);
        Assert.Equal("Harbor", Assert.Single(runspace.VisibleResultRows)["Name"]);
        Assert.Equal(2, runspace.GroupedFilter!.Columns.Count);
        await OpenFilterAsync(button, flyout, input);
        Click(clear);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && runspace.VisibleResultRows.Count == 5);
        Assert.False(runspace.HasGroupedResultFilter);

        async Task<ResultColumnFiltersWindow> OpenColumnsAsync()
        {
            Click(columnFilters);
            await UiTestHost.WaitForAsync(() => !flyout.IsOpen && window.OwnedWindows.OfType<ResultColumnFiltersWindow>().Any());
            return Assert.Single(window.OwnedWindows.OfType<ResultColumnFiltersWindow>());
        }

        static async Task SelectColumnAsync(ResultColumnFiltersViewModel model, string key)
        {
            model.SelectedColumn = Assert.Single(model.Columns, column => column.Label == key);
            await UiTestHost.WaitForAsync(() => model.CanSelectValues && model.VisibleValues.Length > 0);
        }
    }

    [AvaloniaFact]
    public async Task ReplacingTheCaptureRetiresAnUnappliedColumnFilter()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var (button, flyout, input, _, _) = Controls(workspace);
        await PopulateAsync(shell, runspace);
        await OpenFilterAsync(button, flyout, input);
        Click(workspace.FindControl<Button>("ResultColumnFiltersButton")!);
        await UiTestHost.WaitForAsync(() => shell.Window.OwnedWindows.OfType<ResultColumnFiltersWindow>().Any());
        var dialog = Assert.Single(shell.Window.OwnedWindows.OfType<ResultColumnFiltersWindow>());
        var model = Assert.IsType<ResultColumnFiltersViewModel>(dialog.DataContext);
        model.SelectedColumn = model.Columns.Single(column => column.Label == "Status");
        await UiTestHost.WaitForAsync(() => model.CanSelectValues && model.VisibleValues.Length == 2);
        model.VisibleValues[0].IsChecked = false;
        Assert.True(model.CanApply);

        await PopulateAsync(shell, runspace);
        var staleApply = dialog.FindControl<Button>("FacetApply")!;
        staleApply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible || model.Notice.Contains("changed", StringComparison.Ordinal));
        Assert.False(runspace.HasGroupedResultFilter);
        Assert.Equal(3, runspace.VisibleResultRows.Count);
        if (dialog.IsVisible) dialog.Close();
    }

    [AvaloniaFact]
    public async Task FilterMatchesHiddenCellsWithoutLosingSelectionDisclosureOrUnderlyingCapture()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = 680;
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var (button, flyout, input, apply, clear) = Controls(workspace);
        await PopulateAsync(shell, runspace);
        runspace.SelectedResultGrouping = "Station";
        vm.SetGroupedResultColumnVisible(runspace, "Status", false);
        var original = runspace.GroupedResultsTreeSource!;
        original.Expand(new IndexPath(0));
        original.Expand(new IndexPath(1));
        var north = original.Items.Single(node => node.GroupKey == "North");
        var south = original.Items.Single(node => node.GroupKey == "South");
        Assert.True(north.IsGroupExpanded && south.IsGroupExpanded);
        var leaf = north.Children.Single(node => node.Row?.OutputIndex == 0).Row!;
        var northIndex = Array.IndexOf(original.Items.ToArray(), north);
        original.RowSelection!.SelectedIndex = new IndexPath(northIndex,
            north.Children.ToList().FindIndex(node => ReferenceEquals(node.Row, leaf)));
        await UiTestHost.WaitForAsync(() => ReferenceEquals(leaf.Source, runspace.CurrentInspectorRawValue));
        var inspected = runspace.SelectedInspectorTarget;
        var capturedHierarchy = runspace.HierarchicalResultRoots.ToArray();
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var gridHeight = grid.Bounds.Height;

        await OpenFilterAsync(button, flyout, input);
        var panel = workspace.FindControl<StackPanel>("ResultFilterContent")!;
        var origin = workspace.PointToClient(panel.PointToScreen(default));
        Assert.True(origin.X >= 0 && origin.X + panel.Bounds.Width <= workspace.Bounds.Width,
            $"Filter body used x={origin.X}, width={panel.Bounds.Width} in a {workspace.Bounds.Width}-DIP workspace.");
        input.Text = "north warning";
        Assert.Same(original, grid.Source);
        Assert.Equal(3, runspace.VisibleResultRows.Count);
        await UiTestHost.WaitForAsync(() => apply.IsEffectivelyEnabled);
        Assert.Equal(gridHeight, grid.Bounds.Height, precision: 1);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-filter-staged-700.png", shell.ContentRoot)));
        TopLevel.GetTopLevel(input)!.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => runspace.HasGroupedResultFilter && !flyout.IsOpen &&
            runspace.VisibleResultRows.Count == 1 && !ReferenceEquals(grid.Source, original));
        Assert.True(grid.Bounds.Height >= gridHeight);
        Assert.Same(leaf, Assert.Single(runspace.VisibleResultRows));
        Assert.Same(leaf, runspace.SelectedResultRow);
        Assert.Same(inspected, runspace.SelectedInspectorTarget);
        Assert.Equal("1 of 3 rows visible. Filtered.", runspace.ResultSummaryText);
        Assert.DoesNotContain("Status", runspace.GetDisplayedGroupedResultColumns());
        Assert.Equal(capturedHierarchy, runspace.HierarchicalResultRoots);
        Assert.DoesNotContain(runspace.GroupedResultsTreeSource!.Items, node => node.GroupKey == "South");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-filter-applied-700.png", shell.ContentRoot)));

        runspace.IsHierarchicalResultsMode = true;
        Assert.False(button.IsEffectivelyVisible);
        Assert.Equal(capturedHierarchy, runspace.HierarchicalResultRoots);
        runspace.IsHierarchicalResultsMode = false;
        Assert.True(button.IsEffectivelyVisible);
        await OpenFilterAsync(button, flyout, input);
        Assert.Equal("north warning", input.Text);
        Click(clear);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && !runspace.HasGroupedResultFilter &&
            runspace.VisibleResultRows.Count == 3 && ReferenceEquals(grid.Source, runspace.GroupedResultsTreeSource));
        Assert.Same(leaf, runspace.SelectedResultRow);
        Assert.Same(inspected, runspace.SelectedInspectorTarget);
        Assert.All(runspace.GroupedResultsTreeSource!.Items, node => Assert.True(node.IsGroupExpanded));
    }

    [AvaloniaFact]
    public async Task AnEmptyFilterCanBeClearedAndAnOldDraftCannotFilterTheNextExecution()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var (button, flyout, input, apply, clear) = Controls(workspace);
        await PopulateAsync(shell, runspace);
        var target = runspace.SelectedInspectorTarget;
        await OpenFilterAsync(button, flyout, input);
        input.Text = "missing";
        Click(apply);
        await UiTestHost.WaitForAsync(() => runspace.HasGroupedResultFilter && !flyout.IsOpen);
        Assert.Empty(runspace.VisibleResultRows);
        Assert.Same(target, runspace.SelectedInspectorTarget);
        Assert.Equal(3, runspace.ResultRows.Count);

        await OpenFilterAsync(button, flyout, input);
        Click(clear);
        await UiTestHost.WaitForAsync(() => !runspace.HasGroupedResultFilter && !flyout.IsOpen);
        Assert.Equal(3, runspace.VisibleResultRows.Count);

        await OpenFilterAsync(button, flyout, input);
        input.Text = "north";
        await PopulateAsync(shell, runspace);
        Assert.False(flyout.IsOpen);
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(runspace.HasGroupedResultFilter);
        Assert.Equal(3, runspace.VisibleResultRows.Count);
    }

    [AvaloniaFact]
    public async Task SwitchKeepsEachAppliedFilterWithoutCarryingAnOpenDraftToTheOtherRunspace()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var first = Assert.Single(vm.Runspaces);
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var (button, flyout, input, apply, _) = Controls(workspace);
        await PopulateAsync(shell, first);
        await FilterAsync(first, "Harbor");
        await OpenFilterAsync(button, flyout, input);
        input.Text = "Cliff";

        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = Assert.IsType<RunspaceTabViewModel>(vm.SelectedRunspace);
        Assert.NotSame(first, second);
        Assert.False(flyout.IsOpen);
        await PopulateAsync(shell, second);
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(second.HasGroupedResultFilter);
        Assert.Equal("Harbor", Assert.Single(first.VisibleResultRows)["Name"]);
        await FilterAsync(second, "Beach");

        vm.SelectedRunspace = first;
        await OpenFilterAsync(button, flyout, input);
        Assert.Equal("Harbor", input.Text);
        await PopulateAsync(shell, first);
        Assert.False(flyout.IsOpen);
        Assert.False(first.HasGroupedResultFilter);
        Assert.True(second.HasGroupedResultFilter);
        Assert.Equal("Beach", Assert.Single(second.VisibleResultRows)["Name"]);

        async Task FilterAsync(RunspaceTabViewModel runspace, string query)
        {
            await OpenFilterAsync(button, flyout, input);
            input.Text = query;
            Click(apply);
            await UiTestHost.WaitForAsync(() => runspace.HasGroupedResultFilter && !flyout.IsOpen);
            Assert.Equal(query, Assert.Single(runspace.VisibleResultRows)["Name"]);
        }
    }

    private static (Button Opener, Flyout Flyout, TextBox Input, Button Apply, Button Clear) Controls(RunspaceWorkspaceView workspace)
    {
        var button = workspace.FindControl<Button>("ResultFilterButton")!;
        return (button, Assert.IsType<Flyout>(button.Flyout), workspace.FindControl<TextBox>("ResultFilterInput")!,
            workspace.FindControl<Button>("ResultFilterApply")!, workspace.FindControl<Button>("ResultFilterClear")!);
    }

    private static async Task PopulateAsync(UiShellHandle shell, RunspaceTabViewModel runspace)
    {
        runspace.CommandText = """
            [pscustomobject]@{ Name='Harbor'; Station='North'; Status='Warning'; Reading=42 }
            [pscustomobject]@{ Name='Cliff'; Station='North'; Status='Ready'; Reading=13 }
            [pscustomobject]@{ Name='Beach'; Station='South'; Status='Warning'; Reading=27 }
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        await UiTestHost.WaitForAsync(() => shell.ViewModel.CanFilterGroupedResults(runspace) &&
            runspace.VisibleResultRows.Count == 3);
    }

    private static async Task OpenFilterAsync(Button button, Flyout flyout, TextBox input)
    {
        Click(button);
        await UiTestHost.WaitForAsync(() => flyout.IsOpen && input.IsFocused && input.Bounds.Width > 0);
    }

    private static void Click(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseDown(point, MouseButton.Left);
        top.MouseUp(point, MouseButton.Left);
    }
}
