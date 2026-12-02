using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class BreakpointsWindow
{
    private bool _editingBatch;
    private bool _replacingBreakpointSelection;

    private void OnSelectShownClick(object? sender, RoutedEventArgs args)
    {
        BreakpointGrid.Focus(NavigationMethod.Tab);
        SelectShownBreakpoints();
    }

    private void SelectShownBreakpoints()
    {
        RefreshBreakpointFilter();
        ReplaceBreakpointSelection(BreakpointGrid.CollectionView?.OfType<BreakpointViewModel>().ToArray() ?? []);
    }

    private void ReplaceBreakpointSelection(IReadOnlyList<BreakpointViewModel> rows)
    {
        _replacingBreakpointSelection = true;
        try
        {
            BreakpointGrid.SelectedItems.Clear();
            foreach (var row in rows)
            {
                BreakpointGrid.SelectedItems.Add(row);
            }
        }
        finally
        {
            _replacingBreakpointSelection = false;
            RefreshBatchActions();
        }
    }

    private void RefreshBatchActions()
    {
        if (_replacingBreakpointSelection)
        {
            return;
        }

        var count = BreakpointGrid.SelectedItems.Count;
        BatchBreakpointActions.IsVisible = count > 1;
        SingleBreakpointActions.IsVisible = count <= 1;
        BreakpointSelectionCount.Text = $"{count} selected";
        if (count > 1)
        {
            var rows = BreakpointGrid.SelectedItems.OfType<BreakpointViewModel>();
            EnableSelectedBreakpointsButton.IsEnabled = !_editingBatch && rows.Any(row => !row.Enabled);
            DisableSelectedBreakpointsButton.IsEnabled = !_editingBatch && rows.Any(row => row.Enabled);
            RemoveSelectedBreakpointsButton.IsEnabled = !_editingBatch;
        }
    }

    private async void OnEnableSelectedClick(object? sender, RoutedEventArgs args) =>
        await EditSelectedBreakpointsAsync(BreakpointBatchChange.Enable);

    private async void OnDisableSelectedClick(object? sender, RoutedEventArgs args) =>
        await EditSelectedBreakpointsAsync(BreakpointBatchChange.Disable);

    private async void OnRemoveSelectedClick(object? sender, RoutedEventArgs args) =>
        await EditSelectedBreakpointsAsync(BreakpointBatchChange.Remove);

    private async Task EditSelectedBreakpointsAsync(BreakpointBatchChange change)
    {
        if (_editingBatch || DataContext is not MainWindowViewModel { SelectedRunspace: { } runspace } viewModel)
        {
            return;
        }

        RefreshBreakpointFilter();
        var selection = BreakpointGrid.SelectedItems.OfType<BreakpointViewModel>().ToHashSet();
        var rows = BreakpointGrid.CollectionView?.OfType<BreakpointViewModel>().Where(selection.Contains).ToArray() ?? [];
        if (rows.Length < 2 || rows.Length != selection.Count)
        {
            return;
        }

        if (viewModel.CaptureBreakpointEditContext(runspace) is not { } context)
        {
            runspace.StatusText = MainWindowViewModel.BreakpointEditorContextChanged;
            return;
        }

        var expected = rows.Select(row => row.NativeDefinition).ToArray();
        var revision = _breakpointSelectionRevision;
        _editingBatch = true;
        RefreshBatchActions();
        try
        {
            if (change == BreakpointBatchChange.Remove)
            {
                var review = new BreakpointBatchRemovalWindow(runspace.Name, rows);
                await ShowBreakpointEditorAsync(review);
                if (!review.Confirmed || !IsVisible || !ReferenceEquals(DataContext, viewModel) ||
                    !ReferenceEquals(viewModel.SelectedRunspace, runspace))
                {
                    return;
                }
                if (revision != _breakpointSelectionRevision)
                {
                    runspace.StatusText = "The breakpoint selection changed. Nothing was removed.";
                    return;
                }
            }

            await viewModel.ChangeSelectedBreakpointsAsync(runspace, expected, change, context);
        }
        finally
        {
            _editingBatch = false;
            if (IsVisible)
            {
                RefreshBreakpointFilter();
                BreakpointGrid.Focus(NavigationMethod.Tab);
            }
        }
    }
}
