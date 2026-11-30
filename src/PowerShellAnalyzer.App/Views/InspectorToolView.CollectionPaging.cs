using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView
{
    private async void OnInspectorCollectionPageClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { IsEffectivelyVisible: true, DataContext: PropertyNodeViewModel { IsCollectionPage: true } marker } button)
        {
            await LoadInspectorCollectionPageAsync(marker, button);
        }
    }

    private async Task LoadInspectorCollectionPageAsync(PropertyNodeViewModel marker, Control origin)
    {
        if (DataContext is not MainWindowViewModel owner || GetCurrentInspectorTreeRunspace() is not { } runspace ||
            TopLevel.GetTopLevel(this)?.FocusManager is not { } focus || !InspectorDetailsTree.IsEffectivelyVisible)
        {
            return;
        }

        var wasFocused = ReferenceEquals(focus.GetFocusedElement(), origin);
        if (!await owner.LoadInspectorCollectionPageAsync(runspace, marker) || !wasFocused ||
            runspace.FindInspectorPageParent(marker) is not null || !ReferenceEquals(GetCurrentInspectorTreeRunspace(), runspace) ||
            !InspectorDetailsTree.IsEffectivelyVisible ||
            (focus.GetFocusedElement() is { } current && !ReferenceEquals(current, origin)))
        {
            return;
        }

        var row = InspectorDetailsTree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(item =>
            item.IsEffectivelyVisible && ReferenceEquals(item.DataContext, runspace.SelectedPropertyNode));
        (row as Control ?? InspectorDetailsTree).Focus(NavigationMethod.Tab);
    }
}
