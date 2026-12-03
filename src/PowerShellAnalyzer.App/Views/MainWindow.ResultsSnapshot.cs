using System.Text.Json;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private CancellationTokenSource? _resultsSnapshotOpen;

    Task<string?> IResultsExportInteraction.PickChartImageSavePathAsync(string suggestedName) =>
        DataContext is MainWindowViewModel owner && IsVisible
            ? PickWorkspacePathAsync(owner, () => _workspacePicker.PickChartImageSavePathAsync(this, suggestedName))
            : Task.FromResult<string?>(null);

    Task<string?> IResultsExportInteraction.PickResultsSnapshotSavePathAsync(string suggestedName) =>
        DataContext is MainWindowViewModel owner && IsVisible
            ? PickWorkspacePathAsync(owner, () => _workspacePicker.PickResultsSnapshotPathAsync(this, suggestedName))
            : Task.FromResult<string?>(null);

    private async void OnOpenResultsSnapshotClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel owner || !IsVisible || _resultsSnapshotOpen is not null)
            return;

        using var request = new CancellationTokenSource();
        _resultsSnapshotOpen = request;
        Closed += Retire;
        DataContextChanged += Retire;
        try
        {
            var path = await PickWorkspacePathAsync(owner, () => _workspacePicker.PickResultsSnapshotPathAsync(this, null));
            if (path is null || !IsCurrent())
                return;
            var snapshot = await owner.ReadResultsSnapshotAsync(path, request.Token);
            if (IsCurrent())
                new ResultsSnapshotWindow(path, snapshot, _workspacePicker, owner.ReadResultsSnapshotAsync).Show(this);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException
            or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            if (IsCurrent())
                owner.StatusText = $"Could not open results snapshot. {error.Message}";
        }
        finally
        {
            Closed -= Retire;
            DataContextChanged -= Retire;
            _resultsSnapshotOpen = null;
        }

        bool IsCurrent() => !request.IsCancellationRequested && IsVisible && ReferenceEquals(owner, DataContext);
        void Retire(object? sender, EventArgs args) => request.Cancel();
    }
}
