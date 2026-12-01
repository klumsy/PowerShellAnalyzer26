namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private ActiveWatchEvaluation? _pausedWatchEvaluation;

    internal ActiveWatchEvaluation? PausedWatchEvaluation
    {
        get => _pausedWatchEvaluation;
        set
        {
            if (SetProperty(ref _pausedWatchEvaluation, value))
            {
                OnPropertyChanged(nameof(IsPausedWatchActive));
                NotifyWatchInterruptionChanged();
            }
        }
    }

    public bool IsPausedWatchActive => PausedWatchEvaluation is not null;

    public bool CanInterruptPausedWatch => PausedWatchEvaluation is { InterruptPending: false, InterruptAccepted: false };

    internal void NotifyWatchInterruptionChanged() => OnPropertyChanged(nameof(CanInterruptPausedWatch));

    internal sealed class ActiveWatchEvaluation(long stopId, QuickWatchViewModel? origin)
    {
        internal long StopId { get; } = stopId;
        internal QuickWatchViewModel? Origin { get; } = origin;
        internal Guid Id { get; } = Guid.NewGuid();
        internal bool InterruptPending { get; set; }
        internal bool InterruptAccepted { get; set; }
        internal bool InterruptRejected { get; set; }
    }
}
