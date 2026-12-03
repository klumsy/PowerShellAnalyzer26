using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private MarkedResultsWindow? _markedResultsWindow;

    private static bool TryGetMarkableOutput(RunspaceTabViewModel runspace, IRow row, out int index)
    {
        index = -1;
        switch (row)
        {
            case { Model: ResultTreeNodeViewModel { Row: { } leaf } }
                when leaf.OutputIndex >= 0 && leaf.OutputIndex < runspace.ResultRows.Count &&
                     ReferenceEquals(runspace.ResultRows[leaf.OutputIndex], leaf.Source):
                index = leaf.OutputIndex;
                return true;
            case IModelIndexableRow
                { Model: HierarchicalResultNodeViewModel { IsPlaceholder: false, IsContinuation: false } root, ModelIndexPath: { Count: 1 } path }
                when path[0] >= 0 && path[0] < runspace.HierarchicalResultRoots.Count &&
                     ReferenceEquals(runspace.HierarchicalResultRoots[path[0]], root):
                index = path[0];
                return true;
            default:
                return false;
        }
    }

    private async void OnMarkedResultsClick(object? sender, RoutedEventArgs e)
    {
        if (_markedResultsWindow is not null || _trackedRunspace is not { IsBusy: false, IsDebuggerStopped: false } runspace ||
            this.FindAncestorOfType<MainWindow>() is not { DataContext: MainWindowViewModel owner } window ||
            owner.CaptureMarkedResults(runspace) is not { } initial)
            return;

        var dialog = new MarkedResultsWindow(() => owner.CaptureMarkedResults(runspace),
            index => owner.TryChangeResultMark(runspace, index, marked: false),
            () => owner.ClearCurrentRunspaceResultMarks(runspace),
            (review, baselineLabel, currentLabel, token) => owner.CompareMarkedResultPropertiesAsync(runspace, review,
                baselineLabel, currentLabel, token));
        _markedResultsWindow = dialog;
        using var retired = CancellationTokenSource.CreateLinkedTokenSource(initial.History.Token);
        owner.PropertyChanged += OnOwnerChanged;
        runspace.PropertyChanged += OnRunspaceChanged;
        window.DataContextChanged += Retire;
        try
        {
            var action = await dialog.ShowDialog<MarkedResultsWindow.ReviewAction?>(window);
            if (action is null || retired.IsCancellationRequested || !owner.IsCurrentMarkedResultReview(runspace, action.Review))
                return;
            if (action.Export)
                await owner.ExportMarkedResultCsvAsync(runspace, action.Review, retired.Token);
            else
            {
                var values = action.Review.Rows.Select(row => row.Source).ToArray();
                await StoreCapturedResultsAsync(window, owner, runspace, initial.History, values,
                    $"{values.Length:N0} marked results in original pipeline order.", values.Length,
                    () => !retired.IsCancellationRequested && owner.IsCurrentMarkedResultReview(runspace, action.Review), fromMarks: true);
            }
        }
        finally
        {
            owner.PropertyChanged -= OnOwnerChanged;
            runspace.PropertyChanged -= OnRunspaceChanged;
            window.DataContextChanged -= Retire;
            _markedResultsWindow = null;
        }

        void OnOwnerChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(MainWindowViewModel.SelectedRunspace)) Retire(sender, args);
        }

        void OnRunspaceChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName is nameof(RunspaceTabViewModel.SelectedWorkspaceTab) or nameof(RunspaceTabViewModel.IsBusy) or
                nameof(RunspaceTabViewModel.IsDebuggerStopped) or nameof(RunspaceTabViewModel.IsTraceResultsMode))
                Retire(sender, args);
        }

        void Retire(object? sender, EventArgs args)
        {
            retired.Cancel();
            if (dialog.IsVisible) dialog.Close();
        }
    }
}
