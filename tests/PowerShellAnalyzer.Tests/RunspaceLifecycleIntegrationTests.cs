using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class RunspaceLifecycleIntegrationTests
{
    [Fact]
    public async Task ClosingOneManagedSessionDisposesTheNativeTargetAndKeepsItsPeerDiscoverable()
    {
        var token = TestContext.Current.CancellationToken;
        await using var manager = new PowerShellSessionManager(new ObjectInspectionService());
        var closing = Assert.IsType<PowerShellSession>(await manager.CreateSessionAsync("to close", token));
        var peer = await manager.CreateSessionAsync("peer", token);
        var previous = closing.ActiveLocalRunspaceId;
        Assert.NotNull(previous);
        Assert.Contains(await manager.DiscoverLocalRunspacesAsync(token), row => row.InstanceId == previous);
        await Task.WhenAll(manager.CloseSessionAsync(closing).AsTask(), manager.CloseSessionAsync(closing).AsTask());
        Assert.Null(closing.ActiveLocalRunspaceId);
        Assert.Equal(System.Management.Automation.Runspaces.RunspaceState.Closed, closing.NativeRunspace.RunspaceStateInfo.State);
        var rows = await manager.DiscoverLocalRunspacesAsync(token);
        Assert.DoesNotContain(rows, row => row.InstanceId == previous);
        Assert.Contains(rows, row => row.InstanceId == peer.ActiveLocalRunspaceId);
    }
}
