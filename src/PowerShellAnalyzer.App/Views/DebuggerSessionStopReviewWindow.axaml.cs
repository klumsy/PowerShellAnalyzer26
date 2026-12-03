using Avalonia.Controls;
using Avalonia.Interactivity;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerSessionStopReviewWindow : Window
{
    public DebuggerSessionStopReviewWindow()
    {
        InitializeComponent();
        Opened += (_, _) => StopReviewCancel.Focus();
    }

    internal DebuggerSessionStopReviewWindow(string owner, string kind, string location) : this()
    {
        StopReviewSession.Text = owner;
        ToolTip.SetTip(StopReviewSession, owner);
        StopReviewKind.Text = kind;
        StopReviewLocation.Text = location;
        ToolTip.SetTip(StopReviewLocation, location);
    }

    internal void SetStopAvailable(bool available)
    {
        StopReviewConfirm.IsEnabled = available;
        StopReviewStatus.Text = available ? "Ends only this paused execution. Other runspaces and drafts stay open."
            : "This stop is no longer available. Nothing was stopped.";
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
    private void OnStopClick(object? sender, RoutedEventArgs e)
    {
        if (StopReviewConfirm.IsEnabled) Close(true);
    }
}
