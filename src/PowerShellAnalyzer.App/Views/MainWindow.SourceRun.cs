using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    public static KeyGesture RunSelectionGesture { get; } = new(Key.Enter,
        OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);

    private void OnRunMenuOpened(object? sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, e.Source))
            RunSelectionMenuItem.IsEnabled = DataContext is MainWindowViewModel owner && DocumentArea.CanRunActiveSelection(owner);
    }

    private async void OnRunSelectionClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel owner) await DocumentArea.RunActiveSelectionAsync(owner);
    }
}
