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

    public string Summary => $"{Name} = {DisplayValue}";
}
