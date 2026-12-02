using System.Collections.Concurrent;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using Microsoft.PowerShell.Commands;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed class PowerShellSessionManager(IObjectInspectionService objectInspection) : IPowerShellSessionManager
{
    private static readonly SemaphoreSlim DiscoveryGate = new(1, 1);
    private static readonly CmdletInfo GetRunspaces = new("Get-Runspace", typeof(GetRunspaceCommand));
    private readonly ConcurrentDictionary<PowerShellSession, byte> _sessions = new();
    private readonly object _lifetimeSync = new();
    private bool _disposed;

    public Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken = default) => Task.Run<IPowerShellSession>(async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lifetimeSync)
            ObjectDisposedException.ThrowIf(_disposed, this);
        // Workbench provider browsing and source-only loader proofs share the stock Management cmdlets.
        var session = new PowerShellSession(name, objectInspection, preloadBundledManagement: true);
        lock (_lifetimeSync)
        {
            if (!_disposed && !cancellationToken.IsCancellationRequested)
            {
                _sessions.TryAdd(session, 0);
                return session;
            }
        }
        await session.DisposeAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        throw new ObjectDisposedException(nameof(PowerShellSessionManager));
    }, cancellationToken);

    public async ValueTask CloseSessionAsync(IPowerShellSession session)
    {
        if (session is not PowerShellSession native || !_sessions.ContainsKey(native)) return;
        try
        {
            await native.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _sessions.TryRemove(native, out _);
        }
    }

    public async Task<IReadOnlyList<LocalRunspaceInfo>> DiscoverLocalRunspacesAsync(CancellationToken cancellationToken = default)
    {
        // Serialize probes process-wide so one discovery cannot list a concurrent probe as a target.
        await DiscoveryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => ReadLocalRunspaces(cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            DiscoveryGate.Release();
        }
    }

    public async Task<IReadOnlyList<LocalPowerShellProcess>> DiscoverLocalPowerShellProcessesAsync(CancellationToken cancellationToken = default)
    {
        await DiscoveryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => LocalPowerShellProcessTransport.Discover(cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            DiscoveryGate.Release();
        }
    }

    public Task<IReadOnlyList<LocalRunspaceInfo>> DiscoverProcessRunspacesAsync(LocalPowerShellProcess process,
        CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        using var bridge = LocalPowerShellProcessTransport.Connect(process, cancellationToken);
        return LocalPowerShellProcessTransport.ReadRunspaces(bridge, process, cancellationToken);
    }, cancellationToken);

    private IReadOnlyList<LocalRunspaceInfo> ReadLocalRunspaces(CancellationToken cancellationToken)
    {
        using var probe = RunspaceFactory.CreateRunspace(InitialSessionState.CreateDefault2());
        probe.Open();
        cancellationToken.ThrowIfCancellationRequested();

        using var command = System.Management.Automation.PowerShell.Create();
        command.Runspace = probe;
        command.AddCommand(GetRunspaces);
        var runspaces = command.Invoke<Runspace>();
        if (command.HadErrors)
        {
            throw new InvalidOperationException(command.Streams.Error.FirstOrDefault()?.ToString() ?? "Get-Runspace failed.");
        }

        var owners = _sessions.Keys.ToDictionary(session => session.NativeRunspace.InstanceId);
        var result = new List<LocalRunspaceInfo>(runspaces.Count);
        foreach (var runspace in runspaces)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ReferenceEquals(runspace, probe) || runspace.ConnectionInfo is not null)
            {
                continue;
            }

            var instanceId = runspace.InstanceId;
            var state = runspace.RunspaceStateInfo.State;
            var availability = runspace.RunspaceAvailability;
            owners.TryGetValue(instanceId, out var owner);
            if (!ReferenceEquals(owner?.NativeRunspace, runspace))
            {
                owner = null;
            }

            var ownership = owner is null ? LocalRunspaceOwnership.Unmanaged :
                owner.ActiveLocalRunspaceId == instanceId && state == RunspaceState.Opened
                    ? LocalRunspaceOwnership.WorkbenchTab : LocalRunspaceOwnership.ClosingTab;
            if (ownership == LocalRunspaceOwnership.Unmanaged && PowerShellSession.OwnsNativeRunspace(runspace))
            {
                ownership = LocalRunspaceOwnership.OtherAnalyzerSession;
            }
            result.Add(new LocalRunspaceInfo(instanceId, runspace.Id, runspace.Name, state.ToString(), availability.ToString(),
                ownership, owner?.Name)
            {
                CanAttach = ownership == LocalRunspaceOwnership.Unmanaged && PowerShellSession.CanPickAttachTarget(runspace)
            });
        }
        return result.OrderBy(static row => row.Ownership == LocalRunspaceOwnership.Unmanaged)
            .ThenBy(static row => row.NativeId).ToArray();
    }

    public async ValueTask DisposeAsync()
    {
        PowerShellSession[] sessions;
        lock (_lifetimeSync)
        {
            _disposed = true;
            sessions = _sessions.Keys.ToArray();
        }
        await Task.WhenAll(sessions.Select(session => CloseSessionAsync(session).AsTask())).ConfigureAwait(false);
    }
}
