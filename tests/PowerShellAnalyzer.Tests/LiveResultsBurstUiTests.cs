using System.Diagnostics;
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

public sealed class LiveResultsBurstUiTests(ITestOutputHelper output)
{
    [AvaloniaFact]
    public async Task BackgroundOutputAndCompletionDoNotReplaceForegroundStatus()
    {
        using var barrier = new PipelineTestBarrier();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var first = Assert.Single(shell.ViewModel.Runspaces);
        first.CommandText = $$"""
            Write-Progress -Id 1 -Activity 'Background' -Status 'Working' -PercentComplete 20
            'first'
            {{barrier.WaitScript}}
            'second'
            """;

        try
        {
            await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => barrier.IsReached && first.ResultRows.Count == 1);
            await shell.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
            var second = Assert.IsType<RunspaceTabViewModel>(shell.ViewModel.SelectedRunspace);
            Assert.NotSame(first, second);
            second.CommandText = "'foreground'";
            await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !second.IsBusy && second.ResultRows.Count == 1);
            var foregroundStatus = shell.ViewModel.StatusText;
            Assert.Contains("Completed with 1 output", foregroundStatus, StringComparison.Ordinal);

            barrier.Release();
            await UiTestHost.WaitForAsync(() => !first.IsBusy && first.ResultRows.Count == 2);
            Assert.Contains("Completed with 2 outputs", first.StatusText, StringComparison.Ordinal);
            Assert.Equal(foregroundStatus, shell.ViewModel.StatusText);
        }
        finally
        {
            if (!barrier.IsReleased)
            {
                barrier.Release();
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(10_000)]
    [InlineData(50_000)]
    public async Task ProcessesOccurrencesWithoutReprojectingRowsAndServicesInputMidBurst(int total)
    {
        using var barrier = new PipelineTestBarrier();
        var projector = new CountingProjection();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IResultTableProjectionService>(projector));
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var workspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(shell.Window);
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var direction = workspace.FindControl<ToggleButton>("ResultSortDirectionToggle")!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;

        runspace.CommandText = $$"""
            [pscustomobject]@{ Name = 'row-00000'; Count = 0; Group = 'start' }
            {{barrier.WaitScript}}
            for ($i = 1; $i -lt {{total}}; $i++) {
                if ($i % 500 -eq 0) {
                    Write-Progress -Id 4 -Activity 'Streaming rows' -Status "Row $i" -PercentComplete ([int]($i * 100 / {{total}}))
                    Write-Warning "Reached $i"
                }
                [pscustomobject]@{ Name = 'row-{0:D5}' -f $i; Count = $i; Group = "group-$($i % 4)" }
            }
            Write-Progress -Id 4 -Activity 'Streaming rows' -Completed
            """;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var latency = new List<double>();
        var changedSortDuringBurst = false;
        var burstStarted = Stopwatch.GetTimestamp();
        try
        {
            await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => barrier.IsReached && runspace.VisibleResultRows.Count == 1);
            runspace.SelectedResultGrouping = RunspaceTabViewModel.NoResultGrouping;
            runspace.SelectedResultSortColumn = "Name";
            await UiTestHost.WaitForAsync(() => FindFirstRow(grid) is not null);
            var row = FindFirstRow(grid)!;
            var point = row.TranslatePoint(new Point(64, row.Bounds.Height / 2), shell.Window)!.Value;
            shell.Window.MouseDown(point, MouseButton.Left);
            shell.Window.MouseUp(point, MouseButton.Left);
            await UiTestHost.WaitForAsync(() => runspace.SelectedResultRow?.OutputIndex == 0);

            burstStarted = Stopwatch.GetTimestamp();
            barrier.Release();
            await Task.Run(async () =>
            {
                while (true)
                {
                    var posted = Stopwatch.GetTimestamp();
                    var busy = await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (runspace.IsBusy && runspace.ResultRows.Count >= 2 && runspace.ResultRows.Count < total)
                        {
                            latency.Add(Stopwatch.GetElapsedTime(posted).TotalMilliseconds);
                            if (!changedSortDuringBurst && runspace.ResultRows.Count >= 128)
                            {
                                if (direction.Focus())
                                {
                                    shell.Window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                                    shell.Window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                                    changedSortDuringBurst = runspace.IsResultSortDescending;
                                }
                            }
                        }
                        return runspace.IsBusy;
                    }, DispatcherPriority.Input).GetTask().WaitAsync(timeout.Token);
                    if (!busy)
                    {
                        break;
                    }
                    await Task.Delay(10, timeout.Token);
                }
            }, timeout.Token);
        }
        finally
        {
            if (!barrier.IsReleased)
            {
                barrier.Release();
            }
        }

        await UiTestHost.WaitForAsync(() => runspace.VisibleResultRows.Count == total &&
            runspace.HierarchicalResultsTreeSource?.Items.Count() == total);
        var rows = runspace.VisibleResultRows.OrderBy(item => item.OutputIndex).ToArray();
        Assert.Equal(total, runspace.ResultRows.Count);
        Assert.Equal(total, rows.Length);
        Assert.Equal(total, projector.ProjectedRows);
        Assert.True(changedSortDuringBurst);
        Assert.Equal(0, runspace.SelectedResultRow?.OutputIndex);
        Assert.Same(rows[0].Source, runspace.CurrentInspectorRawValue);
        for (var index = 0; index < rows.Length; index++)
        {
            Assert.Equal(index, rows[index].OutputIndex);
            Assert.Equal($"row-{index:D5}", rows[index]["Name"]);
        }

        Assert.NotEmpty(latency);
        latency.Sort();
        var p95 = latency[(int)Math.Ceiling(latency.Count * 0.95) - 1];
        output.WriteLine($"{total:N0} live rows: {Stopwatch.GetElapsedTime(burstStarted).TotalSeconds:F2}s; " +
            $"{latency.Count} mid-burst input-priority probes, p95 {p95:F1}ms, max {latency[^1]:F1}ms.");
    }

    private static TreeDataGridRow? FindFirstRow(TreeDataGrid grid) =>
        grid.GetVisualDescendants().OfType<TreeDataGridRow>()
            .FirstOrDefault(row => row.IsEffectivelyVisible && row.Model is ResultTreeNodeViewModel { Row.OutputIndex: 0 });

    [AvaloniaFact]
    public async Task StopDuringSustainedOutputKeepsCapturedRowsAndRunsTheNextCommand()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var window = shell.Window;
        var workspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(window);
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var stop = workspace.FindControl<Button>("CommandStopButton")!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.SelectedResultGrouping = RunspaceTabViewModel.NoResultGrouping;
        runspace.CommandText = """
            for ($i = 0; $i -lt 1000000; $i++) {
                if ($i % 128 -eq 0) {
                    Write-Progress -Activity 'Reading sensor data' -Status "Captured $i samples"
                }
                [pscustomobject]@{
                    Sequence = $i
                    Sensor = 'Relay {0:D2}' -f ($i % 8)
                    Temperature = 18 + ($i % 93) / 10.0
                    State = if ($i % 11 -eq 0) { 'Monitor' } else { 'Nominal' }
                }
            }
            """;

        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsBusy && runspace.ResultRows.Count >= 256 &&
            runspace.ProgressText.Contains("Reading sensor data", StringComparison.Ordinal) &&
            FindFirstRow(grid) is not null);
        var observed = runspace.ResultRows.Count;
        Assert.True(stop.Focus());
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy &&
            runspace.VisibleResultRows.Count == runspace.ResultRows.Count);
        Assert.False(runspace.HasProgress);
        Assert.InRange(runspace.ResultRows.Count, observed, 999_999);
        Assert.Equal(Enumerable.Range(0, runspace.ResultRows.Count), runspace.VisibleResultRows.Select(row => row.OutputIndex).Order());

        var first = FindFirstRow(grid)!;
        var target = first.TranslatePoint(new Point(72, first.Bounds.Height / 2), window)!.Value;
        window.MouseDown(target, MouseButton.Left);
        window.MouseUp(target, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => runspace.SelectedResultRow?.OutputIndex == 0);
        var snapshot = await UiTestHost.CaptureAsync(window, "sustained-pipeline-partial-results.png", shell.ContentRoot);
        Assert.True(new FileInfo(snapshot).Length > 0);
        output.WriteLine($"Headless screenshot: {snapshot}");

        runspace.CommandText = "'Ready for the next command'";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 1);
        Assert.Equal("Ready for the next command", Assert.Single(runspace.ResultRows));
    }

    private sealed class CountingProjection : IResultTableProjectionService
    {
        private readonly ResultTableProjectionService _inner = new();
        public int ProjectedRows { get; private set; }

        public ResultTableProjection Project(IEnumerable<object?> values) => Append(null, values);

        public ResultTableProjection Append(ResultTableProjection? previous, IEnumerable<object?> values)
        {
            var projection = _inner.Append(previous, values);
            ProjectedRows += projection.Rows.Count - (previous?.Rows.Count ?? 0);
            return projection;
        }
    }
}
