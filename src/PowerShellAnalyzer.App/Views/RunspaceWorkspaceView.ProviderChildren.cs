using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private const double CompactProviderActionsWidth = 152;
    private bool _syncingProviderChildGrid;

    private void SyncProviderChildGrid()
    {
        if (_syncingProviderChildGrid) return;
        _syncingProviderChildGrid = true;
        try
        {
            var runspace = _trackedRunspace;
            // A source swap reports transient selections. Keep those off both runspaces.
            if (!ReferenceEquals(ProviderChildGrid.ItemsSource, runspace?.ProviderChildrenView))
                ProviderChildGrid.ItemsSource = runspace?.ProviderChildrenView;
            if (!ReferenceEquals(ProviderChildGrid.SelectedItem, runspace?.SelectedProviderChild))
                ProviderChildGrid.SelectedItem = runspace?.SelectedProviderChild;
        }
        finally
        {
            _syncingProviderChildGrid = false;
        }
    }

    private void OnProviderChildSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_syncingProviderChildGrid && ReferenceEquals(e.Source, ProviderChildGrid) &&
            _trackedRunspace is { } runspace && ReferenceEquals(_viewModel?.SelectedRunspace, runspace) &&
            ReferenceEquals(ProviderChildGrid.ItemsSource, runspace.ProviderChildrenView))
            runspace.SelectedProviderChild = ProviderChildGrid.SelectedItem as ProviderItemViewModel;
    }

    private void OnProviderDetailsPaneSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        ProviderDetailsPane.Classes.Set("compact-actions", e.NewSize.Width is > 0 and < CompactProviderActionsWidth);
        ProviderDetailsPane.Classes.Set("show-child-filter", e.NewSize.Width >= 178);
    }

    private async void OnProviderChildKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None ||
            ProviderChildGrid.SelectedItem is not ProviderItemViewModel child ||
            (e.Source as Visual)?.FindAncestorOfType<DataGridColumnHeader>(includeSelf: true) is not null ||
            DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        e.Handled = true;
        await ActivateProviderChildFromGridAsync(vm, child);
    }

    private async void OnProviderChildDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext is ProviderItemViewModel child &&
            DataContext is MainWindowViewModel vm)
        {
            e.Handled = true;
            await ActivateProviderChildFromGridAsync(vm, child);
        }
    }

    private Task ActivateProviderChildFromGridAsync(MainWindowViewModel vm, ProviderItemViewModel child)
    {
        if (!child.IsContainer)
        {
            return vm.ActivateProviderChildAsync(child);
        }

        NavigateProviderChildFolder(vm, child);
        return Task.CompletedTask;
    }

    private void NavigateProviderChildFolder(MainWindowViewModel vm, ProviderItemViewModel child)
    {
        if (_trackedRunspace is not { SelectedProvider: { } parent } runspace ||
            _trackedProviderSource is not { RowSelection: { } selection } source ||
            !runspace.HasVisibleProviderChild(child) ||
            !TryFindProviderPath(runspace.ProviderItems, default, parent, out var parentPath))
        {
            return;
        }

        var childIndex = parent.Children.IndexOf(child);
        if (childIndex < 0)
        {
            return;
        }

        var childPath = parentPath.Append(childIndex);
        // Reveal the already-known ancestors before selecting the child.
        IndexPath ancestorPath = default;
        foreach (var index in parentPath)
        {
            if (!CanNavigate())
            {
                return;
            }

            ancestorPath = ancestorPath.Append(index);
            source.Expand(ancestorPath);
        }

        if (!CanNavigate())
        {
            return;
        }

        if (ReferenceEquals(selection.SelectedItem, child))
        {
            runspace.SelectedProvider = child;
        }
        else
        {
            selection.SelectedIndex = childPath;
        }

        if (IsCurrentSource() && ReferenceEquals(runspace.SelectedProvider, child) &&
            ReferenceEquals(selection.SelectedItem, child) && source.TryGetModelAt(childPath, out var selected) &&
            ReferenceEquals(selected, child))
        {
            ProviderTreeGrid.RowsPresenter?.BringIntoView(source.Rows.ModelIndexToRowIndex(childPath), new Rect(0, 0, 1, 1));
        }

        bool IsCurrentSource() => ReferenceEquals(DataContext, vm) && ReferenceEquals(vm.SelectedRunspace, runspace) &&
            ReferenceEquals(_trackedRunspace, runspace) && ReferenceEquals(_trackedProviderSource, source) &&
            ReferenceEquals(runspace.ProviderTreeSource, source) && ReferenceEquals(ProviderTreeGrid.Source, source);

        bool CanNavigate() => IsCurrentSource() && ReferenceEquals(runspace.SelectedProvider, parent) &&
            runspace.HasVisibleProviderChild(child) && source.TryGetModelAt(childPath, out var current) &&
            ReferenceEquals(current, child);
    }

    private static bool TryFindProviderPath(IList<ProviderItemViewModel> items, IndexPath parentPath,
        ProviderItemViewModel target, out IndexPath path)
    {
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (ReferenceEquals(item, target))
            {
                path = parentPath.Append(index);
                return true;
            }

            if (item.HasLoadedChildren && TryFindProviderPath(item.Children, parentPath.Append(index), target, out path))
            {
                return true;
            }
        }

        path = default;
        return false;
    }
}
