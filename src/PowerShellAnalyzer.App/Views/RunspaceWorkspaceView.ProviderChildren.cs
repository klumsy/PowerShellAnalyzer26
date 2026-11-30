using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private HierarchicalTreeDataGridSource<ProviderItemViewModel>? _expandingProviderNavigationSource;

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
            child.IsPlaceholder ||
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
        var priorSource = _expandingProviderNavigationSource;
        _expandingProviderNavigationSource = source;
        try
        {
            // Reveal only the already-known ancestors. Their expansion events must not navigate the detail pane.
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
        }
        finally
        {
            _expandingProviderNavigationSource = priorSource;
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
            runspace.ProviderChildren.Contains(child) && source.TryGetModelAt(childPath, out var current) &&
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
