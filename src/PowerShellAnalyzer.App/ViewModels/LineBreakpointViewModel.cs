using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class LineBreakpointViewModel : ViewModelBase
{
    internal LineBreakpointViewModel(BreakpointInfo breakpoint)
    {
        Id = breakpoint.Id;
        Path = breakpoint.Path;
        Line = breakpoint.Line;
        Column = breakpoint.Column;
        Update(breakpoint);
    }

    public int Id { get; }

    public string Path { get; }

    public string FileName => System.IO.Path.GetFileName(Path);

    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? string.Empty;

    public int Line { get; }

    public int Column { get; }

    public string Location => Column > 0 ? $"{Line}:{Column}" : $"{Line}";

    private string? _condition;
    private bool _hasCustomAction;

    public string? Condition => _condition;

    public string ConditionLabel => _hasCustomAction ? "Custom action" : Condition ?? string.Empty;

    public bool CanEditCondition => !_hasCustomAction;

    internal void Update(BreakpointInfo breakpoint)
    {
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

    public string State => Enabled ? "Enabled" : "Disabled";

    public string ToggleEnabledLabel => Enabled ? "Disable" : "Enable";
}
