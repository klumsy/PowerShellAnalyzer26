using Avalonia.Controls;
using Avalonia.Interactivity;

namespace PowerShellAnalyzer.App.Views;

public partial class WatchWorkspaceWindow : Window
{
    public WatchWorkspaceWindow()
    {
        InitializeComponent();
        Opened += (_, _) => WatchWorkspaceCancel.Focus();
    }

    internal WatchWorkspaceWindow(bool remember) : this()
    {
        WatchWorkspaceHeading.Text = remember ? "Remember watch expressions?" : "Remove saved watch expressions?";
        WatchWorkspaceDetails.Text = remember
            ? "Restore expressions, enabled states and pins for workbench runspace slots and saved scripts in the private debugger."
            : "Turn off watch persistence and remove the saved definitions from this local profile. Open watch lists and values stay as they are.";
        WatchWorkspaceNotice.Text = remember
            ? "Expressions are stored locally as plain text. Do not include secrets in them. Captured values are never saved, and restoring a watch does not evaluate it."
            : "This does not delete portable Watch Sets you exported separately.";
        WatchWorkspaceApply.Content = remember ? "Remember Locally" : "Remove Saved Watches";
    }

    private void OnApplyClick(object? sender, RoutedEventArgs e) => Close(true);
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
