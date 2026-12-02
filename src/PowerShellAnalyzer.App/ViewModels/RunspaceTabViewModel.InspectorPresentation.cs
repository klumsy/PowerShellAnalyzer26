namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private InspectorPaneSelection _inspectorSelection;
    private bool _inspectorStopHandled;

    internal InspectorPaneSelection InspectorSelection => _inspectorSelection;

    internal void SelectInspectorDebugger(bool debugger, bool propertiesInOutput)
    {
        // A manual choice during execution wins over this run's automatic reveal.
        _inspectorStopHandled |= IsBusy || IsDebuggerStopped;
        var next = propertiesInOutput
            ? _inspectorSelection with { DockedDebugger = debugger, AutomaticDebugger = false }
            : _inspectorSelection with { SidebarDebugger = debugger, AutomaticDebugger = false };
        SetProperty(ref _inspectorSelection, next, nameof(InspectorSelection));
    }

    internal void RevealInspectorForFirstDebugStop()
    {
        if (_inspectorStopHandled) return;
        _inspectorStopHandled = true;
        SetProperty(ref _inspectorSelection, _inspectorSelection with { AutomaticDebugger = true }, nameof(InspectorSelection));
    }

    internal void ResetInspectorDebuggerReveal()
    {
        _inspectorStopHandled = false;
        SetProperty(ref _inspectorSelection, _inspectorSelection with { AutomaticDebugger = false }, nameof(InspectorSelection));
    }
}

internal readonly record struct InspectorPaneSelection(bool SidebarDebugger, bool? DockedDebugger, bool AutomaticDebugger)
{
    internal bool ShowsSidebarDebugger => SidebarDebugger || AutomaticDebugger;

    internal bool ShowsDockedDebugger(bool sidebarVisible) =>
        AutomaticDebugger || (DockedDebugger ?? (SidebarDebugger && sidebarVisible));
}
