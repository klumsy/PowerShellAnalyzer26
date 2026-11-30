using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class LineBreakpointViewModel : ViewModelBase
{
    internal LineBreakpointViewModel(BreakpointInfo breakpoint)
    {
        Id = breakpoint.Id;
        Update(breakpoint);
    }

    public int Id { get; }

    private string _path = string.Empty;
    public string Path => _path;

    public string FileName => System.IO.Path.GetFileName(Path);

    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? string.Empty;

    private int _line;
    public int Line => _line;

    private int _column;
    public int Column => _column;

    public string Location => IsUnbound ? "Unbound" : Column > 0 ? $"{Line}:{Column}" : $"{Line}";
    public bool CanNavigate => !IsUnbound && Line > 0;

    private bool _isPending;
    public bool IsPending => _isPending;

    private bool _isUnbound;
    public bool IsUnbound => _isUnbound;

    private string? _condition;
    private bool _hasCustomAction;

    public string? Condition => _condition;

    public string ConditionLabel => _hasCustomAction ? "Custom action" : Condition ?? string.Empty;

    public bool CanEditCondition => !_hasCustomAction;

    internal void Update(BreakpointInfo breakpoint, TrackedSourceBreakpoint? tracked = null, bool pending = false)
    {
        var displayPath = tracked?.TargetPath ?? breakpoint.Path;
        var displayLine = tracked is null ? breakpoint.Line : tracked.Anchor.Line ?? 0;
        var unbound = tracked is null ? breakpoint.IsBindingSuppressed : tracked.Anchor.Line is null;
        if (SetProperty(ref _path, displayPath, nameof(Path)))
        {
            OnPropertyChanged(nameof(FileName));
            OnPropertyChanged(nameof(Folder));
        }
        var locationChanged = SetProperty(ref _line, displayLine, nameof(Line));
        locationChanged |= SetProperty(ref _column, breakpoint.Column, nameof(Column));
        locationChanged |= SetProperty(ref _isUnbound, unbound, nameof(IsUnbound));
        if (locationChanged)
        {
            OnPropertyChanged(nameof(Location));
            OnPropertyChanged(nameof(CanNavigate));
        }
        if (SetProperty(ref _isPending, pending, nameof(IsPending)) || locationChanged)
        {
            OnPropertyChanged(nameof(State));
        }
        Enabled = breakpoint.Enabled;
        if (SetProperty(ref _condition, breakpoint.Condition, nameof(Condition)))
        {
            OnPropertyChanged(nameof(ConditionLabel));
        }

        if (_hasCustomAction != breakpoint.HasCustomAction)
        {
            _hasCustomAction = breakpoint.HasCustomAction;
            OnPropertyChanged(nameof(ConditionLabel));
            OnPropertyChanged(nameof(CanEditCondition));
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
            }
        }
    }

    public string State => IsUnbound ? "Unbound" : IsPending ? "Pending" : Enabled ? "Enabled" : "Disabled";

    public string ToggleEnabledLabel => Enabled ? "Disable" : "Enable";
}
