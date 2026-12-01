using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private CapturedPropertyComparison.Snapshot? _inspectorBaseline;

    public CapturedPropertyComparison.Snapshot? InspectorBaseline
    {
        get => _inspectorBaseline;
        internal set
        {
            if (SetProperty(ref _inspectorBaseline, value))
            {
                OnPropertyChanged(nameof(CanCompareInspectorBaseline));
            }
        }
    }

    public bool CanCompareInspectorBaseline => InspectorBaseline is not null && CurrentInspectorSnapshot is not null;
}
