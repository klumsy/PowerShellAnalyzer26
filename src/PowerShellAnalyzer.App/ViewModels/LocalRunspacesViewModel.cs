using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class LocalRunspacesViewModel : ViewModelBase, IDisposable
{
    private readonly MainWindowViewModel _workspace;
    private readonly Action<bool> _returnToWorkspace;
    private readonly CancellationTokenSource _lifetime = new();
    private RunspaceTabViewModel? _controller;
    private IReadOnlyList<LocalRunspaceRow> _rows = [];
    private LocalRunspaceRow? _selectedRow;
    private string _status = "Looking for local runspaces...";
    private bool _isRefreshing;
    private bool _isAttaching;
    private bool _closed;

    internal LocalRunspacesViewModel(MainWindowViewModel workspace, Action<bool> returnToWorkspace)
    {
        _workspace = workspace;
        _returnToWorkspace = returnToWorkspace;
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !_isAttaching);
        GoToOwnerCommand = new RelayCommand(GoToOwner, () => !_closed && !_isRefreshing && !_isAttaching && SelectedRow?.HasOwner == true);
        AttachCommand = new AsyncRelayCommand(AttachAsync, CanAttach);
        _workspace.PropertyChanged += OnWorkspaceChanged;
        TrackController();
    }

    public IAsyncRelayCommand RefreshCommand { get; }
    public IRelayCommand GoToOwnerCommand { get; }
    public IAsyncRelayCommand AttachCommand { get; }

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
                AttachCommand.NotifyCanExecuteChanged();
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
        AttachCommand.NotifyCanExecuteChanged();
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
                AttachCommand.NotifyCanExecuteChanged();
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
            _returnToWorkspace(false);
        }
        else
        {
            SelectedRow = null;
            Status = "The owning tab is no longer available. Refresh to update the list.";
        }
    }

    private bool CanAttach() => !_closed && !_isRefreshing && !_isAttaching &&
        SelectedRow is { CanAttach: true } row && Rows.Contains(row) && _workspace.CanUseLocalAttachController(_controller);

    private async Task AttachAsync()
    {
        if (!CanAttach() || SelectedRow is not { } selected || _controller is not { } controller)
        {
            return;
        }

        _isAttaching = true;
        RefreshCommand.NotifyCanExecuteChanged();
        GoToOwnerCommand.NotifyCanExecuteChanged();
        AttachCommand.NotifyCanExecuteChanged();
        Status = $"Attaching to {selected.Name} from {controller.Name}...";
        try
        {
            var error = await _workspace.AttachLocalRunspaceAsync(selected.Target, controller);
            if (_closed)
            {
                return;
            }
            if (error is not null)
            {
                Status = error;
            }
            else if (ReferenceEquals(_controller, controller))
            {
                _returnToWorkspace(true);
            }
            else
            {
                Status = $"Attach started in {controller.Name}.";
            }
        }
        finally
        {
            _isAttaching = false;
            RefreshCommand.NotifyCanExecuteChanged();
            GoToOwnerCommand.NotifyCanExecuteChanged();
            AttachCommand.NotifyCanExecuteChanged();
        }
    }

    private void OnWorkspaceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MainWindowViewModel.SelectedRunspace))
        {
            TrackController();
        }
    }

    private void TrackController()
    {
        if (_controller is not null)
        {
            _controller.PropertyChanged -= OnControllerChanged;
        }
        _controller = _workspace.SelectedRunspace;
        if (_controller is not null)
        {
            _controller.PropertyChanged += OnControllerChanged;
        }
        AttachCommand.NotifyCanExecuteChanged();
    }

    private void OnControllerChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(RunspaceTabViewModel.IsBusy) or nameof(RunspaceTabViewModel.IsDebuggerStopped))
        {
            AttachCommand.NotifyCanExecuteChanged();
        }
    }

    public void Dispose()
    {
        if (!_closed)
        {
            _closed = true;
            _workspace.PropertyChanged -= OnWorkspaceChanged;
            if (_controller is not null)
            {
                _controller.PropertyChanged -= OnControllerChanged;
            }
            _lifetime.Cancel();
            _lifetime.Dispose();
        }
    }
}

public sealed class LocalRunspaceRow(LocalRunspaceInfo entry)
{
    internal LocalRunspaceInfo Target => entry;
    public Guid InstanceId => entry.InstanceId;
    public int NativeId => entry.NativeId;
    public string Name => entry.Name;
    public string State => entry.State;
    public string Availability => entry.Availability == "AvailableForNestedCommand" ? "Nested command only" : entry.Availability;
    public bool HasOwner => entry.Ownership == LocalRunspaceOwnership.WorkbenchTab;
    public bool CanAttach => entry.Ownership == LocalRunspaceOwnership.Unmanaged && entry.CanAttach;
    public string Owner => entry.Ownership switch
    {
        LocalRunspaceOwnership.WorkbenchTab => entry.OwnerName ?? "Workbench tab",
        LocalRunspaceOwnership.ClosingTab => $"Closing: {entry.OwnerName}",
        LocalRunspaceOwnership.OtherAnalyzerSession => "Other PSA session",
        _ => "Unmanaged"
    };
    public string IdentityDetails => $"Native ID {NativeId} / Instance {InstanceId:D}";
}
