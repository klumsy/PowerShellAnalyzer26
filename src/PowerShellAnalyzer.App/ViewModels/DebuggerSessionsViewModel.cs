using System.Collections.Specialized;
using System.ComponentModel;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class DebuggerSessionsViewModel : ViewModelBase, IDisposable
{
    private readonly MainWindowViewModel _owner;
    private IReadOnlyList<DebuggerSessionRow> _sessions = [];
    private DebuggerSessionRow? _selectedSession;
    private bool _disposed;
    private string _feedback = "Inspect or control a paused session without switching runspaces.";

    internal DebuggerSessionsViewModel(MainWindowViewModel owner)
    {
        _owner = owner;
        owner.Runspaces.CollectionChanged += OnRunspacesChanged;
        owner.PropertyChanged += OnOwnerChanged;
        ReconcileSessions();
    }

    public IReadOnlyList<DebuggerSessionRow> Sessions => _sessions;
    public string Summary => $"{_sessions.Count(row => row.IsPaused)} paused / {_sessions.Count} {(_sessions.Count == 1 ? "session" : "sessions")}";
    public string Feedback { get => _feedback; private set => SetProperty(ref _feedback, value); }
    public bool CanControlSelected => CaptureSelectedStop() is not null;

    public DebuggerSessionRow? SelectedSession
    {
        get => _selectedSession;
        set
        {
            if (value is not null && !_sessions.Contains(value)) return;
            if (SetProperty(ref _selectedSession, value)) OnPropertyChanged(nameof(CanControlSelected));
        }
    }

    internal bool ContainsCurrent(DebuggerSessionRow row) => !_disposed && _sessions.Contains(row) &&
        (row.Runspace is { IsRetired: false } runspace && _owner.Runspaces.Contains(runspace) ||
            row.PrivateDebugger is not null && ReferenceEquals(_owner.OwnedScriptDebugger, row.PrivateDebugger));

    internal ResumeTicket? CaptureSelectedStop()
    {
        if (SelectedSession is not { } row || !ContainsCurrent(row)) return null;
        if (row.Runspace is { CurrentDebuggerStop: { StopId: > 0 } stop } runspace && _owner.CanResumeWorkbenchStop(runspace))
            return new(row, stop, runspace.ExecutionDeliveryId, null);
        return row.PrivateDebugger?.CaptureResumableStop() is { } privateStop
            ? new(row, null, 0, privateStop) : null;
    }

    internal async Task<bool> TryResumeAsync(ResumeTicket target, DebugResumeActionKind action)
    {
        if (!OwnsSelection() || action is not (DebugResumeActionKind.Continue or DebugResumeActionKind.StepOver or
            DebugResumeActionKind.StepInto or DebugResumeActionKind.StepOut)) return false;

        var accepted = target switch
        {
            { Row.Runspace: { } runspace, WorkbenchStop: { } stop } =>
                await _owner.TryResumeWorkbenchStopAsync(runspace, target.DeliveryId, stop, action, OwnsSelection),
            { Row.PrivateDebugger: { } debugger, PrivateStop: { } stop } => await debugger.TryResumeAsync(stop, action),
            _ => false
        };
        if (OwnsSelection()) Feedback = accepted
            ? $"{ActionLabel(action)} requested for {target.Row.Name}."
            : "That stop changed or is not ready. No action was sent to a new stop.";
        return accepted;

        bool OwnsSelection() => ReferenceEquals(SelectedSession, target.Row) && ContainsCurrent(target.Row);
    }

    internal static string ActionLabel(DebugResumeActionKind action) => action switch
    {
        DebugResumeActionKind.Continue => "Continue",
        DebugResumeActionKind.StepOver => "Step Over",
        DebugResumeActionKind.StepInto => "Step Into",
        DebugResumeActionKind.StepOut => "Step Out",
        _ => "Debugger action"
    };

    internal sealed record ResumeTicket(DebuggerSessionRow Row, DebugStopInfo? WorkbenchStop, long DeliveryId,
        OwnedScriptDebuggerViewModel.OwnedStopTicket? PrivateStop);

    private void ReconcileSessions()
    {
        var selected = SelectedSession;
        var previous = _sessions;
        var rows = _owner.Runspaces.Where(runspace => !runspace.IsRetired)
            .Select(runspace => previous.FirstOrDefault(row => ReferenceEquals(row.Runspace, runspace)) ?? new DebuggerSessionRow(runspace))
            .ToList();
        if (_owner.OwnedScriptDebugger is { } debugger)
            rows.Add(previous.FirstOrDefault(row => ReferenceEquals(row.PrivateDebugger, debugger)) ?? new DebuggerSessionRow(debugger));

        foreach (var row in previous.Except(rows))
        {
            row.PropertyChanged -= OnSessionChanged;
            row.Dispose();
        }
        foreach (var row in rows.Except(previous)) row.PropertyChanged += OnSessionChanged;
        foreach (var row in rows) row.IsCurrentRunspace = row.Runspace is not null && ReferenceEquals(row.Runspace, _owner.SelectedRunspace);

        _sessions = rows;
        OnPropertyChanged(nameof(Sessions));
        SelectedSession = selected is not null && rows.Contains(selected) ? selected :
            rows.FirstOrDefault(row => row.IsCurrentRunspace) ?? rows.FirstOrDefault();
        OnPropertyChanged(nameof(Summary));
    }

    private void OnRunspacesChanged(object? sender, NotifyCollectionChangedEventArgs e) => ReconcileSessions();

    private void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.OwnedScriptDebugger)) ReconcileSessions();
        if (e.PropertyName != nameof(MainWindowViewModel.SelectedRunspace)) return;
        foreach (var row in _sessions)
            row.IsCurrentRunspace = row.Runspace is not null && ReferenceEquals(row.Runspace, _owner.SelectedRunspace);
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.PropertyName)) return;
        OnPropertyChanged(nameof(Summary));
        if (ReferenceEquals(sender, SelectedSession)) OnPropertyChanged(nameof(CanControlSelected));
    }

    public void Dispose()
    {
        _disposed = true;
        _owner.Runspaces.CollectionChanged -= OnRunspacesChanged;
        _owner.PropertyChanged -= OnOwnerChanged;
        foreach (var row in _sessions)
        {
            row.PropertyChanged -= OnSessionChanged;
            row.Dispose();
        }
        _sessions = [];
        _selectedSession = null;
    }
}

