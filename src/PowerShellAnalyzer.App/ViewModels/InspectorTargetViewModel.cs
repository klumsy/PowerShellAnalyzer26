namespace PowerShellAnalyzer.App.ViewModels;

public sealed class InspectorTargetViewModel
{
    public InspectorTargetViewModel(string displayName, object rawValue)
    {
        DisplayName = displayName;
        RawValue = rawValue;
    }

    public string DisplayName { get; }

    public object RawValue { get; }
}
