using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class BreakpointViewModel : ViewModelBase
{
    internal BreakpointViewModel(BreakpointInfo breakpoint)
    {
        Id = breakpoint.Id;
        Update(breakpoint);
    }

    public int Id { get; }

    internal BreakpointInfo NativeDefinition { get; private set; } = null!;

    private BreakpointKind _kind;
    public BreakpointKind Kind => _kind;

    private string? _target;
    private VariableBreakpointAccess? _access;

    public string Trigger => Kind switch
    {
        BreakpointKind.Command => _target ?? "(unknown command)",
        BreakpointKind.Variable => FormatVariableName(_target),
        _ => IsUnbound && _nativeLine > 0 ? $"Saved line {_nativeLine}" : IsUnbound ? "Unbound line" : $"Line {Location}"
    };

    public string KindLabel => Kind switch
    {
        BreakpointKind.Variable => $"Variable · {AccessLabel(_access)}",
        BreakpointKind.Line when IsTracepoint => "Tracepoint",
        BreakpointKind.Line when Column > 0 => "Statement",
        _ => Kind.ToString()
    };

    public string ScopeLabel => string.IsNullOrWhiteSpace(Path) ? "Runspace-wide" : FileName;
    public string ScopeDetails => IsUnbound ? Path + "\nSource line could not be verified. This breakpoint is inactive."
        : string.IsNullOrWhiteSpace(Path) ? "Applies throughout this runspace." : Path;

    private int _hitCount;
    public int HitCount => _hitCount;

    private string _path = string.Empty;
    public string Path => _path;

    public string FileName => System.IO.Path.GetFileName(Path);

    private int _line;
    private int _nativeLine;
    public int Line => _line;

    private int _column;
    public int Column => _column;
    internal int StatementMarkerLength { get; private set; }

    public string Location => IsUnbound ? "Unbound" : Column > 0 ? $"{Line}:{Column}" : $"{Line}";
    public bool CanNavigate => Kind == BreakpointKind.Line && !IsUnbound && Line > 0;
    public bool CanRebindSource => Kind == BreakpointKind.Line && IsUnbound && _isWorkspaceOwned;
    public bool CanVerifyPrivateSource => CanNavigate && Column == 0 && !IsPending && _isWorkspaceOwned && !_hasCustomAction;

    private bool _isPending;
    public bool IsPending => _isPending;

    private bool _isUnbound;
    private bool _isMuted;
    private bool _isWorkspaceOwned;
    public bool IsUnbound => _isUnbound;
    public bool IsMuted => _isMuted;
    public bool IsBoundEnabled => Enabled && !IsUnbound && !IsMuted;

    private string? _condition;
    private BreakpointHitFilter? _hitFilter;
    private bool _hasCustomAction;
    private TracepointInfo? _tracepoint;

    public string? Condition => _condition;
    public BreakpointHitFilter? HitFilter => _hitFilter;

    public TracepointInfo? Tracepoint => _tracepoint;
    public bool IsTracepoint => Tracepoint is not null;

    public string ActionLabel
    {
        get
        {
            if (IsTracepoint)
                return "Log without pausing";
            if (_hasCustomAction)
                return "Custom action";
            var hits = HitFilter switch
            {
                { Mode: BreakpointHitMode.Exactly } filter => $"Hit {filter.Count} only",
                { Mode: BreakpointHitMode.AtLeast } filter => $"Hit {filter.Count} or later",
                { Mode: BreakpointHitMode.Multiple } filter => $"Every {filter.Count} hits",
                _ => null
            };
            return hits is null ? Condition ?? string.Empty : Condition is null ? hits : $"{hits}; {Condition}";
        }
    }

    public bool CanEditCondition => (Kind == BreakpointKind.Line || _isWorkspaceOwned) && !_hasCustomAction && !IsTracepoint;
    public bool CanEditTracepoint => Kind == BreakpointKind.Line && (Column == 0 || IsTracepoint) &&
        !_hasCustomAction && Condition is null && HitFilter is null;

    public string TracepointButtonLabel => IsTracepoint ? "Edit Tracepoint..." : "Add Tracepoint...";

    public string TracepointActionHelp => Kind switch
    {
        not BreakpointKind.Line => "Tracepoints are only available on line breakpoints.",
        _ when _hasCustomAction => "This breakpoint's custom PowerShell action is not overwritten by a tracepoint.",
        _ when Condition is not null => "Clear the condition before adding a tracepoint. Conditions are not overwritten.",
        _ when HitFilter is not null => "Clear the hit rule before adding a tracepoint. Hit rules are not overwritten.",
        _ when IsTracepoint => "This tracepoint logs without pausing. Removing it restores a standard stop unless there is already a stop on this line.",
        _ => "Add a tracepoint to log this line's hits without pausing the script."
    };

    internal void Update(BreakpointInfo breakpoint, TrackedSourceBreakpoint? tracked = null, bool pending = false)
    {
        NativeDefinition = breakpoint;
        var couldVerifyPrivateSource = CanVerifyPrivateSource;
        var displayPath = tracked?.TargetPath ?? breakpoint.Path;
        var displayLine = tracked is null ? breakpoint.Line : tracked.Anchor.Line ?? 0;
        var unbound = tracked is null ? breakpoint.IsBindingSuppressed : tracked.Anchor.Line is null;
        StatementMarkerLength = tracked?.Anchor.MarkerLength ?? 0;
        var kindChanged = SetProperty(ref _kind, breakpoint.Kind, nameof(Kind));
        var ownershipChanged = _isWorkspaceOwned != breakpoint.IsWorkspaceOwned;
        _isWorkspaceOwned = breakpoint.IsWorkspaceOwned;
        var targetChanged = SetProperty(ref _target, breakpoint.Target, nameof(Trigger));
        var accessChanged = SetProperty(ref _access, breakpoint.Access, nameof(KindLabel));
        SetProperty(ref _hitCount, breakpoint.HitCount, nameof(HitCount));
        if (SetProperty(ref _path, displayPath, nameof(Path)))
        {
            OnPropertyChanged(nameof(FileName));
            OnPropertyChanged(nameof(ScopeLabel));
            OnPropertyChanged(nameof(ScopeDetails));
        }
        var locationChanged = SetProperty(ref _line, displayLine, nameof(Line));
        locationChanged |= _nativeLine != breakpoint.Line;
        _nativeLine = breakpoint.Line;
        locationChanged |= SetProperty(ref _column, breakpoint.Column, nameof(Column));
        locationChanged |= SetProperty(ref _isUnbound, unbound, nameof(IsUnbound));
        if (locationChanged)
        {
            OnPropertyChanged(nameof(Location));
            OnPropertyChanged(nameof(CanNavigate));
            OnPropertyChanged(nameof(ScopeDetails));
            OnPropertyChanged(nameof(IsBoundEnabled));
        }
        if (locationChanged || kindChanged || ownershipChanged)
        {
            OnPropertyChanged(nameof(CanRebindSource));
        }
        if (locationChanged || kindChanged)
        {
            if (!targetChanged)
            {
                OnPropertyChanged(nameof(Trigger));
            }
        }
        if (kindChanged && !accessChanged)
        {
            OnPropertyChanged(nameof(KindLabel));
        }
        if (SetProperty(ref _isPending, pending, nameof(IsPending)) || locationChanged)
        {
            OnPropertyChanged(nameof(State));
        }
        if (SetProperty(ref _isMuted, breakpoint.IsMuted, nameof(IsMuted)))
        {
            OnPropertyChanged(nameof(State));
            OnPropertyChanged(nameof(IsBoundEnabled));
        }
        Enabled = breakpoint.Enabled;
        var conditionChanged = SetProperty(ref _condition, breakpoint.Condition, nameof(Condition));
        var hitFilterChanged = SetProperty(ref _hitFilter, breakpoint.HitFilter, nameof(HitFilter));
        var customActionChanged = _hasCustomAction != breakpoint.HasCustomAction;
        _hasCustomAction = breakpoint.HasCustomAction;
        var wasTracepoint = IsTracepoint;
        SetProperty(ref _tracepoint, breakpoint.Tracepoint, nameof(Tracepoint));
        var tracepointKindChanged = wasTracepoint != IsTracepoint;
        if (tracepointKindChanged)
        {
            OnPropertyChanged(nameof(IsTracepoint));
            OnPropertyChanged(nameof(KindLabel));
            OnPropertyChanged(nameof(TracepointButtonLabel));
        }
        if (conditionChanged || hitFilterChanged || customActionChanged || tracepointKindChanged || kindChanged || ownershipChanged)
        {
            OnPropertyChanged(nameof(ActionLabel));
            OnPropertyChanged(nameof(CanEditCondition));
            OnPropertyChanged(nameof(CanEditTracepoint));
            OnPropertyChanged(nameof(TracepointActionHelp));
        }
        if (couldVerifyPrivateSource != CanVerifyPrivateSource)
        {
            OnPropertyChanged(nameof(CanVerifyPrivateSource));
        }
    }

    private bool _enabled;

    public bool Enabled
    {
        get => _enabled;
        internal set
        {
            if (SetProperty(ref _enabled, value))
            {
                OnPropertyChanged(nameof(State));
                OnPropertyChanged(nameof(ToggleEnabledLabel));
                OnPropertyChanged(nameof(IsBoundEnabled));
            }
        }
    }

    public string State => IsUnbound ? "Unbound" : IsPending ? "Pending" : !Enabled ? "Disabled" : IsMuted ? "Muted" : "Enabled";

    public string ToggleEnabledLabel => Enabled ? "Disable" : "Enable";

    internal static string DescribeStop(BreakpointInfo breakpoint) => breakpoint.Kind switch
    {
        BreakpointKind.Command => $"Command breakpoint: {breakpoint.Target}",
        BreakpointKind.Variable => $"Variable breakpoint ({AccessLabel(breakpoint.Access)}): {FormatVariableName(breakpoint.Target)}",
        BreakpointKind.Line when breakpoint.Column > 0 => "Statement breakpoint",
        _ => "Line breakpoint"
    };

    private static string FormatVariableName(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return "(unknown variable)";
        }

        return name.All(static character => char.IsLetterOrDigit(character) || character is '_' or '?' or '$' or '^')
            ? "$" + name
            : "$" + "{" + name.Replace("`", "``").Replace("}", "`}").Replace("{", "`{") + "}";
    }

    private static string AccessLabel(VariableBreakpointAccess? access) => access switch
    {
        VariableBreakpointAccess.Read => "Read",
        VariableBreakpointAccess.ReadWrite => "Read/write",
        _ => "Write"
    };
}
