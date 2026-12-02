using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class LargeGroupedResultLayoutUiTests
{
    [AvaloniaFact]
    public async Task KeystrokesAndSelectionWorkDuringLargeGroupingAndSupersededSortCannotPublish()
    {
        using var releaseBurst = new PipelineTestBarrier();
        using var finishBurst = new PipelineTestBarrier();
        using var worker = new BlockedArrangement();
        await using var shell = await LaunchAsync(worker);
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1100;
        window.Height = 790;
        var runspace = vm.SelectedRunspace!;
        var workspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(window);
        var direction = workspace.FindControl<ToggleButton>("ResultSortDirectionToggle")!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = $$"""
            [pscustomobject]@{ Name = 'Start Alpha'; Lane = 'Alpha'; Sequence = 0 }
            [pscustomobject]@{ Name = 'Start Bravo'; Lane = 'Bravo'; Sequence = 1 }
            {{releaseBurst.WaitScript}}
            for ($i = 2; $i -lt 2500; $i++) {
                [pscustomobject]@{ Name = "Sample $i"; Lane = if ($i % 2) { 'Bravo' } else { 'Alpha' }; Sequence = $i }
            }
            {{finishBurst.WaitScript}}
            [pscustomobject]@{ Name = 'Tail'; Lane = 'Bravo'; Sequence = 2500 }
            """;

        try
        {
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => releaseBurst.IsReached && runspace.VisibleResultRows.Count == 2);
            runspace.SelectedResultGrouping = "Lane";
            runspace.SelectedResultSortColumn = "Sequence";
            releaseBurst.Release();
            await worker.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await UiTestHost.WaitForAsync(() => finishBurst.IsReached && runspace.ResultRows.Count == 2500);
            var prior = runspace.GroupedResultsTreeSource!;
            var previousCount = runspace.VisibleResultRows.Count;
            Assert.InRange(previousCount, 2, 512);
            var published = new List<bool>();
            runspace.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(runspace.GroupedResultsTreeSource) && runspace.GroupedResultsTreeSource is { } source)
                {
                    var field = Enumerable.Range(0, source.Columns.Count).Single(i => Equals(source.Columns[i].Tag, "Sequence"));
                    published.Add(source.Columns[field].SortDirection == System.ComponentModel.ListSortDirection.Descending);
                }
            };

            Assert.True(runspace.IsGroupedResultsUpdating);
            Assert.Equal("Arranging captured rows...", workspace.FindControl<TextBlock>("ResultsExplorerSummary")!.Text);
            Assert.Same(prior, runspace.GroupedResultsTreeSource);
            Assert.Equal(previousCount, runspace.VisibleResultRows.Count);
            Assert.False(worker.RanOnDispatcher);

            // Expand and select after capture. Restoration must use the user's latest selection, not the worker's start state.
            prior.Expand(new IndexPath(1));
            prior.RowSelection!.SelectedIndex = new IndexPath(1, 0);
            await UiTestHost.WaitForAsync(() => runspace.SelectedResultRow?.OutputIndex == 1 && runspace.CurrentInspectorRawValue is not null);
            var selected = runspace.CurrentInspectorRawValue;
            Assert.True(direction.Focus());
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            Assert.True(runspace.IsResultSortDescending);
            Assert.True(worker.Request.IsCancellationRequested);
            Assert.Same(prior, runspace.GroupedResultsTreeSource);
            Assert.Equal(1, worker.LargeCallCount);

            finishBurst.Release();
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 2501);
            worker.Release();
            await UiTestHost.WaitForAsync(() => !runspace.IsGroupedResultsUpdating && runspace.VisibleResultRows.Count == 2501);
            Assert.NotEmpty(published);
            Assert.All(published, value => Assert.True(value));
            Assert.Equal(2500, runspace.VisibleResultRows[0].OutputIndex);
            Assert.Equal(1, runspace.SelectedResultRow?.OutputIndex);
            Assert.Same(selected, runspace.CurrentInspectorRawValue);
            var final = runspace.GroupedResultsTreeSource!;
            Assert.True(final.TryGetModelAt(new IndexPath(1), out var bravo));
            Assert.True(bravo!.IsGroupExpanded);
            Assert.Equal("Bravo", bravo.GroupKey);
            Assert.Equal(1251, bravo.GroupItemCount);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "large-grouped-live-results.png", shell.ContentRoot)));

            var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
            TreeDataGridColumnHeader? SequenceHeader() => grid.GetVisualDescendants().OfType<TreeDataGridColumnHeader>()
                .FirstOrDefault(header => Equals(header.Header, "Sequence") && header.IsEffectivelyVisible);
            await UiTestHost.WaitForAsync(() => SequenceHeader() is { Bounds.Width: > 20 });
            var header = SequenceHeader()!;
            var point = header.TranslatePoint(new Point(12, header.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.Shift);
            window.MouseUp(point, MouseButton.Left, RawInputModifiers.Shift);
            await UiTestHost.WaitForAsync(() => !runspace.IsGroupedResultsUpdating && !runspace.IsResultSortDescending &&
                runspace.VisibleResultRows[0].OutputIndex == 0 && SequenceHeader()?.IsFocused == true);
        }
        finally
        {
            if (!releaseBurst.IsReleased) releaseBurst.Release();
            if (!finishBurst.IsReleased) finishBurst.Release();
            worker.Release();
        }
    }

    [AvaloniaFact]
    public async Task NewExecutionRetiresThePreviousArrangementWithoutWaitingForIt()
    {
        using var worker = new BlockedArrangement();
        await using var shell = await LaunchAsync(worker);
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = "1..1200";
        try
        {
            await vm.RunCommandCommand.ExecuteAsync(null);
            await worker.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
            Assert.True(runspace.IsGroupedResultsUpdating);
            runspace.CommandText = "'new history'";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !runspace.IsGroupedResultsUpdating && runspace.VisibleResultRows.Count == 1);
            Assert.True(worker.Request.IsCancellationRequested);
            var published = runspace.GroupedResultsTreeSource;
            worker.Release();
            await worker.Exited.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Same(published, runspace.GroupedResultsTreeSource);
            Assert.Equal("new history", Assert.Single(runspace.ResultRows));
            Assert.Equal("new history", Assert.Single(runspace.VisibleResultRows).Source);
        }
        finally { worker.Release(); }
    }

    private static Task<UiShellHandle> LaunchAsync(BlockedArrangement worker) => UiTestHost.LaunchMainWindowAsync(
        configureServices: services => services.AddSingleton<GroupedResultLayoutBuilder>(worker));

    private sealed class BlockedArrangement : GroupedResultLayoutBuilder, IDisposable
    {
        private readonly ManualResetEventSlim _release = new();
        private int _calls;
        public int LargeCallCount => Volatile.Read(ref _calls);
        public bool RanOnDispatcher { get; private set; }
        public CancellationToken Request { get; private set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Exited { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal override GroupedResultLayout Build(GroupedResultLayoutInput input, CancellationToken token)
        {
            if (input.Table.Rows.Count <= 512 || Interlocked.Increment(ref _calls) != 1) return base.Build(input, token);
            RanOnDispatcher = Dispatcher.UIThread.CheckAccess();
            Request = token;
            Entered.TrySetResult();
            try
            {
                if (!_release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("The test did not release the layout worker.");
                return base.Build(input, CancellationToken.None); // Simulate a result that finished despite cancellation.
            }
            finally { Exited.TrySetResult(); }
        }

        public void Release() => _release.Set();
        public void Dispose() => _release.Dispose();
    }
}
