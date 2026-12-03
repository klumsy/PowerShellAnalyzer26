using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Selection;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private bool _resultPropertiesOpen;

    private async Task ShowGroupedResultPropertiesAsync(TreeDataGrid grid, RunspaceTabViewModel runspace, GroupedResultBatch batch)
    {
        if (_resultPropertiesOpen || batch.Outputs.Length > ResultPropertyReview.MaximumOutputs ||
            this.FindAncestorOfType<MainWindow>() is not { DataContext: MainWindowViewModel owner } window)
            return;

        var history = runspace.ResultHistory;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(history.Token);
        if (!IsCurrent()) return;
        var selection = (ITreeDataGridRowSelectionModel)batch.Source.RowSelection!;
        var rows = batch.Outputs.Select(node => node.Row!).ToArray();
        _resultPropertiesOpen = true;
        selection.SelectionChanged += Retire;
        owner.PropertyChanged += OwnerChanged;
        runspace.PropertyChanged += RunspaceChanged;
        window.DataContextChanged += Retire;
        window.Closed += Retire;
        ResultPropertyReview? review = null;
        try
        {
            review = await runspace.Session.OpenResultPropertyReviewAsync(rows, lifetime.Token);
            if (!IsCurrent()) return;
            if (review is null)
            {
                owner.StatusText = "The selected outputs are no longer available for review.";
                return;
            }
            var dialog = new ResultPropertiesWindow(review, ApplyAsync);
            using var retirement = lifetime.Token.Register(() => Dispatcher.UIThread.Post(dialog.Retire));
            await dialog.ShowDialog(window);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (InvalidOperationException error)
        {
            if (IsCurrent()) owner.StatusText = $"Could not review the selected outputs. {error.Message}";
        }
        finally
        {
            _resultPropertiesOpen = false;
            selection.SelectionChanged -= Retire;
            owner.PropertyChanged -= OwnerChanged;
            runspace.PropertyChanged -= RunspaceChanged;
            window.DataContextChanged -= Retire;
            window.Closed -= Retire;
            if (review is not null) runspace.Session.DiscardResultPropertyReview(review);
        }

        Task<ResultPropertyApplyResult> ApplyAsync(ResultSharedProperty property, string literal) => IsCurrent() && review is not null
            ? owner.ApplyResultPropertiesAsync(runspace, history, review, property, literal, lifetime.Token)
            : Task.FromResult(new ResultPropertyApplyResult([], "The selection changed. Reopen the review to apply changes.", IsRetired: true));

        bool IsCurrent() => !lifetime.IsCancellationRequested && window.IsVisible && ReferenceEquals(window.DataContext, owner) &&
            ReferenceEquals(runspace.ResultHistory, history) && !runspace.IsBusy && !runspace.IsDebuggerStopped &&
            IsCurrentGroupedResultBatch(grid, runspace, batch);

        void OwnerChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(MainWindowViewModel.SelectedRunspace)) lifetime.Cancel();
        }

        void RunspaceChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName is nameof(RunspaceTabViewModel.IsBusy) or nameof(RunspaceTabViewModel.IsDebuggerStopped) or
                nameof(RunspaceTabViewModel.SelectedWorkspaceTab) or nameof(RunspaceTabViewModel.ShowGroupedResults) or
                nameof(RunspaceTabViewModel.GroupedResultsTreeSource)) lifetime.Cancel();
        }

        void Retire(object? sender, EventArgs args) => lifetime.Cancel();
    }
}
