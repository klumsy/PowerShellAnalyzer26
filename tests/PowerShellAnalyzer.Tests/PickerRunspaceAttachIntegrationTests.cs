using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class PickerRunspaceAttachIntegrationTests
{
    [Fact]
    public async Task SecondPickerCannotClaimAnActiveTargetAndStoppingTheControllerLeavesTheChildRunning()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var child = new AttachedRunspaceFixture();
        await using var controller = new PowerShellSession("picker-controller");
        await using var second = new PowerShellSession("other-controller");
        try
        {
            await child.AttachGate.WaitForEntryAsync(token);
            var request = CreateRequest(child.InstanceId, child.NativeId);
            var firstEvents = await controller.ExecuteAsync(request, token);
            await child.WaitForAttachAsync(token);
            await foreach (var entry in firstEvents.ReadAllAsync(token))
            {
                Assert.IsNotType<ExecutionCompletedEvent>(entry);
                if (entry is InformationReceivedEvent notice && notice.Text.Contains("Waiting for the next PowerShell statement", StringComparison.Ordinal))
                {
                    break;
                }
            }
            var rejected = await ReadOutcomeAsync(await second.ExecuteAsync(request, token), token);
            Assert.Contains(rejected.Summary.Errors, error => error.Contains("active attach", StringComparison.Ordinal));
            Assert.True(child.IsAttached);
            Assert.False(child.TailGate.HasEntered);
            await controller.StopAsync(token).WaitAsync(token);
            var finished = await ReadOutcomeAsync(firstEvents, token);
            Assert.True(finished.Summary.WasStopped);
            Assert.False(child.IsAttached);
            var lateStops = 0;
            child.ObserveDebuggerStops(() => Interlocked.Increment(ref lateStops));
            child.ReleaseGates();
            await child.Invocation.WaitAsync(token);
            Assert.Equal("child-tail", Assert.Single(child.Output).BaseObject);
            Assert.Equal(0, Volatile.Read(ref lateStops));
        }
        finally
        {
            child.ReleaseGates();
            await controller.StopAsync().WaitAsync(TimeSpan.FromSeconds(4));
        }
    }

    [Fact]
    public async Task StaleOrOwnedIdentitiesNeverStartAnotherDebugger()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var child = new AttachedRunspaceFixture();
        await using var controller = new PowerShellSession("picker-stale-controller");
        await using var owned = new PowerShellSession("other-PSA-owner");
        using var ownedGate = new AttachedRunspaceFixture.InvocationGate();
        try
        {
            await child.AttachGate.WaitForEntryAsync(token);
            await RequireRejectedAsync(CreateRequest(child.InstanceId, child.NativeId + 1));
            await RequireRejectedAsync(CreateRequest(Guid.NewGuid(), child.NativeId));
            owned.NativeRunspace.SessionStateProxy.SetVariable("psaOwnedGate", ownedGate);
            var ownerEvents = await owned.ExecuteAsync(new ExecutionRequest("$psaOwnedGate.Enter(); 'owner complete'"), token);
            await ownedGate.WaitForEntryAsync(token);
            await using var manager = new PowerShellSessionManager(new Application.Services.ObjectInspectionService());
            var ownedRow = Assert.Single(await manager.DiscoverLocalRunspacesAsync(token),
                row => row.InstanceId == owned.ActiveLocalRunspaceId);
            Assert.Equal(LocalRunspaceOwnership.OtherAnalyzerSession, ownedRow.Ownership);
            Assert.Equal("Busy", ownedRow.Availability);
            Assert.False(ownedRow.CanAttach);
            await RequireRejectedAsync(CreateRequest(ownedRow.InstanceId, ownedRow.NativeId));
            Assert.False(owned.NativeRunspace.IsRemoteDebuggerAttached);
            ownedGate.Release();
            Assert.Empty((await ReadOutcomeAsync(ownerEvents, token)).Summary.Errors);
            Assert.False(child.IsAttached);
            Assert.False(child.TailGate.HasEntered);
            child.ReleaseGates();
            await child.Invocation.WaitAsync(token);
            await RequireRejectedAsync(CreateRequest(child.InstanceId, child.NativeId));
        }
        finally
        {
            ownedGate.Release();
            child.ReleaseGates();
            await controller.StopAsync().WaitAsync(TimeSpan.FromSeconds(4));
        }

        async Task RequireRejectedAsync(ExecutionRequest request)
        {
            var outcome = await ReadOutcomeAsync(await controller.ExecuteAsync(request, token), token);
            Assert.Contains(outcome.Summary.Errors, error => error.Contains("no longer an attachable local target", StringComparison.Ordinal));
        }
    }

    private static ExecutionRequest CreateRequest(Guid id, int nativeId) =>
        new("throw 'display text must never execute'", AddToHistory: false) { LocalRunspaceAttach = new(id, nativeId) };

    private static CancellationTokenSource Deadline()
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(16));
        return deadline;
    }

    private static async Task<ExecutionCompletedEvent> ReadOutcomeAsync(ChannelReader<SessionEvent> stream, CancellationToken token)
    {
        await foreach (var entry in stream.ReadAllAsync(token))
        {
            Assert.IsNotType<DebuggerStoppedEvent>(entry);
            if (entry is ExecutionCompletedEvent complete)
            {
                return complete;
            }
        }
        throw new InvalidOperationException("Execution completion was not delivered.");
    }
}
