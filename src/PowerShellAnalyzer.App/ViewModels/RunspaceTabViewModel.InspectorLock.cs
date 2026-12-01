namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private bool _isInspectorSelectionLocked;

    public bool IsInspectorSelectionLocked => _isInspectorSelectionLocked;

    public bool CanToggleInspectorSelectionLock => _isInspectorSelectionLocked || !IsDebuggerStopped &&
        SelectedInspectorTarget is { DebuggerScope: null } target &&
        ReferenceEquals(FindInspectorTarget(target.RawValue), target) &&
        ReferenceEquals(InspectedTarget, target) && CurrentInspectorSnapshot is not null;

    public string InspectorSelectionLockAction => IsInspectorSelectionLocked ? "Unlock Properties selection" : "Lock Properties selection";

    public string InspectorSelectionLockHint => IsInspectorSelectionLocked
        ? "Properties is showing the locked object. Unlock to follow selection again."
        : "Keep this object selected while browsing. Choosing another object here or starting a new execution unlocks it.";

    internal void SetInspectorSelectionLock(bool locked)
    {
        if (SetProperty(ref _isInspectorSelectionLocked, locked, nameof(IsInspectorSelectionLocked)))
        {
            OnPropertyChanged(nameof(InspectorSelectionLockAction));
            OnPropertyChanged(nameof(InspectorSelectionLockHint));
            NotifyInspectorSelectionLockAvailability();
        }
    }

    private void NotifyInspectorSelectionLockAvailability() => OnPropertyChanged(nameof(CanToggleInspectorSelectionLock));
}
