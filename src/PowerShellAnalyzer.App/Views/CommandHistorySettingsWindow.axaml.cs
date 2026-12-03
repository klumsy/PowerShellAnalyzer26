using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class CommandHistorySettingsWindow : Window
{
    public CommandHistorySettingsWindow()
    {
        InitializeComponent();
        Opened += (_, _) => CancelHistorySettings.Focus();
    }

    internal CommandHistorySettingsWindow(SavedCommandHistory current) : this()
    {
        SaveFutureCommands.IsChecked = current.Enabled;
        ClearSavedCommands.IsEnabled = current.Commands.Count > 0;
        ClearSavedCommands.Content = $"Clear saved commands ({current.Commands.Count})";
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
    private void OnApplyClick(object? sender, RoutedEventArgs e) =>
        Close(new Settings(SaveFutureCommands.IsChecked == true, ClearSavedCommands.IsChecked == true));

    internal sealed record Settings(bool Enabled, bool Clear);
}
