using System.Management.Automation;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private readonly Stack<InspectorParent> _inspectorParents = new();

    internal Task InspectorTargetRead { get; set; } = Task.CompletedTask;
    internal InspectorParent? ReturningToInspectorParent { get; private set; }

    private InspectorTargetViewModel GetInspectorSourceTarget(InspectorTargetViewModel selected) =>
        _inspectorParents.TryPeek(out var visit) && ReferenceEquals(selected, visit.Child) ? _inspectorParents.Last().Target : selected;

    public bool CanReturnInspectorParent => !IsBusy && !IsDebuggerStopped && !IsRetired &&
        _inspectorParents.TryPeek(out var visit) && ReferenceEquals(SelectedInspectorTarget, visit.Child);

    internal bool CanDrillInspector(object value) => _inspectorParents.Count < 16 &&
        SelectedInspectorTarget is { } parent && !IsSameInspectorObject(parent.RawValue, value) &&
        !_inspectorParents.Any(visit => IsSameInspectorObject(visit.Target.RawValue, value));

    internal static bool IsSameInspectorObject(object first, object second) =>
        ReferenceEquals(Identity(first), Identity(second));

    private static object Identity(object value) =>
        value is PSObject wrapper && wrapper.BaseObject is not PSCustomObject ? wrapper.BaseObject : value;

    internal void DrillInspector(InspectorTargetViewModel child, string path, bool fromTree)
    {
        if (SelectedInspectorTarget is not { } parent || !CanDrillInspector(child.RawValue)) return;
        var pages = InspectorDrillPages.Capture(CurrentInspectorSnapshot, path);
        _inspectorParents.Push(new(parent, child, path, InspectorSearchText, fromTree, pages));
        SelectedInspectorTarget = child;
        InspectorSearchText = string.Empty;
    }

    internal InspectorParent? ReturnFromInspectorDrill()
    {
        if (!CanReturnInspectorParent || !_inspectorParents.TryPop(out var visit)) return null;
        if (!ReferenceEquals(FindInspectorTarget(visit.Target.RawValue), visit.Target))
        {
            ClearInspectorDrill();
            OnPropertyChanged(nameof(CanReturnInspectorParent));
            return null;
        }

        ReturningToInspectorParent = visit;
        try { SelectedInspectorTarget = visit.Target; }
        finally { ReturningToInspectorParent = null; }
        InspectorSearchText = visit.Filter;
        return visit;
    }

    internal void ClearInspectorDrill()
    {
        if (_inspectorParents.Count == 0) return;
        _inspectorParents.Clear();
        OnPropertyChanged(nameof(CanReturnInspectorParent));
    }

    private void OnInspectorDrillTargetChanged()
    {
        if (_inspectorParents.TryPeek(out var visit) && !ReferenceEquals(SelectedInspectorTarget, visit.Child))
            ClearInspectorDrill();
        else
            OnPropertyChanged(nameof(CanReturnInspectorParent));
    }

    internal sealed record InspectorParent(InspectorTargetViewModel Target, InspectorTargetViewModel Child,
        string Path, string Filter, bool FromTree, InspectorDrillPages? Pages);
}
