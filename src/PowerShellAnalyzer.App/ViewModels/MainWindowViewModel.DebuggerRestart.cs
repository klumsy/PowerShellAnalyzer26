using System.Collections.Specialized;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private PendingDebugRestart? _pendingDebugRestart;

    public bool HasRestartableDebugStop => !_isDisposing && SelectedRunspace is
        {
            IsBusy: true, IsDebuggerStopped: true,
            CurrentDebuggerStop: { StopId: > 0, IsAttachedRunspace: false }, RestartableDebugDelivery: { } delivery
        } runspace && runspace.ExecutionDeliveryId == delivery.Id && runspace.LatestExecutionRequestId == delivery.Id &&
        !delivery.Completion.Task.IsCompleted && IsRestartEntryCurrent(delivery.Entry);

    private bool CanRestartDebug() => _pendingDebugRestart is null && HasRestartableDebugStop && SelectedRunspace is
        { IsWatchResumePending: false, IsUpdatingReloadedBreakpoints: false, PendingDebuggerCommand: null };

    private async Task RestartDebugAsync()
    {
        if (!CanRestartDebug() || SelectedRunspace is not { CurrentDebuggerStop: { } stop, RestartableDebugDelivery: { } delivery } runspace)
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var request = new PendingDebugRestart(runspace, delivery, cancellation);
        _pendingDebugRestart = request;
        RestartDebugCommand.NotifyCanExecuteChanged();
        try
        {
            var entry = delivery.Entry;
            var savedText = await Task.Run(() => _workspaceFileService.ReadAllTextAsync(entry.Path, token), token)
                .WaitAsync(token).ConfigureAwait(false);
            if (!string.Equals(entry.Text, savedText, StringComparison.Ordinal))
            {
                await ReportCurrentFailureAsync("Cannot restart: the saved entry script changed on disk.").ConfigureAwait(false);
                return;
            }

            // Invalidate stopped work through the same path as Continue and Stop. Recheck on
            // the dispatcher immediately before giving the exact stop ID to the engine.
            var stopAccepted = await LeaveWatchDebuggerStopAsync(runspace, async () =>
            {
                Task<bool>? stopOperation = null;
                await _uiDispatcher.InvokeAsync(() =>
                {
                    if (IsCurrentStop())
                    {
                        stopOperation = runspace.Session.TryResumeDebuggerAsync(DebugResumeActionKind.Stop, stop.StopId, token);
                    }
                });
                return stopOperation is not null && await stopOperation.ConfigureAwait(false);
            }, stop).ConfigureAwait(false);
            if (!stopAccepted || !await delivery.Completion.Task.WaitAsync(token).ConfigureAwait(false))
            {
                return;
            }

            Task? launch = null;
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (!IsCurrent() || runspace.IsBusy || runspace.IsDebuggerStopped || runspace.IsUpdatingReloadedBreakpoints)
                {
                    return;
                }

                var escapedPath = entry.Path.Replace("'", "''", StringComparison.Ordinal);
                launch = RunAgainstRunspaceAsync(runspace, new ExecutionRequest($"& '{escapedPath}'", ExecutionKind.File,
                    $"Restart {entry.Document.DisplayTitle}", entry.Path, StartInDebugger: true, StepAtEntry: entry.StepAtEntry,
                    LineBreakpointTargets: GetDebugBreakpointTargets(runspace, entry.Document), ExpectedSavedFileText: entry.Text),
                    savedDebugEntry: entry, restarting: request);
            });
            if (launch is not null)
            {
                await launch.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            await ReportCurrentFailureAsync($"Cannot restart the saved entry script: {error.Message}").ConfigureAwait(false);
        }
        finally
        {
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (ReferenceEquals(_pendingDebugRestart, request))
                {
                    _pendingDebugRestart = null;
                    RestartDebugCommand.NotifyCanExecuteChanged();
                }
            });
        }

        bool IsCurrent() => !_isDisposing && !token.IsCancellationRequested && ReferenceEquals(_pendingDebugRestart, request) &&
            ReferenceEquals(SelectedRunspace, runspace) && runspace.ExecutionDeliveryId == delivery.Id &&
            runspace.LatestExecutionRequestId == delivery.Id && IsRestartEntryCurrent(delivery.Entry);

        bool IsCurrentStop() => IsCurrent() && ReferenceEquals(runspace.RestartableDebugDelivery, delivery) &&
            !delivery.Completion.Task.IsCompleted && runspace.IsDebuggerStopped && !runspace.IsUpdatingReloadedBreakpoints &&
            runspace.PendingDebuggerCommand is null &&
            runspace.CurrentDebuggerStop is { IsAttachedRunspace: false } current && current.StopId == stop.StopId;

        async Task ReportCurrentFailureAsync(string message) => await _uiDispatcher.InvokeAsync(() =>
        {
            if (IsCurrentStop())
            {
                StatusText = runspace.StatusText = message;
            }
        });
    }

    private bool IsRestartEntryCurrent(SavedDebugEntry entry) => Documents.Contains(entry.Document) &&
        !entry.Document.IsDirty && entry.Document.TextRevision == entry.TextRevision &&
        entry.Document.SourcePathRevision == entry.PathRevision && PathsEqual(entry.Document.SourcePath, entry.Path);

    private static LineBreakpointTarget[] GetDebugBreakpointTargets(RunspaceTabViewModel runspace, DocumentTabViewModel document) =>
        runspace.SourceBreakpointAnchors.Where(entry => ReferenceEquals(entry.Value.Document, document))
            .Select(entry => new LineBreakpointTarget(entry.Key, entry.Value.Anchor.Line)).ToArray();

    private void OnRestartEntryChanged(DocumentTabViewModel document)
    {
        if (_pendingDebugRestart is { } pending && ReferenceEquals(pending.Delivery.Entry.Document, document) &&
            !IsRestartEntryCurrent(pending.Delivery.Entry))
        {
            pending.Cancellation.Cancel();
        }
        if (ReferenceEquals(SelectedRunspace?.RestartableDebugDelivery?.Entry.Document, document))
        {
            NotifyRestartAvailability();
        }
    }

    private void OnRestartDocumentsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_pendingDebugRestart is { } pending && !Documents.Contains(pending.Delivery.Entry.Document))
        {
            pending.Cancellation.Cancel();
        }
        NotifyRestartAvailability();
    }

    private void NotifyRestartAvailability()
    {
        OnPropertyChanged(nameof(HasRestartableDebugStop));
        RestartDebugCommand.NotifyCanExecuteChanged();
    }

    private sealed record PendingDebugRestart(RunspaceTabViewModel Runspace, RestartableDebugDelivery Delivery,
        CancellationTokenSource Cancellation);
}

internal sealed record SavedDebugEntry(DocumentTabViewModel Document, string Path, string Text,
    long TextRevision, long PathRevision, bool StepAtEntry);

internal sealed record RestartableDebugDelivery(SavedDebugEntry Entry, long Id)
{
    internal TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}
