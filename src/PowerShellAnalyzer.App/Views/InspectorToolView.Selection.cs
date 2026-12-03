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
    private long _inspectorTreeReveal;

    private void CancelInspectorTreeReveal() => _inspectorTreeReveal++;

    private void OnInspectorGoToTreeMatchClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { SelectedRunspace: { } runspace } owner ||
            !InspectorGoToTreeMatch.IsEffectivelyVisible || !InspectorGoToTreeMatch.IsEffectivelyEnabled)
        {
            return;
        }

        RevealInspectorTreePath(owner, runspace, runspace.FindInspectorTreeMatchPath(), selectNode: true);
    }

    private void OnInspectorBrowseItemsClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, DataContext: PropertyEntryViewModel entry })
        {
            BrowseInspectorItems(entry);
        }
    }

    private bool BrowseInspectorItems(PropertyEntryViewModel entry)
    {
        if (!CanBrowseInspectorItems || _edit?.Entry is { IsEditing: true } or { IsCommitting: true } ||
            GetCurrentPropertySheetRunspace() is not { } runspace || !runspace.InspectorEntries.Contains(entry) ||
            DataContext is not MainWindowViewModel owner)
        {
            return false;
        }

        return RevealInspectorTreePath(owner, runspace, runspace.FindInspectorCollectionPath(entry), selectNode: false);
    }

    private bool RevealInspectorTreePath(MainWindowViewModel owner, RunspaceTabViewModel runspace,
        IReadOnlyList<PropertyNodeViewModel> path, bool selectNode, bool requireCurrentSelection = false)
    {
        if (path.Count == 0 || TopLevel.GetTopLevel(this) is not { FocusManager: { } focus } topLevel)
        {
            return false;
        }

        var node = path[^1];
        var tree = runspace.PropertyTree;
        var snapshot = runspace.CurrentInspectorSnapshot;
        var target = runspace.InspectedTarget;
        var sheetSelection = runspace.SelectedInspectorEntry;
        var treeSelection = runspace.SelectedPropertyNode;
        var selectionSource = runspace.InspectorSelectionSource;
        var origin = focus.GetFocusedElement();
        var request = ++_inspectorTreeReveal;
        InspectorDetailsTabs.SelectedIndex = 0;
        InspectorDetailsToggle.IsChecked = true;
        for (var index = 0; index < path.Count - (selectNode ? 1 : 0); index++)
        {
            path[index].IsExpanded = true;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (request != _inspectorTreeReveal || !ReferenceEquals(DataContext, owner) ||
                !ReferenceEquals(owner.SelectedRunspace, runspace) || !ReferenceEquals(runspace.PropertyTree, tree) ||
                !ReferenceEquals(runspace.CurrentInspectorSnapshot, snapshot) || !ReferenceEquals(runspace.InspectedTarget, target) ||
                ((!selectNode || requireCurrentSelection) && (!ReferenceEquals(runspace.SelectedInspectorEntry, sheetSelection) ||
                    !ReferenceEquals(runspace.SelectedPropertyNode, treeSelection) || runspace.InspectorSelectionSource != selectionSource)) ||
                !InspectorDetailsTree.IsEffectivelyVisible || !ReferenceEquals(InspectorDetailsTree.ItemsSource, tree) ||
                !ReferenceEquals(TopLevel.GetTopLevel(this), topLevel) || !ReferenceEquals(focus.GetFocusedElement(), origin) ||
                InspectorDetailsTree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(item =>
                    item.IsEffectivelyVisible && ReferenceEquals(item.DataContext, node)) is not { } row ||
                row.GetVisualDescendants().OfType<Control>().FirstOrDefault(control =>
                    control.Name == "PART_Header" && ReferenceEquals(control.TemplatedParent, row)) is not { } header)
            {
                return;
            }

            if (selectNode)
            {
                InspectorDetailsTree.SetCurrentValue(TreeView.SelectedItemProperty, node);
                if (ReferenceEquals(runspace.SelectedPropertyNode, node))
                {
                    MainWindowViewModel.ActivateInspectorTreeSelection(runspace);
                }
            }
            row.Focus(NavigationMethod.Tab);
            // An expanded TreeViewItem also contains its descendants. Scroll the header, not the branch.
            header.BringIntoView();
        }, DispatcherPriority.Loaded);
        return true;
    }

    private void ConfigureInspectorSelection()
    {
        InspectorTargetPicker.PropertyChanged += OnInspectorCollectionChanged;
        InspectorPropertySheetList.PropertyChanged += OnInspectorCollectionChanged;
        InspectorDetailsTree.PropertyChanged += OnInspectorCollectionChanged;
        InspectorDetailsTree.AddHandler(PointerPressedEvent, OnSelectedTreeRowPressed, RoutingStrategies.Tunnel);
        InspectorDetailsTree.SelectedRowTapped += ActivateSelectedTreeRow;
        InspectorDetailsTree.AddHandler(KeyDownEvent, OnSelectedTreeRowKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnInspectorCollectionChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ItemsControl.ItemsSourceProperty)
        {
            if (ReferenceEquals(sender, InspectorPropertySheetList))
            {
                InvalidateMeasure();
            }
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
        if (ReferenceEquals(InspectorPropertySheetList.ItemsSource, runspace.InspectorSheetItems))
        {
            InspectorPropertySheetList.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, runspace.InspectorSheetSelection);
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

    private void OnInspectorSelectionLockClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { SelectedRunspace: { } runspace } viewModel &&
            ReferenceEquals(InspectorTargetPicker.ItemsSource, runspace.InspectorTargets))
        {
            viewModel.ToggleInspectorSelectionLock(runspace);
            InspectorSelectionLock.SetCurrentValue(ToggleButton.IsCheckedProperty, runspace.IsInspectorSelectionLocked);
        }
    }

    private void OnPropertySheetSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, InspectorPropertySheetList) || GetCurrentPropertySheetRunspace() is not { } runspace)
        {
            return;
        }

        if (InspectorPropertySheetList.SelectedItem is PropertyEntryViewModel entry && runspace.InspectorEntries.Contains(entry))
        {
            runspace.SelectedInspectorEntry = entry;
        }
        else if (InspectorPropertySheetList.SelectedItem is InspectorInlineRowViewModel nested)
        {
            MainWindowViewModel.ActivateInspectorInlineRow(runspace, nested);
        }
        else if (InspectorPropertySheetList.SelectedItem is InspectorCategoryHeader header &&
            runspace.InspectorSheetSelection is { } selected)
        {
            // Directional focus may land on a disclosure, but the highlighted data row still owns the actions.
            var items = runspace.InspectorSheetItems;
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(GetCurrentPropertySheetRunspace(), runspace) && ReferenceEquals(runspace.InspectorSheetItems, items) &&
                    ReferenceEquals(InspectorPropertySheetList.SelectedItem, header) && ReferenceEquals(runspace.InspectorSheetSelection, selected))
                {
                    InspectorPropertySheetList.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, selected);
                }
            }, DispatcherPriority.Loaded);
        }
        else if (InspectorPropertySheetList.SelectedItem is null && runspace.SelectedInspectorEntry is { } previous &&
            e.RemovedItems.Contains(previous) && runspace.InspectorEntries.Contains(previous))
        {
            // An explicit toggle deselects a row that is still in the source. Ignore clears caused by rebinding.
            runspace.SelectedInspectorEntry = null;
        }
        else if (InspectorPropertySheetList.SelectedItem is null && runspace.InspectorSheetSelection is InspectorInlineRowViewModel inline &&
            e.RemovedItems.Contains(inline))
        {
            runspace.SetInlineSelectionPath(null);
            runspace.SelectedPropertyNode = null;
        }
    }

    private void OnPropertySheetGotFocus(object? sender, FocusChangedEventArgs e)
    {
        var row = e.Source as ListBoxItem ?? (e.Source as Control)?.FindAncestorOfType<ListBoxItem>();
        if (row?.DataContext is PropertyEntryViewModel entry &&
            e.NavigationMethod is NavigationMethod.Pointer or NavigationMethod.Tab or NavigationMethod.Directional &&
            ReferenceEquals(entry, InspectorPropertySheetList.SelectedItem) &&
            GetCurrentPropertySheetRunspace() is { } runspace &&
            ReferenceEquals(entry, runspace.SelectedInspectorEntry) && runspace.InspectorEntries.Contains(entry) &&
            !(e.NavigationMethod == NavigationMethod.Pointer && ItemSelectionEventTriggers.HasToggleSelectionModifier(row, e)))
        {
            // Returning to an already selected sheet row is not a selection change. A toggle-click does not activate it.
            MainWindowViewModel.ActivateInspectorSheetSelection(runspace);
        }
    }

    private RunspaceTabViewModel? GetCurrentPropertySheetRunspace() =>
        DataContext is MainWindowViewModel { SelectedRunspace: { IsUpdatingInspectorSelection: false } runspace } &&
        ReferenceEquals(InspectorPropertySheetList.ItemsSource, runspace.InspectorSheetItems) ? runspace : null;

    private RunspaceTabViewModel? GetCurrentInspectorTreeRunspace() =>
        DataContext is MainWindowViewModel { SelectedRunspace: { IsUpdatingInspectorSelection: false } runspace } &&
        ReferenceEquals(InspectorDetailsTree.ItemsSource, runspace.PropertyTree) ? runspace : null;

    private void OnInspectorTreeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, InspectorDetailsTree) || GetCurrentInspectorTreeRunspace() is not { } runspace)
        {
            return;
        }

        if (InspectorDetailsTree.SelectedItem is PropertyNodeViewModel { IsCollectionPage: true })
        {
            InspectorDetailsTree.SetCurrentValue(TreeView.SelectedItemProperty, runspace.SelectedPropertyNode);
        }
        else if (InspectorDetailsTree.SelectedItem is PropertyNodeViewModel node && ContainsNode(runspace.PropertyTree, node))
        {
            runspace.SelectedPropertyNode = node;
        }
        else if (InspectorDetailsTree.SelectedItem is null && runspace.SelectedPropertyNode is { } previous &&
            e.RemovedItems.Contains(previous) && ContainsNode(runspace.PropertyTree, previous))
        {
            MainWindowViewModel.ClearInspectorTreeSelection(runspace);
        }

        static bool ContainsNode(IEnumerable<PropertyNodeViewModel> nodes, PropertyNodeViewModel target) =>
            nodes.Any(node => ReferenceEquals(node, target) || ContainsNode(node.Children, target));
    }

    private void OnSelectedTreeRowPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type == PointerType.Touch || e.KeyModifiers != KeyModifiers.None || e.Source is not Control source ||
            source is Button || source.FindAncestorOfType<Button>() is not null ||
            e.GetCurrentPoint(source).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            FindSourceTreeRow(source) is not { } row ||
            row.GetVisualDescendants().OfType<Control>().FirstOrDefault(control =>
                control.Name == "PART_Header" && ReferenceEquals(control.TemplatedParent, row)) is not { } header ||
            !new Rect(header.Bounds.Size).Contains(e.GetPosition(header)))
        {
            return;
        }

        ActivateSelectedTreeRow(row);
    }

    private async void OnSelectedTreeRowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta &&
            e.Source is Control editOrigin && FindInspectorActionRow(InspectorDetailsTree, editOrigin, fallbackToSelection: true) is
                { DataContext: PropertyNodeViewModel { CanOpenTreeEditor: true } editable })
        {
            e.Handled = true;
            await OpenInspectorTreeEditorAsync(editable);
            return;
        }

        if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Enter or Key.Space &&
            e.Source is Control source && FindSourceTreeRow(source) is { } row)
        {
            if (row.DataContext is PropertyNodeViewModel { IsCollectionPage: true } marker)
            {
                if (source is not Button && source.FindAncestorOfType<Button>() is null)
                {
                    e.Handled = true;
                    await LoadInspectorCollectionPageAsync(marker, row);
                }
            }
            else
            {
                ActivateSelectedTreeRow(row);
            }
        }
    }

    private static TreeViewItem? FindSourceTreeRow(Control source) =>
        source as TreeViewItem ?? source.FindAncestorOfType<TreeViewItem>();

    private void ActivateSelectedTreeRow(TreeViewItem row)
    {
        // Avalonia does not raise SelectionChanged when input chooses an already highlighted mirror.
        if (GetCurrentInspectorTreeRunspace() is { } runspace && row.DataContext is PropertyNodeViewModel node &&
            ReferenceEquals(node, runspace.SelectedPropertyNode) && ReferenceEquals(node, InspectorDetailsTree.SelectedItem))
        {
            MainWindowViewModel.ActivateInspectorTreeSelection(runspace);
        }
    }
}
