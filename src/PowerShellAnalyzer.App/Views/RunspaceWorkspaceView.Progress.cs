using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private RunspaceTabViewModel? _progressPopupOwner;
    private DispatcherTimer? _progressRefreshTimer;
    private IReadOnlyList<ProgressActivityRow>? _drawnProgressRows;

    private void OnProgressOpening(object? sender, EventArgs e)
    {
        _progressPopupOwner = _trackedRunspace;
        RefreshProgressActivities();
    }

    private void OnProgressOpened(object? sender, EventArgs e)
    {
        var owner = _progressPopupOwner;
        Dispatcher.UIThread.Post(() =>
        {
            if (owner is not null && ReferenceEquals(owner, _progressPopupOwner) &&
                RunspaceProgressButton.Flyout is Flyout { IsOpen: true }) RunspaceProgressScroll.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    private void OnProgressClosed(object? sender, EventArgs e)
    {
        _progressPopupOwner = null;
        _progressRefreshTimer?.Stop();
        _drawnProgressRows = null;
        RunspaceProgressList.ItemsSource = null;
        RunspaceProgressScroll.Offset = default;
    }

    private void OnProgressFlyoutKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is not { Key: Key.Escape, KeyModifiers: KeyModifiers.None }) return;
        e.Handled = true;
        RunspaceProgressButton.Flyout?.Hide();
        if (RunspaceProgressButton.IsEffectivelyVisible) RunspaceProgressButton.Focus(NavigationMethod.Tab);
    }

    private void OnProgressActivitiesChanged(object? sender, EventArgs e)
    {
        if (sender is not RunspaceTabViewModel owner || !ReferenceEquals(_progressPopupOwner, owner)) return;
        if (!owner.HasProgress)
        {
            RunspaceProgressButton.Flyout?.Hide();
            return;
        }
        if (_progressRefreshTimer is { IsEnabled: true }) return;
        _progressRefreshTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Background, (_, _) =>
        {
            _progressRefreshTimer!.Stop();
            if (RunspaceProgressButton.Flyout is Flyout { IsOpen: true }) RefreshProgressActivities();
        });
        _progressRefreshTimer.Start();
    }

    private void RefreshProgressActivities()
    {
        if (_progressPopupOwner is not { HasProgress: true } owner || !ReferenceEquals(owner, _trackedRunspace)) return;
        var capture = owner.CaptureProgressActivities();
        if (_drawnProgressRows is null || !_drawnProgressRows.SequenceEqual(capture.Rows))
        {
            _drawnProgressRows = capture.Rows;
            RunspaceProgressList.ItemsSource = capture.Rows.Select(row => new RunspaceProgressRow(row)).ToArray();
        }
        RunspaceProgressSummary.Text = capture.TrackedCount == 1 ? "1 activity" : $"{capture.TrackedCount} activities";
        RunspaceProgressNotice.Text = capture.HasEvictedActivities
            ? $"Tracking is limited to {ProgressActivityTracker.MaximumTracked} activities. Showing {capture.Rows.Count}."
            : $"Showing {capture.Rows.Count} of {capture.TrackedCount} activities.";
        RunspaceProgressNotice.IsVisible = capture.HasEvictedActivities || capture.Rows.Count < capture.TrackedCount;
    }
}

public sealed class RunspaceProgressRow(ProgressActivityRow row)
{
    public string Activity => row.Update.Activity;
    public string Status => row.Update.StatusDescription;
    public string? Operation => row.Update.CurrentOperation;
    public bool HasOperation => !string.IsNullOrWhiteSpace(Operation);
    public Thickness Indent => new(Math.Min(row.Depth, 6) * 12, 0, 0, 2);
    public bool IsIndeterminate => row.Update.PercentComplete < 0;
    public double Percent => Math.Clamp(row.Update.PercentComplete, 0, 100);
    public string Measurement => (IsIndeterminate ? "Working" : $"{Percent:0}%") +
        (row.Update.SecondsRemaining < 0 ? "" : $"  /  {FormatRemaining(row.Update.SecondsRemaining)} left");
    public string Identity => $"{Activity} (#{row.Update.ActivityId})" + (row.ParentActivity is { } parent
        ? $" under {parent}" : row.Update.ParentActivityId >= 0 ? $"; parent #{row.Update.ParentActivityId} unavailable" : "");

    private static string FormatRemaining(int seconds) => seconds switch
    {
        < 60 => $"{seconds}s",
        < 3600 => $"{seconds / 60}m {seconds % 60:D2}s",
        _ => $"{seconds / 3600}h {seconds / 60 % 60:D2}m"
    };
}
