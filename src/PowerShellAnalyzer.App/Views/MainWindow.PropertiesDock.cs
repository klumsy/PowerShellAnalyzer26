using System.ComponentModel;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private RunspaceTabViewModel? _propertiesDockRunspace;
    private bool _propertiesInOutput;
    private bool _showDebugger;
    private bool? _showOutputDockDebugger;

    private bool IsOutputDockDebuggerVisible => _showOutputDockDebugger ??
        (_showDebugger && _trackedViewModel?.IsPropertyPaneVisible == true);

    private void TrackPropertiesDockRunspace(RunspaceTabViewModel? runspace)
    {
        if (ReferenceEquals(_propertiesDockRunspace, runspace))
        {
            return;
        }

        if (InspectorPropertiesView.PrepareForLayoutChange())
        {
            RunspaceWorkspace.FocusPropertiesDockControl();
        }
        if (_propertiesDockRunspace is not null)
        {
            _propertiesDockRunspace.PropertyChanged -= OnPropertiesDockRunspaceChanged;
        }

        _propertiesDockRunspace = runspace;
        if (runspace is not null)
        {
            runspace.PropertyChanged += OnPropertiesDockRunspaceChanged;
        }

        SyncPropertiesPlacement();
    }

    private void OnPropertiesDockRunspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RunspaceTabViewModel.IsPropertiesDockedInOutput))
        {
            SyncPropertiesPlacement();
        }
    }

    private void SyncPropertiesPlacement()
    {
        var docked = _propertiesDockRunspace is { IsPropertiesDockedInOutput: true };
        if (docked == _propertiesInOutput)
        {
            return;
        }

        var hadFocus = InspectorPropertiesView.PrepareForLayoutChange();
        _propertiesInOutput = docked;
        if (docked)
        {
            InspectorModeDetails.Children.Remove(InspectorPropertiesView);
            RunspaceWorkspace.SetDockedPropertiesView(InspectorPropertiesView);
        }
        else
        {
            RunspaceWorkspace.SetDockedPropertiesView(null);
            InspectorModeDetails.Children.Add(InspectorPropertiesView);
        }

        SyncInspectorModePresentation();
        if (hadFocus)
        {
            RunspaceWorkspace.FocusPropertiesDockControl();
        }
    }

    private void SyncInspectorModePresentation()
    {
        var showDebugger = _propertiesInOutput ? IsOutputDockDebuggerVisible : _showDebugger;
        InspectorPropertiesModeButton.IsChecked = !_showDebugger;
        InspectorPropertiesModeButton.IsVisible = RestorePropertiesPaneButton.IsVisible = !_propertiesInOutput;
        InspectorDebuggerModeButton.IsChecked = showDebugger;
        HideDockedDebuggerPaneButton.IsVisible = _propertiesInOutput;
        InspectorPropertiesView.IsVisible = _propertiesInOutput || !_showDebugger;
        InspectorDebuggerView.IsVisible = showDebugger;
        SyncSidePaneLayout();
    }
}
