namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView
{
    internal bool PrepareForLayoutChange()
    {
        var hadFocus = IsKeyboardFocusWithin || InspectorTargetPicker.IsDropDownOpen;
        CancelActiveEdit();
        InspectorTargetPicker.IsDropDownOpen = false;
        return hadFocus;
    }
}
