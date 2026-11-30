using System.Management.Automation.Runspaces;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class LocalRunspaceDiscoveryIntegrationTests
{
    [Fact]
    public async Task IdentifiesExactOwnersAndDoesNotRetainClosedOrUnmanagedTargets()
    {
        var token = TestContext.Current.CancellationToken;
        await using var manager = new PowerShellSessionManager(new ObjectInspectionService());
        var first = await manager.CreateSessionAsync("duplicate", token);
        var second = await manager.CreateSessionAsync("duplicate", token);
        var firstId = Assert.IsType<Guid>(first.ActiveLocalRunspaceId);
        var secondId = Assert.IsType<Guid>(second.ActiveLocalRunspaceId);
        var originalRows = await manager.DiscoverLocalRunspacesAsync(token);
        using var independent = RunspaceFactory.CreateRunspace(InitialSessionState.CreateDefault2());
        independent.Open();
        independent.Name = Assert.Single(originalRows, row => row.InstanceId == firstId).Name;

        var rows = await manager.DiscoverLocalRunspacesAsync(token);
        Assert.Equal(2, rows.Count(row => row.Ownership == LocalRunspaceOwnership.WorkbenchTab));
        foreach (var ownedId in new[] { firstId, secondId })
        {
            var row = Assert.Single(rows, row => row.InstanceId == ownedId);
            Assert.Equal(Assert.Single(originalRows, original => original.InstanceId == ownedId).NativeId, row.NativeId);
            Assert.Equal(("Opened", "Available", LocalRunspaceOwnership.WorkbenchTab, "duplicate"),
                (row.State, row.Availability, row.Ownership, row.OwnerName));
        }
        var external = Assert.Single(rows, row => row.InstanceId == independent.InstanceId);
        Assert.Equal((independent.Id, independent.Name, LocalRunspaceOwnership.Unmanaged, null),
            (external.NativeId, external.Name, external.Ownership, external.OwnerName));

        await first.DisposeAsync();
        Assert.Null(first.ActiveLocalRunspaceId);
        rows = await manager.DiscoverLocalRunspacesAsync(token);
        Assert.DoesNotContain(rows, row => row.InstanceId == firstId);
        Assert.Single(rows, row => row.Ownership == LocalRunspaceOwnership.WorkbenchTab);
        Assert.Contains(rows, row => row.InstanceId == independent.InstanceId && row.Ownership == LocalRunspaceOwnership.Unmanaged);

        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.DiscoverLocalRunspacesAsync(canceled.Token));
    }

    [Fact]
    public async Task CanRefreshWhileTheOwningRunspaceIsBusyOrStoppedWithoutChangingItsExecution()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var token = timeout.Token;
        await using var manager = new PowerShellSessionManager(new ObjectInspectionService());
        using var gate = new DebuggerPauseTestGate();
        var session = await manager.CreateSessionAsync("discovery target", token);
        var id = Assert.IsType<Guid>(session.ActiveLocalRunspaceId);
        var reader = await session.ExecuteAsync(new ExecutionRequest($"{gate.Call}\n$answer = 41\n$answer + 1"), token);
        try
        {
            await gate.Entered.WaitAsync(token);
            var busy = Assert.Single(await manager.DiscoverLocalRunspacesAsync(token), row => row.InstanceId == id);
            Assert.Equal((LocalRunspaceOwnership.WorkbenchTab, "Opened", "Busy"), (busy.Ownership, busy.State, busy.Availability));

            Assert.True(await session.RequestDebuggerPauseAsync(token));
            gate.Release();
            DebuggerStoppedEvent? stopped = null;
            await foreach (var item in reader.ReadAllAsync(token))
            {
                if (item is DebuggerStoppedEvent stop)
                {
                    stopped = stop;
                    break;
                }
            }
            Assert.True(stopped?.StopInfo.WasPauseRequested);
            var paused = Assert.Single(await manager.DiscoverLocalRunspacesAsync(token), row => row.InstanceId == id);
            Assert.Equal((LocalRunspaceOwnership.WorkbenchTab, "Opened", "discovery target"), (paused.Ownership, paused.State, paused.OwnerName));
            Assert.False(reader.Completion.IsCompleted);

            await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
            ExecutionSummary? summary = null;
            await foreach (var item in reader.ReadAllAsync(token))
            {
                if (item is ExecutionCompletedEvent completed)
                {
                    summary = completed.Summary;
                }
            }
            Assert.NotNull(summary);
            Assert.Equal(42, Assert.Single(summary.OutputObjects));
            Assert.Empty(summary.Errors);
        }
        finally
        {
            gate.Release();
        }
    }

    [Fact]
    public async Task ASessionBeingDisposedIsNotAnAvailableOwner()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var token = timeout.Token;
        await using var manager = new PowerShellSessionManager(new ObjectInspectionService());
        using var gate = new DebuggerPauseTestGate();
        var session = await manager.CreateSessionAsync("retiring tab", token);
        var id = Assert.IsType<Guid>(session.ActiveLocalRunspaceId);
        _ = await session.ExecuteAsync(new ExecutionRequest(gate.Call), token);
        await gate.Entered.WaitAsync(token);

        var disposal = session.DisposeAsync().AsTask();
        try
        {
            Assert.Null(session.ActiveLocalRunspaceId);
            var row = Assert.Single(await manager.DiscoverLocalRunspacesAsync(token), row => row.InstanceId == id);
            Assert.Equal(LocalRunspaceOwnership.ClosingTab, row.Ownership);
            Assert.Equal("retiring tab", row.OwnerName);
        }
        finally
        {
            gate.Release();
            await disposal.WaitAsync(token);
        }
        Assert.DoesNotContain(await manager.DiscoverLocalRunspacesAsync(token), row => row.InstanceId == id);
    }
}
