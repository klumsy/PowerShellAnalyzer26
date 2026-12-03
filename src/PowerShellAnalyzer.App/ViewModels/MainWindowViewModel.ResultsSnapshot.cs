using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly IResultsSnapshotStore _resultsSnapshotStore;

    public IAsyncRelayCommand SaveResultsSnapshotCommand { get; }

    public bool CanSearchStoredResults => SelectedRunspace is { } runspace && CanCaptureResultsSnapshot(runspace);

    private bool CanCaptureResultsSnapshot(RunspaceTabViewModel runspace) => !_isDisposing &&
        ReferenceEquals(SelectedRunspace, runspace) &&
        runspace is { IsBusy: false, IsDebuggerStopped: false, IsRetired: false, ResultRows.Count: > 0 };

    private bool CanSaveResultsSnapshot() => ResultsExportInteraction is not null && CanSearchStoredResults;

    internal Task<ResultSnapshot> ReadResultsSnapshotAsync(string path, CancellationToken token) =>
        _resultsSnapshotStore.ReadAsync(path, token);

    private async Task SaveResultsSnapshotAsync(CancellationToken token)
    {
        if (!CanSaveResultsSnapshot() || SelectedRunspace is not { } runspace || ResultsExportInteraction is not { } interaction)
            return;

        await WithCapturedResultsAsync(runspace, async (snapshot, isCurrent, requestToken) =>
        {
            var path = await interaction.PickResultsSnapshotSavePathAsync($"results-{DateTime.Now:yyyyMMdd-HHmmss}.psa-results.json");
            if (path is null || !IsCurrent()) return;

            await _resultsSnapshotStore.WriteNewAsync(path, snapshot, requestToken);
            if (IsCurrent())
            {
                var partial = snapshot.HasOmissions ? " Some data could not be captured." : "";
                StatusText = $"Saved {snapshot.Roots.Count:N0} of {snapshot.OutputCount:N0} outputs to {Path.GetFileName(path)}.{partial}";
            }

            bool IsCurrent() => ReferenceEquals(ResultsExportInteraction, interaction) && isCurrent();
        }, token, error =>
        {
            if (ReferenceEquals(ResultsExportInteraction, interaction)) StatusText = $"Could not save results snapshot. {error.Message}";
        });
    }

    internal async Task<ResultSnapshot?> CaptureStoredResultsAsync(RunspaceTabViewModel runspace, CancellationToken token)
    {
        ResultSnapshot? result = null;
        await WithCapturedResultsAsync(runspace, (snapshot, _, _) =>
        {
            result = snapshot;
            return Task.CompletedTask;
        }, token);
        return result;
    }

    private async Task WithCapturedResultsAsync(RunspaceTabViewModel runspace,
        Func<ResultSnapshot, Func<bool>, CancellationToken, Task> useSnapshot, CancellationToken token, Action<Exception>? onError = null)
    {
        if (!CanCaptureResultsSnapshot(runspace)) return;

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
            var snapshot = await runspace.Session.CaptureResultSnapshotAsync(outputs, total, request.Token);
            if (IsCurrent())
            {
                if (snapshot is null) StatusText = "The runspace changed before stored results could be captured. Try again when idle.";
                else await useSnapshot(snapshot, IsCurrent, request.Token);
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (onError is not null && (IsWorkspaceFileError(error) || error is InvalidDataException or JsonException))
        {
            if (IsCurrent()) onError(error);
        }
        finally
        {
            PropertyChanged -= OnOwnerChanged;
            runspace.PropertyChanged -= OnRunspaceChanged;
            runspace.ResultRows.CollectionChanged -= OnResultsChanged;
        }

        bool IsCurrent() => !request.IsCancellationRequested && CanCaptureResultsSnapshot(runspace) &&
            ReferenceEquals(runspace.ResultHistory, history) && runspace.LatestExecutionRequestId == execution;

        void OnOwnerChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(SelectedRunspace) && !ReferenceEquals(SelectedRunspace, runspace))
                request.Cancel();
        }
        void OnRunspaceChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (!CanCaptureResultsSnapshot(runspace) || !ReferenceEquals(runspace.ResultHistory, history) || runspace.LatestExecutionRequestId != execution)
                request.Cancel();
        }
        void OnResultsChanged(object? sender, NotifyCollectionChangedEventArgs args) => request.Cancel();
    }
}
