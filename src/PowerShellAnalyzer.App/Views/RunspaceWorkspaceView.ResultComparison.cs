using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private bool _selectedOutputComparisonOpen;

    private void AddSelectedOutputComparison(ContextMenu menu, TreeDataGrid grid, RunspaceTabViewModel runspace,
        GroupedResultBatch batch, Func<bool> menuIsCurrent)
    {
        if (batch.Source.RowSelection is not { } selection) return;
        var item = new MenuItem
        {
            Header = "Compare Selected Outputs...", StaysOpenOnClick = true,
            IsEnabled = !_selectedOutputComparisonOpen && !runspace.IsBusy && !runspace.IsDebuggerStopped,
        };
        const string order = "The earlier pipeline output is the baseline.";
        ToolTip.SetTip(item, order);
        AutomationProperties.SetHelpText(item, order);
        var retired = false;
        menu.Opened += (_, _) => selection.SelectionChanged += RetireOnSelectionChange;
        menu.Closed += (_, _) => selection.SelectionChanged -= RetireOnSelectionChange;
        item.Click += async (_, _) =>
        {
            var current = !retired && item.IsEnabled && menuIsCurrent();
            menu.Close();
            if (current) await ShowSelectedOutputComparisonAsync(grid, runspace, batch);
        };
        menu.Items.Add(item);

        void RetireOnSelectionChange(object? sender, EventArgs e)
        {
            retired = true;
            item.IsEnabled = false;
        }
    }

    private async Task ShowSelectedOutputComparisonAsync(TreeDataGrid grid, RunspaceTabViewModel runspace, GroupedResultBatch batch)
    {
        if (_selectedOutputComparisonOpen || batch.Source.RowSelection is not { } selection ||
            this.FindAncestorOfType<MainWindow>() is not { DataContext: MainWindowViewModel owner } window)
            return;
        var history = runspace.ResultHistory;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(history.Token);
        if (!IsCurrent()) return;
        var rows = batch.Outputs.Select(node => node.Row!).OrderBy(row => row.OutputIndex).ToArray();
        var originFocus = window.FocusManager?.GetFocusedElement();
        _selectedOutputComparisonOpen = true;
        selection.SelectionChanged += Retire;
        owner.PropertyChanged += OnOwnerChanged;
        runspace.PropertyChanged += OnRunspaceChanged;
        window.DataContextChanged += Retire;
        window.Closed += Retire;
        try
        {
            var comparison = await owner.CompareResultPropertiesAsync(runspace, history,
                rows[0], MarkedResultListItem.Describe(rows[0]), rows[1], MarkedResultListItem.Describe(rows[1]), lifetime.Token);
            if (!IsCurrent() || window.FocusManager?.GetFocusedElement() is { } focused &&
                focused is not TopLevel && !ReferenceEquals(focused, originFocus)) return;
            if (comparison is null)
            {
                owner.StatusText = "The selected outputs are no longer available for comparison.";
                return;
            }

            var dialog = new InspectorComparisonWindow { DataContext = comparison };
            var activate = window.IsActive && dialog.ShowActivated;
            var closed = dialog.ShowDialog(window);
            if (activate && dialog.IsVisible && !dialog.IsActive) dialog.Activate();
            await closed;
            if (IsCurrent())
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (window.IsVisible && ReferenceEquals(window.DataContext, owner) && ReferenceEquals(runspace.ResultHistory, history) &&
                        IsCurrentGroupedResultBatch(grid, runspace, batch) && !grid.IsKeyboardFocusWithin &&
                        window.FocusManager?.GetFocusedElement() is null or TopLevel)
                        grid.Focus(NavigationMethod.Tab);
                }, DispatcherPriority.Loaded);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (InvalidOperationException error)
        {
            if (IsCurrent()) owner.StatusText = $"Could not compare the selected outputs. {error.Message}";
        }
        finally
        {
            _selectedOutputComparisonOpen = false;
            selection.SelectionChanged -= Retire;
            owner.PropertyChanged -= OnOwnerChanged;
            runspace.PropertyChanged -= OnRunspaceChanged;
            window.DataContextChanged -= Retire;
            window.Closed -= Retire;
        }

        bool IsCurrent() => !lifetime.IsCancellationRequested && window.IsVisible && ReferenceEquals(window.DataContext, owner) &&
            ReferenceEquals(runspace.ResultHistory, history) && !runspace.IsBusy && !runspace.IsDebuggerStopped &&
            IsCurrentGroupedResultBatch(grid, runspace, batch);

        void Retire(object? sender, EventArgs e) => lifetime.Cancel();
        void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainWindowViewModel.SelectedRunspace)) lifetime.Cancel();
        }

        void OnRunspaceChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(RunspaceTabViewModel.IsBusy) or nameof(RunspaceTabViewModel.IsDebuggerStopped) or
                nameof(RunspaceTabViewModel.SelectedWorkspaceTab) or nameof(RunspaceTabViewModel.ShowGroupedResults) or
                nameof(RunspaceTabViewModel.GroupedResultsTreeSource)) lifetime.Cancel();
        }
    }
}
