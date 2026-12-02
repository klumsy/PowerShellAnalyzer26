using System.ComponentModel;
using System.Text.Json;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private bool _resultsLayoutInProgress;

    private async void OnSaveResultsLayoutClick(object? sender, RoutedEventArgs e) => await UseResultsLayoutAsync(save: true);
    private async void OnApplyResultsLayoutClick(object? sender, RoutedEventArgs e) => await UseResultsLayoutAsync(save: false);

    internal async Task UseResultsLayoutAsync(bool save)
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
            var path = await PickWorkspacePathAsync(owner, () => _workspacePicker.PickResultsLayoutPathAsync(this, save));
            if (path is null || !IsCurrent()) return;
            if (save)
            {
                await owner.SaveResultsLayoutAsync(path, target.Before, lifetime.Token);
                if (IsCurrent()) owner.StatusText = $"Saved results layout: {Path.GetFileName(path)}";
                return;
            }

            var layout = await owner.ReadResultsLayoutAsync(path, lifetime.Token);
            if (!IsCurrent()) return;
            var review = new ResultsLayoutReview(layout, target.Before, Path.GetFileName(path), target.Runspace.Name);
            dialog = new ResultsLayoutReviewWindow(review);
            if (await dialog.ShowDialog<bool>(this) && IsVisible && ReferenceEquals(DataContext, owner) &&
                (lifetime.IsCancellationRequested || !owner.TryApplyResultsLayout(target, review)))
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
                nameof(RunspaceTabViewModel.ShowGroupedResults) or nameof(RunspaceTabViewModel.SelectedWorkspaceTab))
                Retire(sender, e);
        }
        void Retire(object? sender, EventArgs e)
        {
            lifetime.Cancel();
            if (dialog?.IsVisible == true) dialog.Close(false);
        }
    }
}
