using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class CommandHistoryWindow : Window
{
    public CommandHistoryWindow()
    {
        InitializeComponent();
        Opened += (_, _) => HistoryQuery.Focus();
        AddHandler(KeyDownEvent, OnHistoryKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnHistoryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || HistorySource.IsDropDownOpen) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }
        if (!HistoryQuery.IsKeyboardFocusWithin && !HistoryResults.IsKeyboardFocusWithin) return;
        if (e.Key is Key.Up or Key.Down)
        {
            e.Handled = true;
            if (HistoryResults.ItemCount == 0) return;
            var move = e.Key == Key.Up ? -1 : 1;
            var index = Math.Clamp(HistoryResults.SelectedIndex + move, 0, HistoryResults.ItemCount - 1);
            HistoryResults.SelectedIndex = index;
            HistoryResults.ScrollIntoView(index);
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Recall();
        }
    }

    private void OnHistoryDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control control && (control is ListBoxItem || control.FindAncestorOfType<ListBoxItem>() is not null))
            Recall();
    }

    private void OnRecallClick(object? sender, RoutedEventArgs e) => Recall();
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private void Recall()
    {
        if (HistoryResults.SelectedItem is CommandHistoryEntry entry) Close(entry);
    }
}
