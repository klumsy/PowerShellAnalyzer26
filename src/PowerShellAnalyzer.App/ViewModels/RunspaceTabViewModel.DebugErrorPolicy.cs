namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private bool _breakOnErrors;

    public bool BreakOnErrors
    {
        get => _breakOnErrors;
        set
        {
            if (!IsBusy && !IsRetired)
                SetProperty(ref _breakOnErrors, value);
        }
    }
}
