using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public sealed class InspectorDetailsTreeView : TreeView
{
    protected override Type StyleKeyOverride => typeof(TreeView);

    internal event Action<TreeViewItem>? SelectedRowTapped;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // Browse can focus a disclosure without selecting it. Start Down from that
        // branch instead of letting TreeView's empty-selection fallback pick the root.
        if (!e.Handled && e.Key == Key.Down && e.KeyModifiers == KeyModifiers.None && SelectedItem is null &&
            e.Source is TreeViewItem { IsFocused: true, IsExpanded: true } branch &&
            branch.ContainerFromIndex(0) is TreeViewItem child && child.Focus(NavigationMethod.Directional))
        {
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    public override bool UpdateSelectionFromEvent(Control container, RoutedEventArgs eventArgs)
    {
        if (container.DataContext is PropertyNodeViewModel { IsCollectionPage: true })
        {
            return true;
        }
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
