using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView
{
    private long _inspectorMatchReveal;

    private void CancelInspectorMatchReveal() => _inspectorMatchReveal++;

    private void OnInspectorGoToTreeMatchClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { SelectedRunspace: { } runspace } owner ||
            !InspectorGoToTreeMatch.IsEffectivelyVisible || !InspectorGoToTreeMatch.IsEffectivelyEnabled ||
            TopLevel.GetTopLevel(this) is not { FocusManager: { } focus } topLevel)
        {
            return;
        }

        var path = runspace.FindInspectorTreeMatchPath();
        if (path.Count == 0)
        {
            return;
        }

        var match = path[^1];
        var tree = runspace.PropertyTree;
        var origin = focus.GetFocusedElement();
        var request = ++_inspectorMatchReveal;
        InspectorDetailsTabs.SelectedIndex = 0;
        InspectorDetailsToggle.IsChecked = true;
        for (var index = 0; index < path.Count - 1; index++)
        {
            path[index].IsExpanded = true;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (request != _inspectorMatchReveal || !ReferenceEquals(DataContext, owner) ||
                !ReferenceEquals(owner.SelectedRunspace, runspace) || !ReferenceEquals(runspace.PropertyTree, tree) ||
                !InspectorDetailsTree.IsEffectivelyVisible || !ReferenceEquals(InspectorDetailsTree.ItemsSource, tree) ||
                !ReferenceEquals(TopLevel.GetTopLevel(this), topLevel) || !ReferenceEquals(focus.GetFocusedElement(), origin) ||
                InspectorDetailsTree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(item =>
                    item.IsEffectivelyVisible && ReferenceEquals(item.DataContext, match)) is not { } row ||
                row.GetVisualDescendants().OfType<Control>().FirstOrDefault(control =>
                    control.Name == "PART_Header" && ReferenceEquals(control.TemplatedParent, row)) is not { } header)
            {
                return;
            }

            InspectorDetailsTree.SetCurrentValue(TreeView.SelectedItemProperty, match);
            row.Focus(NavigationMethod.Tab);
            // An expanded TreeViewItem also contains its descendants. Scroll the header, not the branch.
            header.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void ConfigureInspectorSelection()
    {
        InspectorTargetPicker.PropertyChanged += OnInspectorCollectionChanged;
        InspectorPropertySheetList.PropertyChanged += OnInspectorCollectionChanged;
        InspectorDetailsTree.PropertyChanged += OnInspectorCollectionChanged;
    }

    private void OnInspectorCollectionChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ItemsControl.ItemsSourceProperty)
        {
            // A saved selection may have bound before the current source was installed.
            Dispatcher.UIThread.Post(RestoreInspectorSelection, DispatcherPriority.Loaded);
        }
    }

    private void RestoreInspectorSelection()
    {
        if (DataContext is not MainWindowViewModel { SelectedRunspace: { } runspace })
        {
            return;
        }

        if (ReferenceEquals(InspectorTargetPicker.ItemsSource, runspace.InspectorTargets))
        {
            InspectorTargetPicker.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, runspace.SelectedInspectorTarget);
        }
        if (ReferenceEquals(InspectorPropertySheetList.ItemsSource, runspace.InspectorEntries))
        {
            InspectorPropertySheetList.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, runspace.SelectedInspectorEntry);
        }
        if (ReferenceEquals(InspectorDetailsTree.ItemsSource, runspace.PropertyTree))
        {
            InspectorDetailsTree.SetCurrentValue(TreeView.SelectedItemProperty, runspace.SelectedPropertyNode);
        }
    }

    private void OnInspectionTargetChanged(object? sender, SelectionChangedEventArgs e)
    {
        // Ignore transient clears during source replacement, especially across runspaces.
        if (ReferenceEquals(e.Source, InspectorTargetPicker) &&
            DataContext is MainWindowViewModel { SelectedRunspace: { } runspace } &&
            ReferenceEquals(InspectorTargetPicker.ItemsSource, runspace.InspectorTargets) &&
            InspectorTargetPicker.SelectedItem is InspectorTargetViewModel target && runspace.InspectorTargets.Contains(target))
        {
            runspace.SelectedInspectorTarget = target;
        }
    }

    private void OnPropertySheetSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, InspectorPropertySheetList) &&
            DataContext is MainWindowViewModel { SelectedRunspace: { IsApplyingInspectorFilter: false } runspace } &&
            ReferenceEquals(InspectorPropertySheetList.ItemsSource, runspace.InspectorEntries) &&
            InspectorPropertySheetList.SelectedItem is PropertyEntryViewModel entry && runspace.InspectorEntries.Contains(entry))
        {
            runspace.SelectedInspectorEntry = entry;
        }
    }

    private void OnInspectorTreeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, InspectorDetailsTree) &&
            DataContext is MainWindowViewModel { SelectedRunspace: { IsApplyingInspectorFilter: false } runspace } &&
            ReferenceEquals(InspectorDetailsTree.ItemsSource, runspace.PropertyTree) &&
            InspectorDetailsTree.SelectedItem is PropertyNodeViewModel node && ContainsNode(runspace.PropertyTree, node))
        {
            runspace.SelectedPropertyNode = node;
        }

        static bool ContainsNode(IEnumerable<PropertyNodeViewModel> nodes, PropertyNodeViewModel target) =>
            nodes.Any(node => ReferenceEquals(node, target) || ContainsNode(node.Children, target));
    }
}
