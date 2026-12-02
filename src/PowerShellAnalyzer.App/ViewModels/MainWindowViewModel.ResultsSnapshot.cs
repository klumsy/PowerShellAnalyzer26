using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly IResultsSnapshotStore _resultsSnapshotStore;

    public IAsyncRelayCommand SaveResultsSnapshotCommand { get; }

    private bool CanSaveResultsSnapshot() => !_isDisposing && ResultsExportInteraction is not null &&
        SelectedRunspace is { IsBusy: false, IsDebuggerStopped: false, IsRetired: false, ResultRows.Count: > 0 };

    internal Task<ResultSnapshot> ReadResultsSnapshotAsync(string path, CancellationToken token) =>
        _resultsSnapshotStore.ReadAsync(path, token);

    private async Task SaveResultsSnapshotAsync(CancellationToken token)
    {
        if (!CanSaveResultsSnapshot() || SelectedRunspace is not { } runspace || ResultsExportInteraction is not { } interaction)
            return;

        var history = runspace.ResultHistory;
        var execution = runspace.LatestExecutionRequestId;
        var total = runspace.ResultRows.Count;
        var outputs = runspace.ResultRows.Take(ResultSnapshot.MaxRoots).ToArray();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(history.Token, token);
        PropertyChanged += OnOwnerChanged;
        runspace.PropertyChanged += OnRunspaceChanged;
        runspace.ResultRows.CollectionChanged += OnResultsChanged;
        try
        {
            var snapshot = await Task.Run(() => ResultSnapshotProjection.Capture(outputs, total, request.Token), request.Token);
            if (!IsCurrent())
                return;
            var path = await interaction.PickResultsSnapshotSavePathAsync($"results-{DateTime.Now:yyyyMMdd-HHmmss}.psa-results.json");
            if (path is null || !IsCurrent())
                return;

            await _resultsSnapshotStore.WriteNewAsync(path, snapshot, request.Token);
            if (IsCurrent())
            {
                var partial = snapshot.HasOmissions ? " Some data could not be captured." : "";
                StatusText = $"Saved {snapshot.Roots.Count:N0} of {total:N0} outputs to {Path.GetFileName(path)}.{partial}";
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (IsWorkspaceFileError(error) || error is InvalidDataException or JsonException)
        {
            if (IsCurrent())
                StatusText = $"Could not save results snapshot. {error.Message}";
        }
        finally
        {
            PropertyChanged -= OnOwnerChanged;
            runspace.PropertyChanged -= OnRunspaceChanged;
            runspace.ResultRows.CollectionChanged -= OnResultsChanged;
        }

        bool IsCurrent() => !request.IsCancellationRequested && CanSaveResultsSnapshot() &&
            ReferenceEquals(SelectedRunspace, runspace) && ReferenceEquals(ResultsExportInteraction, interaction) &&
            ReferenceEquals(runspace.ResultHistory, history) && runspace.LatestExecutionRequestId == execution;

        void OnOwnerChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(SelectedRunspace) && !ReferenceEquals(SelectedRunspace, runspace))
                request.Cancel();
        }
        void OnRunspaceChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(RunspaceTabViewModel.IsBusy) && runspace.IsBusy)
                request.Cancel();
        }
        void OnResultsChanged(object? sender, NotifyCollectionChangedEventArgs args) => request.Cancel();
    }
}
