namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private bool _isPropertiesDockedInOutput;

    public bool IsPropertiesDockedInOutput
    {
        get => _isPropertiesDockedInOutput;
        set => SetProperty(ref _isPropertiesDockedInOutput, value);
    }

    private bool _isOutputPropertiesVisible = true;

    public bool IsOutputPropertiesVisible
    {
        get => _isOutputPropertiesVisible;
        internal set => SetProperty(ref _isOutputPropertiesVisible, value);
    }

    internal double? PreferredOutputPropertiesWidth { get; set; }
}