public sealed class DebuggerSessionRow : ViewModelBase, IDisposable
{
    private bool _isCurrentRunspace;
    internal RunspaceTabViewModel? Runspace { get; }
    internal OwnedScriptDebuggerViewModel? PrivateDebugger { get; }

    internal DebuggerSessionRow(RunspaceTabViewModel runspace)
    {
        Runspace = runspace;
        runspace.PropertyChanged += OnRunspaceChanged;
    }

    internal DebuggerSessionRow(OwnedScriptDebuggerViewModel debugger)
    {
        PrivateDebugger = debugger;
        debugger.PropertyChanged += OnPrivateChanged;
    }

    public bool IsCurrentRunspace
    {
        get => _isCurrentRunspace;
        internal set => SetProperty(ref _isCurrentRunspace, value);
    }

    public string Name => Runspace?.Name ?? PrivateDebugger!.SourceName;
    public bool IsPaused => Runspace is { IsDebuggerStopped: true, IsWatchResumePending: false, CurrentDebuggerStop: not null } ||
        PrivateDebugger?.StopId is not null;
    public bool CanRevealSource => Runspace is { } runspace && MainWindowViewModel.CanRevealDebuggerSessionStop(runspace);
    internal DebugStopInfo? Stop => IsPaused ? Runspace?.CurrentDebuggerStop : null;

    public string State => Runspace switch
    {
        { HasPendingHostPrompt: true } => "Waiting for input",
        { IsWatchResumePending: true } => "Resuming",
        { IsDebuggerStopped: true, PendingDebuggerCommand: not null } => "Evaluating",
        { IsDebuggerStopped: true } => "Paused",
        { IsDebuggerPausePending: true } => "Pause requested",
        { IsStartingProfile: true } => "Starting profile",
        { IsBusy: true } => "Running",
        not null => "Idle",
        _ => PrivateDebugger!.Status
    };

    private DebuggerSourceLocation? LocalLocation => Stop is { } stop ? DebuggerSourceLocation.FromStop(stop) : null;
    public string Location => LocalLocation?.DisplayText ?? (Runspace is not null
        ? IsPaused ? "Source unavailable" : string.Empty : IsPaused ? PrivateDebugger!.Location : PrivateDebugger!.SourceName);
    public string FullLocation => LocalLocation is { } location
        ? $"{location.FilePath}:{location.Line}:{location.Column}"
        : PrivateDebugger is { } debugger
            ? (IsPaused ? debugger.Frames.FirstOrDefault(frame => frame.IsActive)?.SourceTip ?? debugger.Location : debugger.SourcePath)
            : Location;

    public string Kind => Stop switch
    {
        { AttachedProcessId: { } pid } => $"Attached process {pid}",
        { IsAttachedRunspace: true } => "Attached runspace",
        _ => Runspace is not null ? "Workbench runspace" : "Private script debugger"
    };

    public string Reason => IsPaused ? Runspace?.DebuggerStopReason ?? string.Empty : string.Empty;

    private void OnRunspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RunspaceTabViewModel.Name) or nameof(RunspaceTabViewModel.IsStartingProfile) or
            nameof(RunspaceTabViewModel.DebuggerFooterStatus) or nameof(RunspaceTabViewModel.DebuggerStopReason) or
            nameof(RunspaceTabViewModel.HasPendingHostPrompt) or nameof(RunspaceTabViewModel.IsWatchResumePending) or
            nameof(RunspaceTabViewModel.IsPausedWatchActive) or nameof(RunspaceTabViewModel.IsDebuggerStopped) or nameof(RunspaceTabViewModel.IsBusy) or
            nameof(RunspaceTabViewModel.PendingDebuggerCommand) or nameof(RunspaceTabViewModel.CurrentDebuggerStop))
            OnPropertyChanged(string.Empty);
    }

    private void OnPrivateChanged(object? sender, PropertyChangedEventArgs e) => OnPropertyChanged(string.Empty);

    public void Dispose()
    {
        if (Runspace is { } runspace) runspace.PropertyChanged -= OnRunspaceChanged;
        if (PrivateDebugger is { } debugger) debugger.PropertyChanged -= OnPrivateChanged;
    }
}
