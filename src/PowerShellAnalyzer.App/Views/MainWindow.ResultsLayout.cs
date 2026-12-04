using System.ComponentModel;
using System.Text.Json;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private bool _resultsLayoutInProgress;

    private async void OnSaveResultsLayoutClick(object? sender, RoutedEventArgs e) => await UseResultsLayoutAsync(save: true);
    private async void OnSaveResultsLayoutWithFilterClick(object? sender, RoutedEventArgs e) => await UseResultsLayoutAsync(save: true, includeFilter: true);
    private async void OnApplyResultsLayoutClick(object? sender, RoutedEventArgs e) => await UseResultsLayoutAsync(save: false);

    internal async Task UseResultsLayoutAsync(bool save, bool includeFilter = false)
    {
        if (_resultsLayoutInProgress || !IsVisible || DataContext is not MainWindowViewModel owner ||
            owner.CaptureResultsLayoutTarget() is not { } target) return;

        _resultsLayoutInProgress = true;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(target.History.Token);
        ResultsLayoutReviewWindow? dialog = null;
        Closed += Retire;
        DataContextChanged += Retire;
        owner.PropertyChanged += OnOwnerChanged;
        target.Runspace.PropertyChanged += OnRunspaceChanged;
        try
        {
            var toSave = target.Before;
            if (save && includeFilter)
            {
                var filter = await Task.Run(() => ResultsLayoutFilterProjection.Capture(target.Filter, target.KeepFilter, lifetime.Token),
                    lifetime.Token);
                if (!IsCurrent()) return;
                if (filter is null)
                {
                    owner.StatusText = "This filter has non-portable values or exceeds the layout limits. You can still save the layout without it.";
                    return;
                }
                toSave = toSave with { Filter = filter };
                var saving = new ResultsLayoutReview(toSave, target.Before, "Review criteria before choosing a file.", target.Runspace.Name, saving: true);
                dialog = new ResultsLayoutReviewWindow(saving);
                if (!await dialog.ShowDialog<bool>(this) || !saving.IncludeFilter || !IsCurrent()) return;
                dialog = null;
            }
            var path = await PickWorkspacePathAsync(owner, () => _workspacePicker.PickResultsLayoutPathAsync(this, save));
            if (path is null || !IsCurrent()) return;
            if (save)
            {
                await owner.SaveResultsLayoutAsync(path, toSave, lifetime.Token);
                if (IsCurrent()) owner.StatusText = $"Saved results layout: {Path.GetFileName(path)}";
                return;
            }

            var layout = await owner.ReadResultsLayoutAsync(path, lifetime.Token);
            if (!IsCurrent()) return;
            var review = new ResultsLayoutReview(layout, target.Before, Path.GetFileName(path), target.Runspace.Name);
            dialog = new ResultsLayoutReviewWindow(review);
            if (!await dialog.ShowDialog<bool>(this) || !IsVisible || !ReferenceEquals(DataContext, owner)) return;
            var restored = !lifetime.IsCancellationRequested && review.IncludeFilter && review.ApplicableFilter is { } saved
                ? await Task.Run(() => ResultsLayoutFilterProjection.Restore(saved, lifetime.Token), lifetime.Token) : null;
            if (IsVisible && ReferenceEquals(DataContext, owner) &&
                (lifetime.IsCancellationRequested || !owner.TryApplyResultsLayout(target, review, restored)))
                owner.StatusText = "The results view changed. Nothing was applied.";
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            if (IsCurrent()) owner.StatusText = save ? $"Could not save results layout. Choose a new file name. {error.Message}"
                : $"Could not open results layout. {error.Message}";
        }
        finally
        {
            target.Runspace.PropertyChanged -= OnRunspaceChanged;
            owner.PropertyChanged -= OnOwnerChanged;
            DataContextChanged -= Retire;
            Closed -= Retire;
            _resultsLayoutInProgress = false;
        }

        bool IsCurrent() => !lifetime.IsCancellationRequested && IsVisible && ReferenceEquals(DataContext, owner) &&
            owner.IsCurrentResultsLayoutTarget(target);
        void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainWindowViewModel.SelectedRunspace)) Retire(sender, e);
        }
        void OnRunspaceChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(RunspaceTabViewModel.IsBusy) or nameof(RunspaceTabViewModel.IsDebuggerStopped) or
                nameof(RunspaceTabViewModel.IsGroupedResultsUpdating) or nameof(RunspaceTabViewModel.GroupedResultsTreeSource) or
                nameof(RunspaceTabViewModel.ShowGroupedResults) or nameof(RunspaceTabViewModel.SelectedWorkspaceTab) or
                nameof(RunspaceTabViewModel.HasGroupedResultFilter))
                Retire(sender, e);
        }
        void Retire(object? sender, EventArgs e)
        {
            lifetime.Cancel();
            if (dialog?.IsVisible == true) dialog.Close(false);
        }
    }
}
