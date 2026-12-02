using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal async Task<IReadOnlyList<LocalRunspaceInfo>> DiscoverLocalRunspacesAsync(CancellationToken cancellationToken)
    {
        var rows = await _sessionManager.DiscoverLocalRunspacesAsync(cancellationToken).ConfigureAwait(false);
        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var names = Runspaces.Select(tab => (Id: tab.Session.ActiveLocalRunspaceId, tab.Name)).Where(tab => tab.Id.HasValue)
                .ToDictionary(tab => tab.Id!.Value, tab => tab.Name);
            return rows.Select(row => row.Ownership == LocalRunspaceOwnership.WorkbenchTab && names.TryGetValue(row.InstanceId, out var name)
                ? row with { OwnerName = name } : row).ToArray();
        });
    }

    internal Task<IReadOnlyList<LocalPowerShellProcess>> DiscoverLocalPowerShellProcessesAsync(CancellationToken cancellationToken) =>
        _sessionManager.DiscoverLocalPowerShellProcessesAsync(cancellationToken);

    internal Task<IReadOnlyList<LocalRunspaceInfo>> DiscoverProcessRunspacesAsync(LocalPowerShellProcess process, CancellationToken cancellationToken) =>
        _sessionManager.DiscoverProcessRunspacesAsync(process, cancellationToken);

    internal Guid? SelectedLocalRunspaceId => SelectedRunspace?.Session.ActiveLocalRunspaceId;

    internal bool CanUseLocalAttachController(RunspaceTabViewModel? controller) =>
        !_isDisposing && !_documentFileOperationInProgress && ReferenceEquals(SelectedRunspace, controller) &&
        controller is { IsRetired: false, IsBusy: false, IsStartingProfile: false, IsDebuggerStopped: false, IsUpdatingReloadedBreakpoints: false } &&
        controller.Session.ActiveLocalRunspaceId is not null;

    internal async Task<string?> AttachLocalRunspaceAsync(LocalRunspaceInfo target, RunspaceTabViewModel controller)
    {
        if (!CanUseLocalAttachController(controller))
        {
            return "Choose an idle workbench tab to control the attach.";
        }
        if (!target.CanAttach || target.Ownership != LocalRunspaceOwnership.Unmanaged ||
            Runspaces.Any(tab => tab.Session.ActiveLocalRunspaceId == target.InstanceId))
        {
            return "Choose a running unmanaged local runspace.";
        }

        var location = target.HostProcess is { } host ? $"process {host.ProcessId}, runspace #{target.NativeId}" : $"local runspace #{target.NativeId}";
        var request = new ExecutionRequest($"Attach debugger to {target.Name} ({location})",
            DisplayName: $"attach to {location}", AddToHistory: false)
        {
            LocalRunspaceAttach = new(target.InstanceId, target.NativeId) { HostProcess = target.HostProcess }
        };
        try
        {
            await RunAgainstRunspaceAsync(controller, request);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return error.Message;
        }
        if (ReferenceEquals(SelectedRunspace, controller))
        {
            controller.SelectedWorkspaceTab = RunspaceWorkspaceTab.Console;
        }
        return null;
    }

    internal bool TrySelectLocalRunspaceOwner(Guid instanceId)
    {
        if (_isDisposing || Runspaces.FirstOrDefault(tab => tab.Session.ActiveLocalRunspaceId == instanceId) is not { } owner)
        {
            return false;
        }

        SelectedRunspace = owner;
        return true;
    }
}
