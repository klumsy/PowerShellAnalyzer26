using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class OpenDocumentsWindow : Window
{
    public OpenDocumentsWindow()
    {
        InitializeComponent();
        Opened += (_, _) => OpenDocumentsQuery.Focus();
        AddHandler(KeyDownEvent, OnPickerKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnPickerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }
        if (!OpenDocumentsQuery.IsKeyboardFocusWithin && !OpenDocumentsResults.IsKeyboardFocusWithin) return;
        if (e.Key is Key.Up or Key.Down)
        {
            e.Handled = true;
            if (OpenDocumentsResults.ItemCount == 0) return;
            var index = Math.Clamp(OpenDocumentsResults.SelectedIndex + (e.Key == Key.Down ? 1 : -1),
                0, OpenDocumentsResults.ItemCount - 1);
            OpenDocumentsResults.SelectedIndex = index;
            OpenDocumentsResults.ScrollIntoView(index);
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            SwitchToSelected();
        }
    }

    private void OnResultDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control control && (control is ListBoxItem || control.FindAncestorOfType<ListBoxItem>() is not null))
            SwitchToSelected();
    }

    private void OnSwitchClick(object? sender, RoutedEventArgs e) => SwitchToSelected();
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private void SwitchToSelected()
    {
        if (DataContext is OpenDocumentsViewModel { CanOpen: true, Selected: { } row }) Close(row);
    }
}
