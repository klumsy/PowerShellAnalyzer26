using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private readonly HashSet<ConsoleTranscriptBlockViewModel> _subscribedTranscriptBlocks = [];
    private bool _consoleFollowQueued;
    private object? _restoringConsoleScrollback;

    internal void ToggleConsoleScrolling()
    {
        if (_trackedRunspace is not { } owner) return;
        if (owner.IsConsoleScrollPaused)
        {
            _restoringConsoleScrollback = null;
            CloseConsoleFind(restoreFocus: false);
            owner.IsConsoleScrollPaused = false;
            owner.SelectLatestTranscriptBlock();
            ScheduleConsoleFollow();
        }
        else
        {
            owner.ConsoleScrollbackOffset = owner.SelectedWorkspaceTab == RunspaceWorkspaceTab.Console &&
                TranscriptHistoryList.IsEffectivelyVisible ? FindTranscriptScrollViewer()?.Offset ?? default : default;
            owner.IsConsoleScrollPaused = true;
        }
    }

    private void OnResumeConsoleScrollingClick(object? sender, RoutedEventArgs e)
    {
        if (_trackedRunspace is { IsConsoleScrollPaused: true })
        {
            ToggleConsoleScrolling();
            TranscriptHistoryList.Focus();
        }
    }

    private void RestoreConsoleViewport()
    {
        if (_trackedRunspace is not { SelectedWorkspaceTab: RunspaceWorkspaceTab.Console } owner) return;
        if (!owner.IsConsoleScrollPaused)
        {
            ScheduleConsoleFollow();
            return;
        }

        var restore = _restoringConsoleScrollback = new object();
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(restore, _restoringConsoleScrollback)) return;
            if (ReferenceEquals(owner, _trackedRunspace) && owner.IsConsoleScrollPaused &&
                ReferenceEquals(TranscriptHistoryList.ItemsSource, owner.TranscriptBlocks) &&
                TranscriptHistoryList.IsEffectivelyVisible && FindTranscriptScrollViewer() is { } scroll)
                scroll.Offset = owner.ConsoleScrollbackOffset;
            _restoringConsoleScrollback = null;
        }, DispatcherPriority.Background);
    }
}
