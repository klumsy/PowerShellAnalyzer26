using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class RichOutputProjectionUiTests
{
    [AvaloniaFact]
    public async Task SlowTableAndChartDoNotBlockInputOrPublishIntoTheNextExecution()
    {
        using var table = new WorkerGate();
        using var chart = new WorkerGate();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
        {
            services.AddSingleton<IResultTableProjectionService>(new GatedTable(table));
            services.AddSingleton<IChartProjectionService>(new GatedChart(chart));
        });
        var window = shell.Window;
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var deadline = TestContext.Current.CancellationToken;
        try
        {
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Chart;
            runspace.CommandText = "101; 102";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await Task.WhenAll(table.Started.Task, chart.Started.Task).WaitAsync(TimeSpan.FromSeconds(5), deadline);
            Assert.False(table.RanOnDispatcher);
            Assert.False(chart.RanOnDispatcher);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Assert.True(command.Focus());
                window.KeyTextInput("201; 202");
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            }, DispatcherPriority.Input).GetTask().WaitAsync(TimeSpan.FromSeconds(2), deadline);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 2 &&
                runspace.VisibleResultRows.Any(row => Equals(201, row.Source)) &&
                runspace.ChartTotal == 403);
            Assert.False(table.Released);
            Assert.False(chart.Released);

            table.Release();
            chart.Release();
            await Task.WhenAll(table.Leaving.Task, chart.Leaving.Task).WaitAsync(TimeSpan.FromSeconds(5), deadline);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(new object?[] {201, 202}, runspace.ResultRows.ToArray());
            Assert.All(runspace.VisibleResultRows, row => Assert.InRange(Assert.IsType<int>(row.Source), 201, 202));
            Assert.Equal(403, runspace.ChartTotal);
        }
        finally
        {
            table.Release();
            chart.Release();
        }
    }

    [AvaloniaFact]
    public async Task HierarchyExpansionIsDemandDrivenAndDoesNotReopenACollapsedRow()
    {
        using var worker = new WorkerGate();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var grid = workspace.FindControl<TreeDataGrid>("HierarchicalResultsTreeGrid")!;
        var source = runspace.HierarchicalResultsTreeSource!;
        var starts = 0;
        var root = new HierarchicalResultNodeViewModel("0", "Fixture", "[1 item]", "outer", _ =>
        {
            Interlocked.Increment(ref starts);
            worker.Wait();
            return [new HierarchicalResultNodeViewModel("Field", "String", "ready", "ready")];
        });
        var roots = Assert.IsAssignableFrom<IList<HierarchicalResultNodeViewModel>>(source.Items);
        roots.Add(root);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.IsHierarchicalResultsMode = true;
        await UiTestHost.WaitForAsync(() => VisibleRow(root) is not null);
        var viewRow = VisibleRow(root)!;
        var position = viewRow.TranslatePoint(new Point(54, viewRow.Bounds.Height / 2), window)!.Value;
        window.MouseDown(position, MouseButton.Left);
        window.MouseUp(position, MouseButton.Left);
        Assert.Same(root, source.RowSelection!.SelectedItem);
        Assert.Equal(0, starts);

        try
        {
            Press(Key.Right, PhysicalKey.ArrowRight);
            await worker.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(worker.RanOnDispatcher);
            Assert.True(Assert.Single(root.Children).IsPlaceholder);

            Press(Key.Left, PhysicalKey.ArrowLeft);
            Press(Key.Right, PhysicalKey.ArrowRight);
            Press(Key.Left, PhysicalKey.ArrowLeft);
            Assert.Equal(1, starts);
            Assert.Single(source.Rows);
            worker.Release();
            await UiTestHost.WaitForAsync(() => root.Children.Any(node => !node.IsPlaceholder));
            Assert.Single(source.Rows);
            Assert.Same(root, source.RowSelection.SelectedItem);

            Press(Key.Right, PhysicalKey.ArrowRight);
            var child = Assert.Single(root.Children);
            await UiTestHost.WaitForAsync(() => VisibleRow(child) is not null);
            Assert.Same(root, source.RowSelection.SelectedItem);
            Assert.Equal(1, starts);
        }
        finally
        {
            worker.Release();
        }

        TreeDataGridRow? VisibleRow(HierarchicalResultNodeViewModel node) => grid.GetVisualDescendants()
            .OfType<TreeDataGridRow>().FirstOrDefault(row => row.IsEffectivelyVisible && ReferenceEquals(row.Model, node));

        void Press(Key key, PhysicalKey physical)
        {
            window.KeyPress(key, RawInputModifiers.None, physical, null);
            window.KeyRelease(key, RawInputModifiers.None, physical, null);
        }
    }

    private sealed class WorkerGate : IDisposable
    {
        private readonly ManualResetEventSlim _release = new();
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Leaving { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool RanOnDispatcher { get; private set; }
        public bool Released => _release.IsSet;

        public void Wait()
        {
            RanOnDispatcher = Dispatcher.UIThread.CheckAccess();
            Started.TrySetResult();
            if (!_release.Wait(TimeSpan.FromSeconds(6)))
            {
                throw new TimeoutException("Projection did not receive its test release.");
            }
            Leaving.TrySetResult();
        }

        public void Release() => _release.Set();
        public void Dispose() => _release.Dispose();
    }

    private sealed class GatedTable(WorkerGate gate) : IResultTableProjectionService
    {
        private readonly ResultTableProjectionService _inner = new();
        public ResultTableProjection Project(IEnumerable<object?> values) => Append(null, values);

        public ResultTableProjection Append(ResultTableProjection? previous, IEnumerable<object?> values)
        {
            var items = values.ToArray();
            if (items.Contains(101))
            {
                gate.Wait();
            }
            return _inner.Append(previous, items);
        }
    }

    private sealed class GatedChart(WorkerGate gate) : IChartProjectionService
    {
        public ChartProjection ProjectCaptured(string title, IReadOnlyList<ResultTableRow> rows,
            string? labelColumn, IReadOnlyList<string> measureColumns, ChartBubbleColumns? bubble = null) =>
            new ChartProjectionService().ProjectCaptured(title, rows, labelColumn, measureColumns, bubble);

        public ChartProjection Project(IEnumerable<object?> values)
        {
            var items = values.ToArray();
            if (items.Contains(101))
            {
                gate.Wait();
            }
            return new ChartProjectionService().Project(items);
        }
    }
}
