using System.ComponentModel;
using System.Diagnostics;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using Microsoft.PowerShell.Commands;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class LocalPowerShellProcessTransport
{
    private static readonly CmdletInfo GetHostProcesses = new("Get-PSHostProcessInfo", typeof(GetPSHostProcessInfoCommand));
    private const string ReadTargets = """
        Microsoft.PowerShell.Utility\Get-Runspace | Microsoft.PowerShell.Core\Where-Object {
            $_.Id -ne [runspace]::DefaultRunspace.Id -and $null -eq $_.ConnectionInfo
        } | Microsoft.PowerShell.Utility\Select-Object -First 512 Id, Name, InstanceId, IsRemoteDebuggerAttached,
            @{n='State';e={$_.RunspaceStateInfo.State.ToString()}},
            @{n='Availability';e={$_.RunspaceAvailability.ToString()}},
            @{n='Debuggable';e={$null -ne $_.Debugger -and $_.Debugger.DebugMode -ne 'None'}}
        """;

    internal static IReadOnlyList<LocalPowerShellProcess> Discover(CancellationToken cancellationToken)
    {
        using var probe = RunspaceFactory.CreateRunspace(InitialSessionState.CreateDefault2());
        probe.Open();
        using var command = System.Management.Automation.PowerShell.Create();
        command.Runspace = probe;
        command.AddCommand(GetHostProcesses);
        var results = new List<LocalPowerShellProcess>();
        foreach (var entry in command.Invoke<PSHostProcessInfo>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.ProcessId != Environment.ProcessId && ProcessStart(entry.ProcessId) is { } started)
                results.Add(new(entry.ProcessId, entry.ProcessName, entry.AppDomainName, started));
        }
        return results.DistinctBy(static row => (row.ProcessId, row.AppDomain)).OrderBy(static row => row.ProcessId)
            .ThenBy(static row => row.AppDomain, StringComparer.Ordinal).ToArray();
    }

    internal static Runspace Connect(LocalPowerShellProcess process, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (process.ProcessId <= 0 || process.ProcessId == Environment.ProcessId || process.StartTimeUtcTicks <= 0 ||
            ProcessStart(process.ProcessId) != process.StartTimeUtcTicks)
            throw new InvalidOperationException("The selected PowerShell process has exited or changed. Refresh Local Runspaces.");

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return OpenBridge(process, cancellationToken);
            }
            catch (TimeoutException) when (attempt == 0 && ProcessStart(process.ProcessId) == process.StartTimeUtcTicks)
            {
                // On Unix a first connection can hit the listener the previous bridge is closing.
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    private static Runspace OpenBridge(LocalPowerShellProcess process, CancellationToken cancellationToken)
    {
        // Named-pipe remoting needs the default type table to rehydrate debugger stop events.
        var connection = new NamedPipeConnectionInfo(process.ProcessId, process.AppDomain, 2200);
        var bridge = RunspaceFactory.CreateRunspace(connection, null, TypeTable.LoadDefaultTypeFiles());
        var ready = new TaskCompletionSource<RunspaceStateInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnState(object? sender, RunspaceStateEventArgs args)
        {
            if (args.RunspaceStateInfo.State is RunspaceState.Opened or RunspaceState.Broken or RunspaceState.Closed)
                ready.TrySetResult(args.RunspaceStateInfo);
        }
        bridge.StateChanged += OnState;
        try
        {
            bridge.OpenAsync();
            RunspaceStateInfo state;
            try
            {
                state = ready.Task.WaitAsync(TimeSpan.FromSeconds(3), cancellationToken).GetAwaiter().GetResult();
            }
            catch (TimeoutException)
            {
                throw new TimeoutException($"PowerShell process {process.ProcessId} did not finish opening its debugger connection.");
            }
            if (state.State != RunspaceState.Opened)
                throw new InvalidOperationException(state.Reason?.Message ?? $"PowerShell process {process.ProcessId} could not be opened.", state.Reason);
            cancellationToken.ThrowIfCancellationRequested();
            if (ProcessStart(process.ProcessId) != process.StartTimeUtcTicks)
                throw new InvalidOperationException("The selected PowerShell process changed during connection.");
            return bridge;
        }
        catch
        {
            _ = Task.Run(bridge.Dispose);
            throw;
        }
        finally
        {
            bridge.StateChanged -= OnState;
        }
    }

    internal static IReadOnlyList<LocalRunspaceInfo> ReadRunspaces(Runspace bridge, LocalPowerShellProcess process,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var command = System.Management.Automation.PowerShell.Create();
        command.Runspace = bridge;
        command.AddScript(ReadTargets, useLocalScope: true);
        var invocation = command.BeginInvoke();
        using var cancellation = token.Register(() => RequestStop(command));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var deadline = limit.Token.Register(() => RequestStop(command));
        try
        {
            var output = command.EndInvoke(invocation);
            token.ThrowIfCancellationRequested();
            if (command.HadErrors)
                throw new InvalidOperationException(command.Streams.Error.First().ToString());

            var rows = new List<LocalRunspaceInfo>();
            foreach (var item in output)
            {
                if (item.Properties["Id"]?.Value is not int id || item.Properties["InstanceId"]?.Value is not Guid instance ||
                    item.Properties["Name"]?.Value is not string name || item.Properties["State"]?.Value is not string state ||
                    item.Properties["Availability"]?.Value is not string availability)
                    continue;
                rows.Add(new(instance, id, name, state, availability, LocalRunspaceOwnership.Unmanaged, $"PID {process.ProcessId}")
                {
                    HostProcess = process,
                    CanAttach = state == "Opened" && item.Properties["IsRemoteDebuggerAttached"]?.Value is false &&
                        item.Properties["Debuggable"]?.Value is true
                });
            }
            return rows.OrderBy(static row => row.NativeId).ToArray();
        }
        catch (PipelineStoppedException) when (token.IsCancellationRequested)
        {
            throw new OperationCanceledException(token);
        }
        catch (PipelineStoppedException) when (limit.IsCancellationRequested)
        {
            throw new TimeoutException("PowerShell did not return the selected process's runspaces in time.");
        }
    }

    private static void RequestStop(System.Management.Automation.PowerShell command)
    {
        try { command.BeginStop(null, null); }
        catch (InvalidOperationException) { }
    }

    private static long? ProcessStart(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.StartTime.ToUniversalTime().Ticks;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return null;
        }
    }
}
