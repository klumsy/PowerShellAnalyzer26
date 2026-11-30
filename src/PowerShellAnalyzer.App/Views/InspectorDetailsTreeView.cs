using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace PowerShellAnalyzer.App.Views;

public sealed class InspectorDetailsTreeView : TreeView
{
    protected override Type StyleKeyOverride => typeof(TreeView);

    internal event Action<TreeViewItem>? SelectedRowTapped;

    public override bool UpdateSelectionFromEvent(Control container, RoutedEventArgs eventArgs)
    {
        var selected = SelectedItem;
        var sameRowTouch = eventArgs is PointerReleasedEventArgs
        {
            Pointer.Type: PointerType.Touch,
            Properties.PointerUpdateKind: PointerUpdateKind.LeftButtonReleased,
            KeyModifiers: KeyModifiers.None
        } && selected is not null && ReferenceEquals(selected, container.DataContext);

        // Let TreeViewItem and TreeView honor native gesture capture, panel and release bounds.
        // A tap on an already highlighted row has no SelectionChanged to report the user's choice.
        var handled = base.UpdateSelectionFromEvent(container, eventArgs);
        if (handled && sameRowTouch && container is TreeViewItem row && ReferenceEquals(selected, SelectedItem))
        {
            SelectedRowTapped?.Invoke(row);
        }
        return handled;
    }
}
