using Avalonia.Input;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView
{
    internal bool FocusInspectionTarget() => InspectorTargetPicker.Focus(NavigationMethod.Tab);

    internal bool PrepareForLayoutChange()
    {
        var hadFocus = IsKeyboardFocusWithin || InspectorTargetPicker.IsDropDownOpen;
        CancelInspectorMatchReveal();
        CancelColumnResize();
        CancelDetailsResize();
        CancelActiveEdit();
        InspectorTargetPicker.IsDropDownOpen = false;
        return hadFocus;
    }
}
