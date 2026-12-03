using Avalonia.Threading;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed record ReviewableRun(Guid Id, ExecutionKind Kind);

internal sealed record ReviewedRunspace(RunspaceTabViewModel Runspace, ReviewableRun Execution, string Name, string State)
{
    public string Activity => Execution.Kind switch
    {
        ExecutionKind.SingleLine => "Command or line",
        ExecutionKind.Selection => "Selection",
        ExecutionKind.Paragraph => "Paragraph",
        ExecutionKind.Region => "Numbered region",
        _ => "Script"
    };
}

public sealed partial class RunspaceTabViewModel
{
    internal ReviewableRun? ReviewableExecution { get; set; }
}

public sealed partial class MainWindowViewModel
{
    private bool _stoppingReviewedRunspaces;

    public bool CanReviewStopAllRunspaces => !_isDisposing && !_stoppingReviewedRunspaces && Runspaces.Any(CanStopFromReview);

    internal IReadOnlyList<ReviewedRunspace> CaptureStopAllReview() => !CanReviewStopAllRunspaces ? [] : Runspaces
        .Where(CanStopFromReview).Select(runspace => new ReviewedRunspace(runspace, runspace.ReviewableExecution!, runspace.Name,
            runspace.PendingHostPrompt is null ? "Running" : "Waiting for input")).ToArray();

    internal async Task StopReviewedRunspacesAsync(IReadOnlyList<ReviewedRunspace> review)
    {
        if (_isDisposing || _stoppingReviewedRunspaces || review.Count == 0) return;
        _stoppingReviewedRunspaces = true;
        OnPropertyChanged(nameof(CanReviewStopAllRunspaces));
        StatusText = "Requesting stop for reviewed runs...";
        try
        {
            var outcomes = await Task.WhenAll(review.Select(RequestStopAsync)).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_isDisposing) return;
                var requested = outcomes.Count(outcome => outcome == StopOutcome.Requested);
                var skipped = outcomes.Count(outcome => outcome == StopOutcome.Skipped);
                var failed = outcomes.Count(outcome => outcome == StopOutcome.Failed);
                StatusText = requested == 0 ? "No stop requests accepted." : $"Stop requested for {requested} reviewed {(requested == 1 ? "run" : "runs")}.";
                if (skipped > 0) StatusText += $" {skipped} no longer eligible.";
                if (failed > 0) StatusText += $" {failed} could not be stopped.";
            });
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _stoppingReviewedRunspaces = false;
                if (!_isDisposing) OnPropertyChanged(nameof(CanReviewStopAllRunspaces));
            });
        }

        async Task<StopOutcome> RequestStopAsync(ReviewedRunspace item)
        {
            var runspace = item.Runspace;
            if (!Runspaces.Contains(runspace) || !CanStopFromReview(runspace) || !ReferenceEquals(runspace.ReviewableExecution, item.Execution))
                return StopOutcome.Skipped;
            try
            {
                return await runspace.Session.TryStopExecutionAsync(item.Execution.Id).ConfigureAwait(false)
                    ? StopOutcome.Requested : StopOutcome.Skipped;
            }
            catch (ObjectDisposedException) { return StopOutcome.Skipped; }
            catch (Exception error) when (error is InvalidOperationException or OperationCanceledException)
            {
                return StopOutcome.Failed;
            }
        }
    }

    private static bool CanStopFromReview(RunspaceTabViewModel runspace) => runspace is
        { IsBusy: true, IsRetired: false, IsDebuggerStopped: false, IsStartingProfile: false, ReviewableExecution: not null };

    private enum StopOutcome { Requested, Skipped, Failed }
}
