using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private QuickWatchViewModel? _quickWatch;

    public QuickWatchViewModel? QuickWatch
    {
        get => _quickWatch;
        private set => SetProperty(ref _quickWatch, value);
    }

    public bool CanOpenQuickWatch =>
        SelectedRunspace is { IsDebuggerStopped: true, IsWatchResumePending: false, IsPausedWatchActive: false,
            CurrentDebuggerStop.IsAttachedRunspace: false };

    internal QuickWatchViewModel? OpenQuickWatch(string? expression)
    {
        if (!CanOpenQuickWatch || SelectedRunspace is not { } runspace)
        {
            return null;
        }

        return QuickWatch ??= new QuickWatchViewModel(this, runspace, WatchContext.Capture(runspace), expression);
    }

    internal Task<DebuggerWatchResult?> EvaluateQuickWatchAsync(QuickWatchViewModel quickWatch, string expression, CancellationToken token) =>
        ReferenceEquals(QuickWatch, quickWatch) && ReferenceEquals(SelectedRunspace, quickWatch.Runspace)
            ? EvaluateExplicitPausedWatchAsync(quickWatch.Runspace, quickWatch.Context, expression, token, origin: quickWatch)
            : Task.FromResult<DebuggerWatchResult?>(null);

    internal Task InterruptQuickWatchAsync(QuickWatchViewModel quickWatch) =>
        quickWatch.Runspace.PausedWatchEvaluation is { } evaluation && ReferenceEquals(evaluation.Origin, quickWatch)
            ? InterruptPausedWatchAsync(quickWatch.Runspace, evaluation) : Task.CompletedTask;

    internal void DismissQuickWatch(QuickWatchViewModel quickWatch, DebuggerWatchEntryViewModel? pinnedEntry = null)
    {
        if (ReferenceEquals(QuickWatch, quickWatch))
        {
            quickWatch.Dismiss(pinnedEntry);
            QuickWatch = null;
        }
    }

    internal void PinQuickWatch(QuickWatchViewModel quickWatch, DebuggerWatchResult evaluated)
    {
        var runspace = quickWatch.Runspace;
        if (!ReferenceEquals(QuickWatch, quickWatch) || !ReferenceEquals(SelectedRunspace, runspace) ||
            !CanOpenQuickWatch || !quickWatch.Context.IsCurrent(runspace) || quickWatch.Result is not { } result)
        {
            return;
        }

        var entry = runspace.WatchEntries.FirstOrDefault(item => string.Equals(item.Expression, result.Expression, StringComparison.Ordinal));
        if (entry is null)
        {
            entry = result;
            runspace.WatchEntries.Add(entry);
        }
        else
        {
            // Preserve row identity and ordering, but supersede any older persistent evaluation.
            entry.WatchRequestVersion++;
            ApplyWatchResult(runspace, entry, evaluated, quickWatch.Context);
            if (!entry.IsEnabled)
            {
                DeferWatchEvaluation(runspace, entry, retainCapture: true);
            }
        }

        if (!entry.IsPinned)
        {
            MarkWatchPinned(runspace, entry);
            SyncPinnedWatchEntries(runspace);
        }

        SetWatchStatus(runspace, $"Pinned watch: {entry.Expression}");
        DismissQuickWatch(quickWatch, entry);
    }
}
