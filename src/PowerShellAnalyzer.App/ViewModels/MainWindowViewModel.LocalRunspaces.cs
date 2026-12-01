using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal Task<IReadOnlyList<LocalRunspaceInfo>> DiscoverLocalRunspacesAsync(CancellationToken cancellationToken) =>
        _sessionManager.DiscoverLocalRunspacesAsync(cancellationToken);

    internal Guid? SelectedLocalRunspaceId => SelectedRunspace?.Session.ActiveLocalRunspaceId;

    internal bool CanUseLocalAttachController(RunspaceTabViewModel? controller) =>
        !_isDisposing && !_documentFileOperationInProgress && ReferenceEquals(SelectedRunspace, controller) &&
        controller is { IsBusy: false, IsDebuggerStopped: false, IsUpdatingReloadedBreakpoints: false } &&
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

        var request = new ExecutionRequest($"Attach debugger to {target.Name} (#{target.NativeId})",
            DisplayName: $"attach to local runspace #{target.NativeId}", AddToHistory: false)
        {
            LocalRunspaceAttach = new(target.InstanceId, target.NativeId)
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
