using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class GroupedResultBatchUiTests
{
    [AvaloniaFact]
    public async Task KeyboardMenuDoesNotFollowAChangedBatchBetweenPressAndRelease()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner, runspace, grid) = await PopulateAsync(shell);
        var row = await LeafAsync(grid, 0);
        Click(window, row.TryGetCell(0)!);
        Click(window, (await LeafAsync(grid, 1)).TryGetCell(0)!, PlatformCommand(window));
        await UiTestHost.WaitForAsync(() => Selected(runspace).SequenceEqual([0, 1]));
        var cell = row.TryGetCell(0)!;
        Assert.True(cell.Focus());
        var source = runspace.GroupedResultsTreeSource!;
        Assert.True(owner.TryGetGroupedOutputPath(source, 1, out var selected));
        window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        Assert.Null(row.ContextMenu);
        source.RowSelection!.Deselect(selected);
        Assert.True(cell.IsFocused);
        window.KeyRelease(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
        Assert.Null(row.ContextMenu);

        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => row.ContextMenu is { IsOpen: true });
        Assert.DoesNotContain(row.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, SharedProperties));
    }

    private const string Fixture = """
        $shared = [pscustomobject]@{ Team = 'Harbor'; Station = 'Alder'; Signal = 10 }
        $shared
        [pscustomobject]@{ Team = 'Harbor'; Station = 'Pier'; Signal = 20 }
        $shared
        [pscustomobject]@{ Team = 'Ridge'; Station = "High`tTrail"; Signal = 40 }
        [pscustomobject]@{ Team = 'Ridge'; Station = 'Summit'; Signal = 30 }
        """;
    private const string Store = "Store Selected Outputs in Variable...";
    private const string Visualize = "Visualize Selected Rows";
    private const string SharedProperties = "Properties for Selected Outputs...";
    private const string CompareSelected = "Compare Selected Outputs...";

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ComparesOnlyTheSelectedOccurrencesInPipelineOrder(bool sameObject)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner, runspace, grid) = await PopulateAsync(shell);
        var originalSource = runspace.GroupedResultsTreeSource!;
        runspace.IsResultSortDescending = true;
        await UiTestHost.WaitForAsync(() => !runspace.IsGroupedResultsUpdating && !ReferenceEquals(runspace.GroupedResultsTreeSource, originalSource));
        var source = runspace.GroupedResultsTreeSource!;
        source.Expand(0);
        source.Expand(1);
        var displayOrder = source.Rows.Select(row => row.Model).OfType<ResultTreeNodeViewModel>()
            .Where(node => node.Row is not null).Select(node => node.Row!.OutputIndex).ToList();
        Assert.Contains(1, displayOrder);
        Assert.Contains(0, displayOrder);
        Assert.True(displayOrder.IndexOf(1) < displayOrder.IndexOf(0));

        var later = sameObject ? 2 : 1;
        Click(window, (await LeafAsync(grid, later)).TryGetCell(0)!);
        Click(window, (await LeafAsync(grid, 0)).TryGetCell(0)!, PlatformCommand(window));
        await UiTestHost.WaitForAsync(() => Selected(runspace).SequenceEqual([0, later]));
        Assert.True(owner.TryChangeResultMark(runspace, 4, marked: true));
        var execution = runspace.LatestExecutionRequestId;
        var transcript = runspace.ConsoleTranscript;
        var action = await OpenComparisonMenuAsync(window, await LeafAsync(grid, 0));
        Assert.True(action.IsEnabled);
        Click(TopLevel.GetTopLevel(action)!, action);
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<InspectorComparisonWindow>().Any(dialog => dialog.IsVisible));
        var dialog = Assert.Single(window.OwnedWindows.OfType<InspectorComparisonWindow>());
        var viewModel = Assert.IsType<InspectorComparisonViewModel>(dialog.DataContext);
        Assert.Equal("#1  Alder", viewModel.BaselineLabel);
        Assert.Equal(sameObject ? "#3  Alder" : "#2  Pier", viewModel.CurrentLabel);
        if (sameObject)
            Assert.True(viewModel.IsEmpty);
        else
        {
            var signal = Assert.Single(viewModel.VisibleRows, row => row.Name == "Signal");
            Assert.Equal(("10", "20"), (signal.BaselineValue, signal.CurrentValue));
            Assert.True(signal.IsChanged);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "results-compare-selected-outputs.png", shell.ContentRoot)));
            var comparisonGrid = dialog.FindControl<DataGrid>("ComparisonGrid")!;
            comparisonGrid.SelectedItem = signal;
            var viewValues = dialog.FindControl<Button>("ComparisonViewValues")!;
            Click(dialog, viewValues);
            await UiTestHost.WaitForAsync(() => dialog.OwnedWindows.OfType<ComparedFieldValuesWindow>().Any(child => child.IsVisible));
            var values = Assert.Single(dialog.OwnedWindows.OfType<ComparedFieldValuesWindow>());
            Assert.Equal("$.Signal", values.FindControl<TextBox>("ComparedFieldPath")!.Text);
            Assert.Equal("10", values.FindControl<TextBox>("ComparedFieldBaselineValue")!.Text);
            Assert.Equal("20", values.FindControl<TextBox>("ComparedFieldCurrentValue")!.Text);
            Press(values, Key.Escape, PhysicalKey.Escape, RawInputModifiers.None);
            await UiTestHost.WaitForAsync(() => !values.IsVisible && viewValues.IsFocused);
            Assert.Same(signal, comparisonGrid.SelectedItem);
        }
        Press(dialog, Key.Escape, PhysicalKey.Escape, RawInputModifiers.None);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible);
        Assert.True(grid.IsKeyboardFocusWithin);
        Assert.Equal([0, later], Selected(runspace));
        Assert.Equal([4], runspace.MarkedResultIndexes);
        Assert.Equal(execution, runspace.LatestExecutionRequestId);
        Assert.Equal(transcript, runspace.ConsoleTranscript);
        Assert.Equal("$unfinished |", runspace.CommandText);
    }

    [AvaloniaFact]
    public async Task AStaleComparisonMenuNeverUsesTheReplacementSelection()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, _, runspace, grid) = await PopulateAsync(shell);
        Click(window, (await LeafAsync(grid, 0)).TryGetCell(0)!);
        Click(window, (await LeafAsync(grid, 1)).TryGetCell(0)!, PlatformCommand(window));
        await UiTestHost.WaitForAsync(() => Selected(runspace).SequenceEqual([0, 1]));
        var original = await OpenComparisonMenuAsync(window, await LeafAsync(grid, 0));
        var selection = runspace.GroupedResultsTreeSource!.RowSelection!;
        var paths = selection.SelectedIndexes.ToArray();
        selection.Clear();
        foreach (var path in paths) selection.Select(path);
        Assert.Equal([0, 1], Selected(runspace));
        Assert.False(original.IsEnabled);
        original.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.Empty(window.OwnedWindows.OfType<InspectorComparisonWindow>());
    }

    [AvaloniaFact]
    public async Task APreparedComparisonIsDiscardedIfTheSameOutputsAreReselected()
    {
        var sessions = new DelayedResultComparer();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IPowerShellSessionManager>(sessions));
        var (window, _, runspace, grid) = await PopulateAsync(shell);
        Click(window, (await LeafAsync(grid, 0)).TryGetCell(0)!);
        Click(window, (await LeafAsync(grid, 1)).TryGetCell(0)!, PlatformCommand(window));
        await UiTestHost.WaitForAsync(() => Selected(runspace).SequenceEqual([0, 1]));
        var action = await OpenComparisonMenuAsync(window, await LeafAsync(grid, 0));
        Click(TopLevel.GetTopLevel(action)!, action);
        var token = TestContext.Current.CancellationToken;
        var pending = await sessions.Entered.Task.WaitAsync(TimeSpan.FromSeconds(6), token);
        try
        {
            var selection = runspace.GroupedResultsTreeSource!.RowSelection!;
            var paths = selection.SelectedIndexes.ToArray();
            selection.Clear();
            foreach (var path in paths) selection.Select(path);
            Assert.Equal([0, 1], Selected(runspace));
            Assert.True(pending.IsCancellationRequested);
        }
        finally { sessions.Release.TrySetResult(); }
        await sessions.Returned.Task.WaitAsync(TimeSpan.FromSeconds(6), token);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.Empty(window.OwnedWindows.OfType<InspectorComparisonWindow>());
    }

    private sealed class DelayedResultComparer : IPowerShellSessionManager
    {
        internal TaskCompletionSource<CancellationToken> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Returned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken)
        {
            var session = DispatchProxy.Create<IPowerShellSession, ComparisonProxy>();
            ((ComparisonProxy)(object)session).Initialize(new PowerShellSession(name), Delay);
            return Task.FromResult(session);
        }

        private async Task<CapturedPropertyComparison.Pair?> Delay(string left, object? before, string right, object? after, CancellationToken token)
        {
            var capture = CapturedPropertyComparison.CompareStoredOutputs(left, before, right, after, token);
            Entered.TrySetResult(token);
            // Deliberately ignore cancellation here to verify that the late value cannot open the dialog.
            await Release.Task;
            Returned.TrySetResult();
            return capture;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public class ComparisonProxy : DispatchProxy
    {
        private IPowerShellSession _session = null!;
        private Func<string, object?, string, object?, CancellationToken, Task<CapturedPropertyComparison.Pair?>> _compare = null!;

        internal void Initialize(IPowerShellSession session,
            Func<string, object?, string, object?, CancellationToken, Task<CapturedPropertyComparison.Pair?>> compare) =>
            (_session, _compare) = (session, compare);

        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method?.Name == nameof(IPowerShellSession.CompareStoredOutputsAsync) &&
            args is [string left, var before, string right, var after, CancellationToken token]
                ? _compare(left, before, right, after, token) : method?.Invoke(_session, args);
    }

    private static async Task<MenuItem> OpenComparisonMenuAsync(MainWindow window, TreeDataGridRow row)
    {
        Assert.True(row.TryGetCell(0)!.Focus());
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        MenuItem? action = null;
        await UiTestHost.WaitForAsync(() => (action = row.ContextMenu?.Items.OfType<MenuItem>()
            .FirstOrDefault(candidate => Equals(candidate.Header, CompareSelected))) is { Bounds.Width: > 0 });
        return action!;
    }

    [AvaloniaTheory]
    [InlineData(0, false)]
    [InlineData(2500, false)]
    [InlineData(2500, true)]
    public async Task SharedPropertiesEditsAnExactSelectionAndRefreshesItsLiveViews(int extraRows, bool moveFocus)
    {
        using var layout = moveFocus ? new PausedPropertyArrangement() : null;
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
        {
            if (layout is not null) services.AddSingleton<GroupedResultLayoutBuilder>(layout);
        });
        var (window, owner, runspace, grid) = await PopulateAsync(shell, extraRows);
        var originalOutputs = runspace.ResultRows.ToArray();
        var unchangedRows = runspace.VisibleResultRows.Where(row => row.OutputIndex >= 3).OrderBy(row => row.OutputIndex).ToArray();
        runspace.IsHierarchicalResultsMode = true;
        var hierarchy = runspace.HierarchicalResultsTreeSource!;
        hierarchy.Expand(0);
        hierarchy.Expand(2);
        var roots = hierarchy.Items.ToArray();
        await UiTestHost.WaitForAsync(() => roots[0].Children.Any(node => node.Name == "Signal") && roots[2].Children.Any(node => node.Name == "Signal"));
        runspace.IsHierarchicalResultsMode = false;
        Click(window, (await LeafAsync(grid, 0)).TryGetCell(0)!);
        Press(window, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
        Click(window, (await LeafAsync(grid, 1)).TryGetCell(0)!, PlatformCommand(window));
        await UiTestHost.WaitForAsync(() => Selected(runspace).SequenceEqual([0, 1, 2]));
        var selectedObject = runspace.CurrentInspectorRawValue;
        var command = runspace.CommandText;
        var execution = runspace.LatestExecutionRequestId;
        var dialog = await OpenPropertiesAsync(window, grid, 0);
        Assert.Equal(3, Assert.IsType<ResultPropertyReview>(dialog.DataContext).OutputCount);
        Assert.Equal(2, Assert.IsType<ResultPropertyReview>(dialog.DataContext).ObjectCount);
        SelectSignal(dialog);
        var input = dialog.FindControl<TextBox>("SharedPropertyLiteral")!;
        var apply = dialog.FindControl<Button>("ApplyResultProperties")!;
        Assert.True(input.Focus());
        Assert.False(apply.IsEnabled);
        input.Text = "10+20";
        Click(dialog, apply);
        await UiTestHost.WaitForAsync(() => dialog.FindControl<TextBlock>("ResultPropertyNotice")!.Text?.Contains("valid Int32", StringComparison.Ordinal) == true);
        Assert.Equal(["10", "20", "10", "40", "30"], runspace.VisibleResultRows.OrderBy(row => row.OutputIndex).Take(5).Select(row => row["Signal"]));

        input.Text = "31";
        if (extraRows == 0)
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "results-shared-property-review.png", shell.ContentRoot)));
        Press(dialog, Key.Enter, PhysicalKey.Enter, PlatformCommand(dialog));
        if (layout is not null)
        {
            try
            {
                await UiTestHost.WaitForAsync(() => layout.Entered && !dialog.IsVisible && runspace.IsGroupedResultsUpdating);
                Assert.True(UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox").Focus());
            }
            finally { layout.Release(); }
        }
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && !runspace.IsGroupedResultsUpdating &&
            runspace.VisibleResultRows.Count(row => row["Signal"] == "31") == 3 &&
            runspace.InspectorEntries.Any(row => row.Name == "Signal" && row.Value == "31") && (moveFocus || grid.IsKeyboardFocusWithin));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        if (moveFocus) Assert.True(UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox").IsFocused);
        Assert.Equal([0, 1, 2], Selected(runspace));
        Assert.Same(selectedObject, runspace.CurrentInspectorRawValue);
        Assert.True(originalOutputs.SequenceEqual(runspace.ResultRows, ReferenceEqualityComparer.Instance));
        Assert.Equal(["31", "31", "31", "40", "30"], runspace.VisibleResultRows.OrderBy(row => row.OutputIndex).Take(5).Select(row => row["Signal"]));
        Assert.Equal(unchangedRows, runspace.VisibleResultRows.Where(row => row.OutputIndex >= 3).OrderBy(row => row.OutputIndex).ToArray());
        Assert.Equal(execution, runspace.LatestExecutionRequestId);
        Assert.Equal(command, runspace.CommandText);
        Assert.Equal("Updated Signal on 2 objects.", owner.StatusText);
        Assert.Equal("31", roots[0].Children.Single(node => node.Name == "Signal").Contents);
        Assert.Equal("31", roots[2].Children.Single(node => node.Name == "Signal").Contents);
        if (extraRows > 0)
        {
            Assert.Equal("10", runspace.VisibleResultRows.Single(row => row.OutputIndex == 5)["Signal"]);
            Assert.Equal(originalOutputs.Length + 2, runspace.GroupedResultsTreeSource!.Rows.Count);
            if (!moveFocus)
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-large-shared-property-edit.png", shell.ContentRoot)));
        }
    }

    private sealed class PausedPropertyArrangement : GroupedResultLayoutBuilder, IDisposable
    {
        private readonly ManualResetEventSlim _release = new();
        private int _entered;
        internal bool Entered => Volatile.Read(ref _entered) == 1;

        internal override GroupedResultLayout Build(GroupedResultLayoutInput input, CancellationToken token)
        {
            if (input.Table.Rows[0]["Signal"] == "31")
            {
                Volatile.Write(ref _entered, 1);
                if (!_release.Wait(TimeSpan.FromSeconds(12), token)) throw new TimeoutException("The edited layout was not released.");
            }
            return base.Build(input, token);
        }

        internal void Release() => _release.Set();
        public void Dispose() => _release.Dispose();
    }

    [AvaloniaFact]
    public async Task SharedPropertiesDoesNotRetargetAfterTheSelectionChanges()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, _, runspace, grid) = await PopulateAsync(shell);
        Click(window, (await LeafAsync(grid, 0)).TryGetCell(0)!);
        Click(window, (await LeafAsync(grid, 1)).TryGetCell(0)!, PlatformCommand(window));
        await UiTestHost.WaitForAsync(() => Selected(runspace).SequenceEqual([0, 1]));
        var dialog = await OpenPropertiesAsync(window, grid, 0);
        SelectSignal(dialog);
        var input = dialog.FindControl<TextBox>("SharedPropertyLiteral")!;
        var apply = dialog.FindControl<Button>("ApplyResultProperties")!;
        dialog.Width = 480;
        dialog.Height = 350;
        await UiTestHost.WaitForAsync(() => dialog.Bounds.Width == 480 && input.Bounds.Width > 390);
        Assert.True(apply.TranslatePoint(default, dialog) is { } topLeft &&
            topLeft.X + apply.Bounds.Width <= dialog.Bounds.Width && topLeft.Y + apply.Bounds.Height <= dialog.Bounds.Height);
        Assert.True(input.Focus());
        input.Text = "99";
        Assert.True(apply.IsEnabled);
        var selection = runspace.GroupedResultsTreeSource!.RowSelection!;
        var original = selection.SelectedIndexes.ToArray();
        selection.Clear();
        foreach (var path in original) selection.Select(path);
        await UiTestHost.WaitForAsync(() => !apply.IsEnabled && !input.IsEnabled);
        Assert.Contains("selection", dialog.FindControl<TextBlock>("ResultPropertyNotice")!.Text, StringComparison.OrdinalIgnoreCase);
        Press(dialog, Key.Enter, PhysicalKey.Enter, PlatformCommand(dialog));
        Assert.True(dialog.IsVisible);
        Assert.DoesNotContain(runspace.VisibleResultRows, row => row["Signal"] == "99");
        dialog.Close();
    }

    [AvaloniaFact]
    public async Task KeyboardRangeAndPointerToggleCopyAndStoreInDisplayedOrder()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner, runspace, grid) = await PopulateAsync(shell);
        var children = runspace.ResultRows.ToArray();
        var clipboard = window.Clipboard!;
        Click(window, (await LeafAsync(grid, 0)).TryGetCell(0)!);
        Press(window, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => Selected(runspace).SequenceEqual([0, 2]));
        Assert.Same(children[0], runspace.CurrentInspectorRawValue);
        Click(window, (await LeafAsync(grid, 1)).TryGetCell(0)!, PlatformCommand(window));
        Click(window, (await LeafAsync(grid, 3)).TryGetCell(0)!, PlatformCommand(window));
        await UiTestHost.WaitForAsync(() => Selected(runspace).SequenceEqual([0, 1, 2, 3]));

        var prior = runspace.GroupedResultsTreeSource;
        runspace.IsResultSortDescending = true;
        await UiTestHost.WaitForAsync(() => !ReferenceEquals(prior, runspace.GroupedResultsTreeSource) &&
            ReferenceEquals(grid.Source, runspace.GroupedResultsTreeSource));
        Assert.Equal([0, 1, 2, 3], Selected(runspace));
        Assert.True(owner.ApplyGroupedResultColumnVisibility(runspace, new HashSet<string>(StringComparer.Ordinal) { "Station", "Signal" }));
        await UiTestHost.WaitForAsync(() => ReferenceEquals(grid.Source, runspace.GroupedResultsTreeSource) &&
            grid.Source?.Columns.Count == 2);
        Assert.Equal([0, 1, 2, 3], Selected(runspace));
        var ridge = await LeafAsync(grid, 3);
        Assert.True(ridge.TryGetCell(0)!.Focus());
        Press(window, Key.C, PhysicalKey.C, PlatformCommand(window));
        // The header is omitted, the duplicate occurrence remains, and its exact TSV column order is retained.
        const string expected = "Pier\t20\nAlder\t10\nAlder\t10\n\"High\tTrail\"\t40";
        Assert.Equal(expected, await clipboard.TryGetTextAsync());
        var summary = UiTestHost.FindRequiredDescendant<TextBlock>(window, "ResultsExplorerSummary");
        Assert.Equal("4 outputs selected. 5 matching rows.", summary.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-multi-row-selection.png", shell.ContentRoot)));

        var dialog = await OpenStoreAsync(window, ridge);
        var transcript = runspace.TranscriptBlocks.ToArray();
        var command = runspace.CommandText;
        dialog.FindControl<TextBox>("VariableInput")!.Text = "$chosen";
        Click(dialog, dialog.FindControl<Button>("StoreResultButton")!);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible);
        var native = Assert.IsType<PowerShellSession>(runspace.Session).NativeRunspace;
        var saved = Assert.IsType<object[]>(native.SessionStateProxy.PSVariable.GetValue("chosen"));
        Assert.Collection(saved, item => Assert.Same(children[1], item), item => Assert.Same(children[0], item),
            item => Assert.Same(children[2], item), item => Assert.Same(children[3], item));
        Assert.Equal(command, runspace.CommandText);
        Assert.Equal(transcript, runspace.TranscriptBlocks.ToArray());
    }

    [AvaloniaFact]
    public async Task FilteringDropsOnlyExcludedOccurrencesAndDoesNotRestoreThemAfterClearing()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner, runspace, grid) = await PopulateAsync(shell);
        Click(window, (await LeafAsync(grid, 3)).TryGetCell(0)!);
        Click(window, (await LeafAsync(grid, 1)).TryGetCell(0)!, PlatformCommand(window));
        await UiTestHost.WaitForAsync(() => Selected(runspace).SequenceEqual([1, 3]));
        var token = TestContext.Current.CancellationToken;
        Assert.True(await owner.SetGroupedResultFilterAsync(runspace, "Harbor", () => true, token));
        Assert.Equal([1], Selected(runspace));
        Assert.Equal(1, runspace.SelectedResultRow?.OutputIndex);
        Assert.Equal(runspace.GroupedResultsTreeSource!.RowSelection!.SelectedIndex,
            runspace.GroupedResultsTreeSource.RowSelection.RangeAnchorIndex);
        Assert.True(await owner.SetGroupedResultFilterAsync(runspace, "", () => true, token));
        Assert.Equal([1], Selected(runspace));

        runspace.CommandText = "[pscustomobject]@{ Team = 'Harbor'; Station = 'New'; Signal = 99 }";
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 1 &&
            runspace.GroupedResultsTreeSource is not null && runspace.ResultRows.Count == 1);
        Assert.Empty(Selected(runspace));
    }

    [AvaloniaFact]
    public async Task VisualizesOnlySelectedOccurrencesInGridOrderWithoutRerunning()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner, runspace, grid) = await PopulateAsync(shell);
        var token = TestContext.Current.CancellationToken;
        Assert.True(await owner.SetGroupedResultFilterAsync(runspace, "Harbor", () => true, token));
        Assert.True(owner.ApplyGroupedResultColumnVisibility(runspace, new HashSet<string>(StringComparer.Ordinal) { "Station", "Signal" }));
        var source = runspace.GroupedResultsTreeSource!;
        var delivery = runspace.LatestExecutionRequestId;
        var transcript = runspace.ConsoleTranscript;

        var last = await LeafAsync(grid, 2);
        Click(window, last.TryGetCell(0)!);
        Click(window, last.TryGetCell(0)!, button: MouseButton.Right);
        await UiTestHost.WaitForAsync(() => last.ContextMenu?.IsOpen == true);
        Assert.DoesNotContain(last.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, Visualize));
        last.ContextMenu.Close();
        Click(window, (await LeafAsync(grid, 0)).TryGetCell(0)!, PlatformCommand(window));
        await UiTestHost.WaitForAsync(() => Selected(runspace).SequenceEqual([0, 2]));

        await InvokeVisualizationAsync(window, await LeafAsync(grid, 0), "Chart Selected Rows...");
        var retired = Assert.Single(window.OwnedWindows.OfType<ResultChartWindow>());
        var selection = source.RowSelection!;
        var paths = selection.SelectedIndexes.ToArray();
        selection.Deselect(paths[0]);
        selection.Select(paths[0]);
        Assert.False(retired.IsVisible);
        Assert.False(runspace.IsCapturedResultsChart);

        await InvokeVisualizationAsync(window, await LeafAsync(grid, 0), "Chart Selected Rows...");
        var dialog = Assert.Single(window.OwnedWindows.OfType<ResultChartWindow>());
        var draft = Assert.IsType<ResultChartDraft>(dialog.DataContext);
        Assert.Equal("Selected results", draft.Scope);
        Assert.Equal("2 selected rows", draft.Coverage);
        Assert.Contains("only the selected rows", draft.SourceNotice, StringComparison.Ordinal);
        Assert.Equal("Signal", Assert.Single(draft.Measures).Key);
        draft.Label = Assert.Single(draft.Labels, label => label.Key == "Station");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "results-selection-chart-review.png", shell.ContentRoot)));
        Click(dialog, dialog.FindControl<Button>("CreateResultChartButton")!);
        await UiTestHost.WaitForAsync(() => runspace.IsCapturedResultsChart && runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.Chart);
        Assert.Equal(["Alder", "Alder"], runspace.CurrentChartProjection!.CategoryLabels);
        Assert.Equal(new int?[] { 0, 2 }, runspace.ChartDataRows.Select(row => row.OutputIndex));

        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        Assert.Equal([0, 2], Selected(runspace));
        await InvokeVisualizationAsync(window, await LeafAsync(grid, 0), "Preview Selected Rows as HTML");
        await UiTestHost.WaitForAsync(() => runspace.HasResultsHtml && runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.Html);
        var table = Assert.Single(runspace.ActiveResultsHtml!.Blocks.OfType<HtmlTableBlock>());
        Assert.Equal(["Station", "Signal"], table.Headers);
        Assert.Equal(["Alder", "Alder"], table.Rows.Select(row => row[0]));
        Assert.Contains("Selected results in", runspace.HtmlDocumentContent, StringComparison.Ordinal);
        Assert.DoesNotContain("Pier", runspace.HtmlDocumentContent, StringComparison.Ordinal);
        Assert.Equal("2 of 2 rows", runspace.ActiveResultsHtml.Coverage);
        Assert.Equal(delivery, runspace.LatestExecutionRequestId);
        Assert.Equal(transcript, runspace.ConsoleTranscript);
        Assert.Equal("$unfinished |", runspace.CommandText);
        Assert.Same(source, runspace.GroupedResultsTreeSource);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "results-selection-html.png", shell.ContentRoot)));
    }

    [AvaloniaFact]
    public async Task GroupHeadersAndCollapsedChildrenAreNotBatchOutputsAndAChangedSelectionRetiresStore()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, _, runspace, grid) = await PopulateAsync(shell);
        Click(window, (await LeafAsync(grid, 1)).TryGetCell(0)!);
        // Shift-click over the Ridge header, including its first visible leaf.
        Click(window, (await LeafAsync(grid, 4)).TryGetCell(0)!, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => Selected(runspace).SequenceEqual([1, 4]));
        var source = runspace.GroupedResultsTreeSource!;
        Assert.Equal(3, source.RowSelection!.Count);
        var dialog = await OpenStoreAsync(window, await LeafAsync(grid, 4));
        dialog.FindControl<TextBox>("VariableInput")!.Text = "$retiredBatch";
        var previousPaths = source.RowSelection.SelectedIndexes.ToArray();
        source.RowSelection.Clear();
        foreach (var path in previousPaths) source.RowSelection.Select(path);
        Click(dialog, dialog.FindControl<Button>("StoreResultButton")!);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible ||
            dialog.FindControl<TextBlock>("VariableFeedback") is { IsVisible: true });
        var native = Assert.IsType<PowerShellSession>(runspace.Session).NativeRunspace;
        Assert.Null(native.SessionStateProxy.PSVariable.Get("retiredBatch"));
        if (dialog.IsVisible) dialog.Close();

        source.Collapse(1);
        await UiTestHost.WaitForAsync(() => Selected(runspace).SequenceEqual([1]));
        source.Expand(1);
        Assert.Equal([1], Selected(runspace));
        Assert.DoesNotContain("outputs selected", runspace.ResultSummaryText);
    }

    private static async Task<(MainWindow, MainWindowViewModel, RunspaceTabViewModel, TreeDataGrid)> PopulateAsync(UiShellHandle shell, int extraRows = 0)
    {
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 1140;
        window.Height = 810;
        var runspace = owner.SelectedRunspace!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = extraRows == 0 ? Fixture : Fixture + "\n" + $$"""
            [pscustomobject]@{ Team = 'Harbor'; Station = 'Alder'; Signal = 10 }
            1..{{extraRows - 1}} | ForEach-Object {
                [pscustomobject]@{ Team = 'Ridge'; Station = "Relay $_"; Signal = 100 + $_ }
            }
            """;
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 5 + extraRows);
        runspace.SetResultGroupingKeys(["Team"]);
        runspace.SelectedResultSortColumn = "Signal";
        runspace.IsResultSortDescending = false;
        await UiTestHost.WaitForAsync(() => runspace.GroupedResultsTreeSource?.Items.Count() == 2 && !runspace.IsGroupedResultsUpdating);
        runspace.GroupedResultsTreeSource!.Expand(0);
        runspace.GroupedResultsTreeSource!.Expand(1);
        runspace.CommandText = "$unfinished |";
        return (window, owner, runspace, UiTestHost.FindRequiredDescendant<TreeDataGrid>(window, "ResultsTreeGrid"));
    }

    private static int[] Selected(RunspaceTabViewModel runspace) =>
        runspace.GroupedResultsTreeSource!.RowSelection!.SelectedItems.OfType<ResultTreeNodeViewModel>()
            .Where(node => node.Row is not null).Select(node => node.Row!.OutputIndex).Order().ToArray();

    private static async Task<TreeDataGridRow> LeafAsync(TreeDataGrid grid, int index)
    {
        TreeDataGridRow? row = null;
        await UiTestHost.WaitForAsync(() => (row = grid.GetVisualDescendants().OfType<TreeDataGridRow>()
            .FirstOrDefault(candidate => candidate.IsEffectivelyVisible && candidate.Model is ResultTreeNodeViewModel node &&
                node.Row?.OutputIndex == index && candidate.TryGetCell(0) is { Bounds.Width: > 0 })) is not null);
        return row!;
    }

    private static async Task<ResultVariableWindow> OpenStoreAsync(MainWindow window, TreeDataGridRow row)
    {
        Click(window, row.TryGetCell(0)!, button: MouseButton.Right);
        MenuItem? menuItem = null;
        await UiTestHost.WaitForAsync(() => (menuItem = row.ContextMenu?.Items.OfType<MenuItem>()
            .FirstOrDefault(item => Equals(item.Header, Store))) is { Bounds.Width: > 0 });
        menuItem!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<ResultVariableWindow>().Any(dialog =>
            dialog.FindControl<Button>("StoreResultButton") is { Bounds.Width: > 0 }));
        return Assert.Single(window.OwnedWindows.OfType<ResultVariableWindow>());
    }

    private static async Task<ResultPropertiesWindow> OpenPropertiesAsync(MainWindow window, TreeDataGrid grid, int index)
    {
        var row = await LeafAsync(grid, index);
        Assert.True(row.TryGetCell(0)!.Focus());
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        MenuItem? item = null;
        await UiTestHost.WaitForAsync(() => (item = row.ContextMenu?.Items.OfType<MenuItem>()
            .FirstOrDefault(candidate => Equals(candidate.Header, SharedProperties))) is { Bounds.Width: > 0 });
        Assert.True(item!.IsEnabled);
        item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<ResultPropertiesWindow>().Any(dialog =>
            dialog.IsVisible && dialog.FindControl<DataGrid>("SharedPropertiesGrid") is { Bounds.Width: > 0 }));
        return Assert.Single(window.OwnedWindows.OfType<ResultPropertiesWindow>());
    }

    private static void SelectSignal(ResultPropertiesWindow dialog)
    {
        var signal = Assert.Single(Assert.IsType<ResultPropertyReview>(dialog.DataContext).Properties, property => property.Name == "Signal");
        Assert.True(signal.CanEdit && signal.IsMixed);
        dialog.FindControl<DataGrid>("SharedPropertiesGrid")!.SelectedItem = signal;
    }

    private static async Task InvokeVisualizationAsync(MainWindow window, TreeDataGridRow row, string command)
    {
        Click(window, row.TryGetCell(0)!, button: MouseButton.Right);
        MenuItem? submenu = null;
        await UiTestHost.WaitForAsync(() => (submenu = row.ContextMenu?.Items.OfType<MenuItem>()
            .FirstOrDefault(item => Equals(item.Header, Visualize))) is { Bounds.Width: > 0 });
        var parent = Assert.IsType<MenuItem>(submenu);
        Click(TopLevel.GetTopLevel(parent)!, parent);
        var action = Assert.Single(parent.Items.OfType<MenuItem>(), item => Equals(item.Header, command));
        await UiTestHost.WaitForAsync(() => parent.IsSubMenuOpen && action.Bounds.Width > 0);
        Click(TopLevel.GetTopLevel(action)!, action);
    }

    private static void Click(TopLevel window, Control control, RawInputModifiers modifiers = RawInputModifiers.None,
        MouseButton button = MouseButton.Left)
    {
        var point = control.TranslatePoint(new Point(Math.Min(35, control.Bounds.Width / 2), control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, button, modifiers);
        window.MouseUp(point, button, modifiers);
    }

    private static RawInputModifiers PlatformCommand(Window window) =>
        window.GetPlatformSettings()?.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta
            ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers)
    {
        window.KeyPress(key, modifiers, physical, null);
        if (window.IsVisible) window.KeyRelease(key, modifiers, physical, null);
    }
}
