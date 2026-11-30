using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorCollectionPagingRaceTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [AvaloniaFact]
    public Task RunspaceRoundTripRejectsTheInFlightPageEvenWithTheSameSnapshotAndMarker() =>
        AssertRetiredPageCanBeRetriedAsync(reprojectFilter: false);

    [AvaloniaFact]
    public Task FilterRoundTripRejectsTheInFlightPageAndRequiresTheReprojectedMarker() =>
        AssertRetiredPageCanBeRetriedAsync(reprojectFilter: true);

    private static async Task AssertRetiredPageCanBeRetriedAsync(bool reprojectFilter)
    {
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        RunspaceTabViewModel? peer = null;
        if (!reprojectFilter)
        {
            await vm.NewRunspaceCommand.ExecuteAsync(null);
            peer = Assert.Single(vm.Runspaces, candidate => !ReferenceEquals(candidate, runspace));
            vm.SelectedRunspace = runspace;
        }

        var first = new ObjectInspectionNode("[0]", "String", "initial item", [], "$[0]");
        var next = new ObjectInspectionNode("[1]", "String", "next item", [], "$[1]");
        var continuation = new GatedContinuation(new([next], null));
        var collection = new ObjectInspectionNode("String[]", "String[]", "[2 items]", [first], "$")
        {
            CollectionContinuation = continuation,
            HasCapturedCollectionItems = true
        };
        var snapshot = new ObjectInspectionSnapshot("collection", [], [collection], "String[]", "collection", false);
        var target = new InspectorTargetViewModel("collection", new[] { "initial item", "next item" },
            "Output", "String[]", "collection fixture");
        runspace.InspectedTarget = target;
        runspace.CurrentInspectorSnapshot = snapshot;
        runspace.CurrentInspectorRawValue = target.RawValue;
        runspace.ProjectInspectorTree(string.Empty);
        var originalBranch = Assert.Single(runspace.PropertyTree);
        var originalMarker = AssertInitialPage(originalBranch, continuation);

        Assert.True(Dispatcher.UIThread.CheckAccess());
        var pending = vm.LoadInspectorCollectionPageAsync(runspace, originalMarker);
        Task<bool>? retry = null;
        try
        {
            Assert.False(await continuation.First.Entered.Task.WaitAsync(Timeout, token));
            Assert.False(pending.IsCompleted);
            Assert.Same(originalMarker, runspace.InspectorCollectionPageRequest);
            Assert.True(originalMarker.IsLoadingCollectionPage);
            Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);

            if (reprojectFilter)
            {
                runspace.InspectorSearchText = "initial item";
                Assert.Equal("$[0]", Assert.Single(Assert.Single(runspace.PropertyTree).Children).CapturedPath);
                runspace.InspectorSearchText = string.Empty;
            }
            else
            {
                vm.SelectedRunspace = peer;
                Assert.Same(peer, vm.SelectedRunspace);
                vm.SelectedRunspace = runspace;
            }

            Assert.Same(runspace, vm.SelectedRunspace);
            Assert.Same(target, runspace.InspectedTarget);
            Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
            var currentBranch = Assert.Single(runspace.PropertyTree);
            var currentMarker = AssertInitialPage(currentBranch, continuation);
            if (reprojectFilter)
            {
                Assert.NotSame(originalBranch, currentBranch);
                Assert.NotSame(originalMarker, currentMarker);
                Assert.False(currentMarker.IsLoadingCollectionPage);
            }
            else
            {
                Assert.Same(originalBranch, currentBranch);
                Assert.Same(originalMarker, currentMarker);
            }

            Assert.Same(originalMarker, runspace.InspectorCollectionPageRequest);
            Assert.False(pending.IsCompleted);
            continuation.First.Release();
            Assert.False(await pending.WaitAsync(Timeout, token));
            Assert.Null(runspace.InspectorCollectionPageRequest);
            Assert.False(originalMarker.IsLoadingCollectionPage);
            Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
            Assert.Same(currentBranch, Assert.Single(runspace.PropertyTree));
            Assert.Same(currentMarker, AssertInitialPage(currentBranch, continuation));
            Assert.Same(originalMarker, AssertInitialPage(originalBranch, continuation));
            if (reprojectFilter)
            {
                Assert.False(await vm.LoadInspectorCollectionPageAsync(runspace, originalMarker).WaitAsync(Timeout, token));
            }
            Assert.Equal(1, continuation.Calls);

            retry = vm.LoadInspectorCollectionPageAsync(runspace, currentMarker);
            Assert.False(await continuation.Retry.Entered.Task.WaitAsync(Timeout, token));
            Assert.False(retry.IsCompleted);
            Assert.Same(currentMarker, runspace.InspectorCollectionPageRequest);
            Assert.True(currentMarker.IsLoadingCollectionPage);
            Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);

            continuation.Retry.Release();
            Assert.True(await retry.WaitAsync(Timeout, token));
            Assert.Null(runspace.InspectorCollectionPageRequest);
            Assert.False(currentMarker.IsLoadingCollectionPage);
            Assert.Equal(2, continuation.Calls);
            Assert.Equal(new (string?, string)[] { ("$[0]", "initial item"), ("$[1]", "next item") },
                Assert.Single(runspace.PropertyTree).Children.Select(node => (node.CapturedPath, node.DisplayValue)));
            var updated = runspace.CurrentInspectorSnapshot;
            Assert.NotNull(updated);
            Assert.NotSame(snapshot, updated);
            var updatedCollection = Assert.Single(updated.Tree);
            Assert.Equal(new[] { first, next }, updatedCollection.Children);
            Assert.Null(updatedCollection.CollectionContinuation);
            if (reprojectFilter)
            {
                Assert.Same(originalMarker, AssertInitialPage(originalBranch, continuation));
            }
        }
        finally
        {
            continuation.First.Release();
            continuation.Retry.Release();
            await pending.WaitAsync(Timeout);
            if (retry is not null)
            {
                await retry.WaitAsync(Timeout);
            }
        }
    }

    private static PropertyNodeViewModel AssertInitialPage(PropertyNodeViewModel branch, GatedContinuation continuation)
    {
        Assert.Equal("$", branch.CapturedPath);
        Assert.Equal(2, branch.Children.Count);
        Assert.Equal("$[0]", branch.Children[0].CapturedPath);
        var marker = branch.Children[1];
        Assert.Null(marker.CapturedPath);
        Assert.Same(continuation, marker.CollectionContinuation);
        return marker;
    }

    private sealed class GatedContinuation(ObjectInspectionCollectionPage page) : IObjectInspectionCollectionContinuation
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public ReadGate First { get; } = new();
        public ReadGate Retry { get; } = new();

        public ObjectInspectionCollectionPage ReadNext()
        {
            var gate = Interlocked.Increment(ref _calls) switch
            {
                1 => First,
                2 => Retry,
                _ => throw new InvalidOperationException("Unexpected continuation call.")
            };
            gate.Entered.SetResult(Dispatcher.UIThread.CheckAccess());
            gate.WaitForRelease();
            return page;
        }
    }

    private sealed class ReadGate
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _released.TrySetResult();
        public void WaitForRelease() => _released.Task.WaitAsync(Timeout).GetAwaiter().GetResult();
    }
}
