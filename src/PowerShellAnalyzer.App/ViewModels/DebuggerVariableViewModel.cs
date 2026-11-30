using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class DebuggerVariableViewModel : ViewModelBase
{
    public DebuggerVariableViewModel(DebugVariableInfo variableInfo)
    {
        VariableInfo = variableInfo;
    }

    public DebugVariableInfo VariableInfo { get; }

    public string Name => VariableInfo.Name;

    public string TypeName => VariableInfo.TypeName;

    public string DisplayValue => VariableInfo.DisplayValue;

    public object? RawValue => VariableInfo.RawValue;

    public bool HasChange => VariableInfo.Change is not null;

    public bool HasPreviousValue => VariableInfo.Change is { IsNew: false };

    public string? PreviousDisplayValue => VariableInfo.Change?.PreviousDisplayValue;

    public string? ChangeLabel => VariableInfo.Change switch
    {
        { IsNew: true } => "New since previous stop",
        { } => "Changed since previous stop",
        _ => null
    };

    public string? PreviousValueLabel => HasPreviousValue ? $"Previous value ({VariableInfo.Change!.PreviousTypeName})" : null;

    public string ValueTooltip => HasChange ? $"{ChangeLabel}. Select View Value for details." : DisplayValue;

    public string Summary => $"{Name} = {DisplayValue}";
}
