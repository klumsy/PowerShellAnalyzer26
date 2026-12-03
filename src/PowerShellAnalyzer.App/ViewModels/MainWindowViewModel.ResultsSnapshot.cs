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
    public bool CanCompareCurrentResults => SelectedRunspace is { } runspace && CanCaptureResultsSnapshot(runspace, allowEmpty: true);

    private bool CanCaptureResultsSnapshot(RunspaceTabViewModel runspace, bool allowEmpty = false) => !_isDisposing &&
        ReferenceEquals(SelectedRunspace, runspace) &&
        runspace is { IsBusy: false, IsDebuggerStopped: false, IsRetired: false } &&
        (runspace.ResultRows.Count > 0 || allowEmpty && runspace.HasFinishedResults);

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
                var partial = (snapshot.OutputIncomplete ? " The pipeline stopped or reported errors." : "") +
                    (snapshot.HasOmissions ? " Some data could not be captured." : "");
                StatusText = $"Saved {snapshot.Roots.Count:N0} of {snapshot.OutputCount:N0} outputs to {Path.GetFileName(path)}.{partial}";
            }

            bool IsCurrent() => ReferenceEquals(ResultsExportInteraction, interaction) && isCurrent();
        }, token, error =>
        {
            if (ReferenceEquals(ResultsExportInteraction, interaction)) StatusText = $"Could not save results snapshot. {error.Message}";
        });
    }

    internal async Task<ResultSnapshot?> CaptureStoredResultsAsync(RunspaceTabViewModel runspace, CancellationToken token,
        bool allowEmpty = false)
    {
        ResultSnapshot? result = null;
        await WithCapturedResultsAsync(runspace, (snapshot, _, _) =>
        {
            result = snapshot;
            return Task.CompletedTask;
        }, token, allowEmpty: allowEmpty);
        return result;
    }

    internal async Task<LiveResultsComparisonCapture?> CaptureLiveResultsForComparisonAsync(CancellationToken token)
    {
        if (SelectedRunspace is not { } runspace || !CanCaptureResultsSnapshot(runspace, allowEmpty: true)) return null;
        var name = runspace.Name;
        var snapshot = await CaptureStoredResultsAsync(runspace, token, allowEmpty: true);
        return snapshot is null ? null : new(name, snapshot);
    }

    private async Task WithCapturedResultsAsync(RunspaceTabViewModel runspace,
        Func<ResultSnapshot, Func<bool>, CancellationToken, Task> useSnapshot, CancellationToken token,
        Action<Exception>? onError = null, bool allowEmpty = false)
    {
        if (!CanCaptureResultsSnapshot(runspace, allowEmpty)) return;

        var history = runspace.ResultHistory;
        var execution = runspace.LatestExecutionRequestId;
        var total = runspace.ResultRows.Count;
        var outputIncomplete = runspace.ResultsOutputIncomplete;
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
                else await useSnapshot(snapshot with { OutputIncomplete = outputIncomplete }, IsCurrent, request.Token);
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

        bool IsCurrent() => !request.IsCancellationRequested && CanCaptureResultsSnapshot(runspace, allowEmpty) &&
            ReferenceEquals(runspace.ResultHistory, history) && runspace.LatestExecutionRequestId == execution;

        void OnOwnerChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(SelectedRunspace) && !ReferenceEquals(SelectedRunspace, runspace))
                request.Cancel();
        }
        void OnRunspaceChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (!CanCaptureResultsSnapshot(runspace, allowEmpty) || !ReferenceEquals(runspace.ResultHistory, history) || runspace.LatestExecutionRequestId != execution)
                request.Cancel();
        }
        void OnResultsChanged(object? sender, NotifyCollectionChangedEventArgs args) => request.Cancel();
    }
}

internal sealed record LiveResultsComparisonCapture(string RunspaceName, ResultSnapshot Snapshot);
