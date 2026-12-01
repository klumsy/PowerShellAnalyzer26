namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal void ToggleInspectorSelectionLock(RunspaceTabViewModel runspace)
    {
        if (_isDisposing || !ReferenceEquals(SelectedRunspace, runspace) || !runspace.CanToggleInspectorSelectionLock)
        {
            return;
        }

        var unlock = runspace.IsInspectorSelectionLocked;
        runspace.SetInspectorSelectionLock(!unlock);
        if (!unlock)
        {
            return;
        }

        // Resolve the present selection instead of retaining a second object from a retired projection.
        switch (runspace.SelectedWorkspaceTab)
        {
            case RunspaceWorkspaceTab.ResultsExplorer when !runspace.IsTraceResultsMode:
                ApplyActiveResultSelection(runspace, inspect: true);
                break;
            case RunspaceWorkspaceTab.Console:
                UpdateInspectorFromSelection(runspace);
                break;
            case RunspaceWorkspaceTab.ProviderExplorer:
                UpdateProviderInspectionTarget(runspace);
                break;
        }
    }
}
