using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class CommandPaletteWindow : Window
{
    public CommandPaletteWindow()
    {
        InitializeComponent();
        Opened += (_, _) => PaletteQuery.Focus();
        AddHandler(KeyDownEvent, OnPaletteKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnPaletteKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }

        if (!PaletteQuery.IsKeyboardFocusWithin && !PaletteResults.IsKeyboardFocusWithin) return;
        if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown)
        {
            e.Handled = true;
            if (PaletteResults.ItemCount == 0) return;
            var delta = e.Key switch { Key.Up => -1, Key.Down => 1, Key.PageUp => -8, _ => 8 };
            var index = Math.Clamp(PaletteResults.SelectedIndex + delta, 0, PaletteResults.ItemCount - 1);
            PaletteResults.SelectedIndex = index;
            PaletteResults.ScrollIntoView(index);
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Accept();
        }
    }

    private void OnMatchDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control source && (source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>()) is { } row &&
            ReferenceEquals(row.DataContext, PaletteResults.SelectedItem))
            Accept();
    }

    private void OnRunClick(object? sender, RoutedEventArgs e) => Accept();
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private void Accept()
    {
        if ((DataContext as CommandPaletteViewModel)?.ResolveSelected() is { } action)
            Close(action);
    }
}
