namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private bool _isPropertiesDockedInOutput;

    public bool IsPropertiesDockedInOutput
    {
        get => _isPropertiesDockedInOutput;
        set => SetProperty(ref _isPropertiesDockedInOutput, value);
    }

    private bool _isOutputPropertiesVisibilityRequested = true;

    public bool IsOutputPropertiesVisibilityRequested
    {
        get => _isOutputPropertiesVisibilityRequested;
        internal set => SetProperty(ref _isOutputPropertiesVisibilityRequested, value);
    }

    internal double? PreferredOutputPropertiesWidth { get; set; }
}
