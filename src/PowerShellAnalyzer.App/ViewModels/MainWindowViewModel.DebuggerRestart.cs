using System.Collections.Specialized;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private PendingDebugRestart? _pendingDebugRestart;

    public bool HasRestartableDebugLaunch => !_isDisposing && SelectedRunspace is
        {
            IsBusy: true, RestartableDebugDelivery: { } delivery
        } runspace && runspace.ExecutionDeliveryId == delivery.Id && runspace.LatestExecutionRequestId == delivery.Id &&
        (runspace.IsDebuggerStopped ? runspace.CurrentDebuggerStop is { StopId: > 0, IsAttachedRunspace: false }
            : runspace.CurrentDebuggerStop is null) &&
        !delivery.Completion.Task.IsCompleted && IsRestartEntryCurrent(delivery.Entry);

    private bool CanRestartDebug() => _pendingDebugRestart is null && HasRestartableDebugLaunch && SelectedRunspace is
        { IsWatchResumePending: false, IsUpdatingReloadedBreakpoints: false, PendingDebuggerCommand: null };

    private async Task RestartDebugAsync()
    {
        if (!CanRestartDebug() || SelectedRunspace is not { RestartableDebugDelivery: { } delivery } runspace)
        {
            return;
        }

        var originalStop = runspace.CurrentDebuggerStop;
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

            var stopAccepted = await StopCurrentLaunchAsync().ConfigureAwait(false);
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

        bool IsCurrentLaunch() => IsCurrent() && ReferenceEquals(runspace.RestartableDebugDelivery, delivery) &&
            runspace.IsBusy && !delivery.Completion.Task.IsCompleted && !runspace.IsUpdatingReloadedBreakpoints &&
            runspace.PendingDebuggerCommand is null &&
            runspace.CurrentDebuggerStop is not { IsAttachedRunspace: true } &&
            (originalStop is null || runspace.IsDebuggerStopped && MatchesDebuggerStop(runspace.CurrentDebuggerStop, originalStop));

        async Task<bool> StopCurrentLaunchAsync()
        {
            Task<bool>? operation = null;
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (!IsCurrentLaunch() || runspace.IsWatchResumePending)
                {
                    return;
                }

                // A running launch may have hit a breakpoint during the file read.
                operation = runspace.CurrentDebuggerStop is { } displayedStop
                    ? LeaveWatchDebuggerStopAsync(runspace, () => StopAtDisplayedFrameAsync(displayedStop), displayedStop)
                    : runspace.Session.TryStopDebugLaunchAsync(delivery.LaunchId, token);
            });
            return operation is not null && await operation.ConfigureAwait(false);
        }

        async Task<bool> StopAtDisplayedFrameAsync(DebugStopInfo displayedStop)
        {
            Task<bool>? operation = null;
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (IsCurrentLaunch() && MatchesDebuggerStop(runspace.CurrentDebuggerStop, displayedStop))
                {
                    operation = originalStop is { } stop
                        ? runspace.Session.TryResumeDebuggerAsync(DebugResumeActionKind.Stop, stop.StopId, token)
                        : runspace.Session.TryStopDebugLaunchAsync(delivery.LaunchId, token);
                }
            });
            return operation is not null && await operation.ConfigureAwait(false);
        }

        async Task ReportCurrentFailureAsync(string message) => await _uiDispatcher.InvokeAsync(() =>
        {
            if (IsCurrentLaunch())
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
        OnPropertyChanged(nameof(HasRestartableDebugLaunch));
        RestartDebugCommand.NotifyCanExecuteChanged();
    }

    private sealed record PendingDebugRestart(RunspaceTabViewModel Runspace, RestartableDebugDelivery Delivery,
        CancellationTokenSource Cancellation);
}

internal sealed record SavedDebugEntry(DocumentTabViewModel Document, string Path, string Text,
    long TextRevision, long PathRevision, bool StepAtEntry);

internal sealed record RestartableDebugDelivery(SavedDebugEntry Entry, long Id)
{
    internal Guid LaunchId { get; } = Guid.NewGuid();
    internal TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}
