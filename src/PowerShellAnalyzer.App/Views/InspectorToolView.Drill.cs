using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView
{
    private void BeginInspectorDrill(InspectorRowAction action, CapturedInspectionValue value, bool fromTree)
    {
        if (!action.Menu.IsOpen || !IsCurrentInspectorRowAction(action)) return;
        action.Menu.Close();
        Dispatcher.UIThread.Post(() =>
        {
            if (IsCurrentInspectorRowCapture(action) && ReferenceEquals(GetInspectorRowValue(action, drill: true), value))
                action.Owner.DrillInspector(action.Runspace, action.Target, value, action.Capture.Path, fromTree);
        }, DispatcherPriority.Background);
    }

    private async void OnReturnToInspectorParentClick(object? sender, RoutedEventArgs e)
    {
        if (HasActiveInspectorEdit || DataContext is not MainWindowViewModel owner ||
            GetCurrentPropertySheetRunspace() is not { } runspace || runspace.IsReadingInspectorProperty ||
            runspace.ReturnFromInspectorDrill() is not { } visit) return;

        var read = runspace.InspectorTargetRead;
        var revision = runspace.ExecutionRevision;
        var focus = TopLevel.GetTopLevel(this)?.FocusManager;
        var origin = focus?.GetFocusedElement();
        await read;
        if (!ReferenceEquals(DataContext, owner) || !ReferenceEquals(GetCurrentPropertySheetRunspace(), runspace) ||
            !ReferenceEquals(runspace.InspectorTargetRead, read) || runspace.ExecutionRevision != revision ||
            !ReferenceEquals(runspace.SelectedInspectorTarget, visit.Target) || runspace.InspectorSearchText != visit.Filter ||
            runspace.CurrentInspectorSnapshot is not { IsPreview: false } ||
            (focus?.GetFocusedElement() is { } current && current is not TopLevel && !ReferenceEquals(current, origin))) return;

        var trail = runspace.FindInspectorTreeTrail(visit.Path);
        if (trail.LastOrDefault()?.DrillValue?.Value is not { } member ||
            !RunspaceTabViewModel.IsSameInspectorObject(member, visit.Child.RawValue))
        {
            owner.StatusText = "Returned to parent; the inspected member is no longer at that path.";
            InspectorPropertyFilter.Focus(NavigationMethod.Tab);
            return;
        }
        if (visit.FromTree && HasRoomForInspectorTree() &&
            RevealInspectorTreePath(owner, runspace, trail, selectNode: true, requireCurrentSelection: true)) return;
        RevealInspectorPathInSheet(owner, runspace, trail);
    }
}
