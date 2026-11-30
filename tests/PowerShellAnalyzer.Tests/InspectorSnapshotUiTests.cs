using System.Management.Automation;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorSnapshotUiTests
{
    [AvaloniaFact]
    public async Task BusyInspectionDoesNotWaitForThePipelineOrPublishAReplacedSelection()
    {
        using var pipeline = new PipelineTestBarrier();
        using var projection = new GatedProjection();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IObjectInspectionService>(projection));
        var vm = shell.ViewModel;
        var runspace = vm.SelectedRunspace!;
        var filter = UiTestHost.FindRequiredDescendant<TextBox>(shell.Window, "InspectorPropertyFilter");
        var load = UiTestHost.FindRequiredDescendant<TextBlock>(shell.Window, "InspectorLoadStatus");
        var previous = CreateTarget("Previous command");
        var first = CreateTarget("First");
        var second = CreateTarget("Second");
        runspace.InspectorTargets.Add(previous);
        projection.BlockedTarget = first.RawValue;
        runspace.CommandText = pipeline.WaitScript;

        try
        {
            await vm.RunCommandCommand.ExecuteAsync(null);
            // Wait for the UI to apply ExecutionStarted and clear the previous targets.
            await UiTestHost.WaitForAsync(() => runspace.IsBusy && pipeline.IsReached &&
                !runspace.InspectorTargets.Contains(previous));
            runspace.InspectorTargets.Add(first);
            runspace.InspectorTargets.Add(second);
            runspace.SelectedInspectorTarget = first;
            await projection.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(projection.WasOnDispatcher);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Assert.True(filter.Focus());
                shell.Window.KeyTextInput("Ident");
                runspace.SelectedInspectorTarget = second;
            }, DispatcherPriority.Input).GetTask().WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

            await UiTestHost.WaitForAsync(() => HasRow("Second", preview: true));
            Assert.Contains("Preview only", load.Text);
            Assert.False(Assert.Single(runspace.InspectorEntries).IsEditable);
            Assert.True(projection.BlockedToken.IsCancellationRequested);
            Assert.False(pipeline.IsReleased);

            projection.Release();
            await projection.Returning.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
        finally
        {
            projection.Release();
            pipeline.Release();
        }

        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && HasRow("Second", preview: false));
        Assert.False(load.IsEffectivelyVisible);
        Assert.True(Assert.Single(runspace.InspectorEntries).IsEditable);
        var snapshot = runspace.CurrentInspectorSnapshot;
        var reads = projection.TotalReads;
        filter.Text = "no matching property";
        await UiTestHost.WaitForAsync(() => runspace.InspectorEntries.Count == 0);
        filter.Text = "Ident";
        await UiTestHost.WaitForAsync(() => HasRow("Second", preview: false));
        Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
        Assert.Equal(reads, projection.TotalReads);

        bool HasRow(string value, bool preview) => runspace.CurrentInspectorSnapshot?.IsPreview == preview &&
            runspace.InspectorEntries.SingleOrDefault()?.DisplayValue == value;
    }

    [AvaloniaFact]
    public async Task ShutdownNeverLeavesADisposedInspectionPublishedWhileTheUiIsBusy()
    {
        using var pipeline = new PipelineTestBarrier();
        using var projection = new GatedProjection();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IObjectInspectionService>(projection));
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var previous = CreateTarget("Previous command");
        var target = CreateTarget("Finishing while the workbench closes");
        runspace.InspectorTargets.Add(previous);
        projection.BlockedTarget = target.RawValue;
        runspace.CommandText = pipeline.WaitScript;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsBusy && pipeline.IsReached &&
            !runspace.InspectorTargets.Contains(previous));
        runspace.InspectorTargets.Add(target);
        runspace.SelectedInspectorTarget = target;
        var timeout = TimeSpan.FromSeconds(4);
        var token = TestContext.Current.CancellationToken;
        Task? shutdown = null;
        try
        {
            await projection.Entered.Task.WaitAsync(timeout, token);
            var closing = typeof(MainWindowViewModel).GetField("_isDisposing", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                // The background shutdown queues UI cancellation, but this turn keeps the slot published.
                var request = Assert.IsType<CancellationTokenSource>(runspace.InspectionRequest);
                shutdown = Task.Run(async () => await vm.DisposeAsync(), token);
                Assert.True(SpinWait.SpinUntil(() => closing.GetValue(vm) is true, timeout));
                projection.Release();
                Assert.True(SpinWait.SpinUntil(() => projection.Returning.Task.IsCompletedSuccessfully, timeout));
                Assert.False(SpinWait.SpinUntil(() => IsDisposed(request), TimeSpan.FromMilliseconds(350)));
                Assert.Same(request, runspace.InspectionRequest);
            });
        }
        finally
        {
            projection.Release();
            pipeline.Release();
            if (shutdown is not null)
            {
                await shutdown.WaitAsync(timeout, token);
            }
        }
        Assert.Null(runspace.InspectionRequest);
        Assert.Null(runspace.CurrentInspectorSnapshot);
        Assert.True(projection.BlockedToken.IsCancellationRequested);

        static bool IsDisposed(CancellationTokenSource source)
        {
            try
            {
                _ = source.Token;
                return false;
            }
            catch (ObjectDisposedException)
            {
                return true;
            }
        }
    }

    [AvaloniaFact]
    public async Task LateCallerPreviewCannotOverwriteAnActiveFrameTarget()
    {
        using var projection = new GatedProjection();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IObjectInspectionService>(projection));
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var token = TestContext.Current.CancellationToken;
        var path = TestPaths.GetFixturePath("paused-inspector-targets.ps1");
        await shell.ViewModel.OpenDocumentFromPathAsync(path);
        Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(path, 6, cancellationToken: token));
        await shell.ViewModel.DebugDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.SelectedCallStackFrame is not null);

        try
        {
            var active = runspace.SelectedCallStackFrame!;
            runspace.SelectedDebuggerLocal = Assert.Single(runspace.DebuggerLocals, local => local.Name == "activeRecord");
            await UiTestHost.WaitForAsync(() => runspace.InspectorEntries.Any(entry => entry.Name == "Status" && entry.IsEditable));
            var target = runspace.SelectedInspectorTarget;
            runspace.SelectedCallStackFrame = Assert.Single(runspace.CallStackFrames,
                frame => frame.FrameInfo.FunctionName == "Invoke-InspectorCaller");
            var caller = Assert.Single(runspace.DebuggerLocals, local => local.Name == "callerRecord");
            projection.BlockedTarget = caller.RawValue;
            runspace.SelectedDebuggerLocal = caller;
            await projection.Entered.Task.WaitAsync(TimeSpan.FromSeconds(4), token);

            runspace.SelectedCallStackFrame = active;
            runspace.SelectedInspectorTarget = target;
            Assert.True(projection.BlockedToken.IsCancellationRequested);
            Assert.DoesNotContain(runspace.InspectorEntries, entry => entry.Name == "Owner");
            projection.Release();
            await projection.Returning.Task.WaitAsync(TimeSpan.FromSeconds(4), token);
            await UiTestHost.WaitForAsync(() => runspace.InspectorEntries.Any(entry => entry.Name == "Status" && entry.IsEditable));
            Assert.Same(target, runspace.SelectedInspectorTarget);
            Assert.DoesNotContain(runspace.InspectorEntries, entry => entry.Name == "Owner");
        }
        finally
        {
            projection.Release();
            await shell.ViewModel.StopCommand.ExecuteAsync(null);
        }
    }

    private static InspectorTargetViewModel CreateTarget(string name)
    {
        var value = new PSObject();
        value.Properties.Add(new PSNoteProperty("Identity", name));
        return new InspectorTargetViewModel(name, value, "Output", "Fixture", name);
    }

    private sealed class GatedProjection : IObjectInspectionService, IDisposable
    {
        private readonly ObjectInspectionService _inner = new();
        private readonly ManualResetEventSlim _release = new();
        private int _totalReads;
        public int TotalReads => Volatile.Read(ref _totalReads);
        public object? BlockedTarget { get; set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Returning { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken BlockedToken { get; private set; }
        public bool WasOnDispatcher { get; private set; }

        public ObjectInspectionSnapshot Inspect(object value, int maxDepth = 3, int maxChildren = 20,
            bool previewOnly = false, CancellationToken cancellationToken = default, bool evaluateDeferred = true)
        {
            Interlocked.Increment(ref _totalReads);
            if (previewOnly && ReferenceEquals(BlockedTarget, value))
            {
                BlockedToken = cancellationToken;
                WasOnDispatcher = Dispatcher.UIThread.CheckAccess();
                Entered.TrySetResult();
                if (!_release.Wait(TimeSpan.FromSeconds(5)))
                {
                    throw new TimeoutException("Test did not release the inspection gate.");
                }
                var stale = _inner.Inspect(value, maxDepth, maxChildren, previewOnly: true);
                Returning.TrySetResult();
                return stale;
            }

            return _inner.Inspect(value, maxDepth, maxChildren, previewOnly, cancellationToken, evaluateDeferred);
        }

        public ObjectInspectionSnapshot? ReadDeferredProperty(object value, ObjectInspectionSnapshot snapshot, string propertyName,
            CancellationToken cancellationToken = default) =>
            _inner.ReadDeferredProperty(value, snapshot, propertyName, cancellationToken);

        public void Release() => _release.Set();
        public void Dispose() => _release.Dispose();
    }
}
