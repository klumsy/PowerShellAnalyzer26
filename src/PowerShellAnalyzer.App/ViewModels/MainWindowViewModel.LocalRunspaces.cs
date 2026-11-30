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
