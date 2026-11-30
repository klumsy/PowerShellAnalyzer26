using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class LocalRunspacesViewModel : ViewModelBase, IDisposable
{
    private readonly MainWindowViewModel _workspace;
    private readonly Action _returnToWorkspace;
    private readonly CancellationTokenSource _lifetime = new();
    private IReadOnlyList<LocalRunspaceRow> _rows = [];
    private LocalRunspaceRow? _selectedRow;
    private string _status = "Looking for local runspaces...";
    private bool _isRefreshing;
    private bool _closed;

    internal LocalRunspacesViewModel(MainWindowViewModel workspace, Action returnToWorkspace)
    {
        _workspace = workspace;
        _returnToWorkspace = returnToWorkspace;
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        GoToOwnerCommand = new RelayCommand(GoToOwner, () => !_closed && !_isRefreshing && SelectedRow?.HasOwner == true);
    }

    public IAsyncRelayCommand RefreshCommand { get; }
    public IRelayCommand GoToOwnerCommand { get; }

    public IReadOnlyList<LocalRunspaceRow> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    public LocalRunspaceRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (SetProperty(ref _selectedRow, value))
            {
                GoToOwnerCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    private async Task RefreshAsync()
    {
        if (_closed || _isRefreshing)
        {
            return;
        }

        _isRefreshing = true;
        GoToOwnerCommand.NotifyCanExecuteChanged();
        var token = _lifetime.Token;
        var previousSelection = SelectedRow?.InstanceId;
        Status = "Looking for local runspaces...";
        try
        {
            var snapshot = await _workspace.DiscoverLocalRunspacesAsync(token);
            if (_closed)
            {
                return;
            }

            Rows = snapshot.Select(static entry => new LocalRunspaceRow(entry)).ToArray();
            SelectedRow = Rows.FirstOrDefault(row => row.InstanceId == previousSelection) ??
                Rows.FirstOrDefault(row => row.HasOwner && row.InstanceId == _workspace.SelectedLocalRunspaceId);
            var owned = Rows.Count(static row => row.HasOwner);
            Status = Rows.Count == 0 ? "No local runspaces found." :
                $"{Rows.Count} local {(Rows.Count == 1 ? "runspace" : "runspaces")} / {owned} open in this workbench";
        }
        catch (Exception exception)
        {
            if (!_closed)
            {
                Rows = [];
                SelectedRow = null;
                Status = $"Could not discover local runspaces: {exception.Message}";
            }
        }
        finally
        {
            _isRefreshing = false;
            if (!_closed)
            {
                GoToOwnerCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private void GoToOwner()
    {
        if (!GoToOwnerCommand.CanExecute(null) || SelectedRow is not { } selected)
        {
            return;
        }

        if (_workspace.TrySelectLocalRunspaceOwner(selected.InstanceId))
        {
            _returnToWorkspace();
        }
        else
        {
            SelectedRow = null;
            Status = "The owning tab is no longer available. Refresh to update the list.";
        }
    }

    public void Dispose()
    {
        if (!_closed)
        {
            _closed = true;
            _lifetime.Cancel();
            _lifetime.Dispose();
        }
    }
}

public sealed class LocalRunspaceRow(LocalRunspaceInfo entry)
{
    public Guid InstanceId => entry.InstanceId;
    public int NativeId => entry.NativeId;
    public string Name => entry.Name;
    public string State => entry.State;
    public string Availability => entry.Availability == "AvailableForNestedCommand" ? "Nested command only" : entry.Availability;
    public bool HasOwner => entry.Ownership == LocalRunspaceOwnership.WorkbenchTab;
    public string Owner => entry.Ownership switch
    {
        LocalRunspaceOwnership.WorkbenchTab => entry.OwnerName ?? "Workbench tab",
        LocalRunspaceOwnership.ClosingTab => $"Closing: {entry.OwnerName}",
        _ => "Unmanaged"
    };
    public string IdentityDetails => $"Native ID {NativeId} / Instance {InstanceId:D}";
}
