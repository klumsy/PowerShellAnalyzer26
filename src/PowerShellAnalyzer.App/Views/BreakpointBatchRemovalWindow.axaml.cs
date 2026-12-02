using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class BreakpointBatchRemovalWindow : Window
{
    public BreakpointBatchRemovalWindow()
    {
        InitializeComponent();
        Opened += (_, _) => CancelBatchRemovalButton.Focus();
    }

    internal BreakpointBatchRemovalWindow(string runspaceName, IReadOnlyList<BreakpointViewModel> rows) : this()
    {
        RemovalPrompt.Text = $"Remove these {rows.Count} breakpoints from {runspaceName}?";
        ReviewedBreakpoints.ItemsSource = rows.Select(row =>
            $"{row.Trigger} ({(string.IsNullOrEmpty(row.Path) ? row.ScopeLabel : row.Path)}, #{row.Id})").ToArray();
    }

    internal bool Confirmed { get; private set; }

    private void OnCancelClick(object? sender, RoutedEventArgs args) => Close();

    private void OnConfirmClick(object? sender, RoutedEventArgs args)
    {
        Confirmed = true;
        Close();
    }
}
