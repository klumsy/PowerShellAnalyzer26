using Avalonia.Controls;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private void NoteWorkbenchLayoutChange() => _trackedViewModel?.NoteWorkbenchLayoutChange();

    private WorkbenchLayout CaptureWorkbenchLayout()
    {
        var rows = CenterWorkbenchGrid.RowDefinitions;
        var (runspace, editor) = _centerLayout == WorkbenchCenterMode.Balanced
            ? (rows[0].Height, rows[2].Height) : _balancedHeights;
        return new(_preferredSidebarWidth, _preferredInspectorWidth,
            WorkbenchLayout.NormalizeFraction(runspace.Value, editor.Value, 0.5),
            _trackedViewModel?.IsPropertyPaneVisible ?? true, _centerLayout, DocumentArea.IsEditorSplit,
            DocumentArea.PrimaryEditorFraction);
    }

    private void RestoreWorkbenchLayout(WorkbenchLayout layout)
    {
        _preferredSidebarWidth = Math.Max(MinimumSidebarWidth, layout.SidebarWidth);
        _preferredInspectorWidth = Math.Max(MinimumInspectorWidth, layout.InspectorWidth);
        var rows = CenterWorkbenchGrid.RowDefinitions;
        SetCenterLayout(WorkbenchCenterMode.Balanced);
        rows[0].Height = new GridLength(layout.RunspaceFraction, GridUnitType.Star);
        rows[2].Height = new GridLength(1 - layout.RunspaceFraction, GridUnitType.Star);
        DocumentArea.RestoreEditorLayout(layout.EditorSplit, layout.PrimaryEditorFraction);
        SetCenterLayout(layout.CenterMode);
        SyncSidePaneLayout();
    }
}
