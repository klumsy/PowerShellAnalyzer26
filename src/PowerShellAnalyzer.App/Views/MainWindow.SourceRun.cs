using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    public static KeyGesture RunSelectionGesture { get; } = new(Key.Enter,
        OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);

    private static KeyModifiers StructuralSelectionModifiers => KeyModifiers.Shift |
        (OperatingSystem.IsMacOS() ? KeyModifiers.Control | KeyModifiers.Meta : KeyModifiers.Alt);

    public static KeyGesture ExpandSelectionGesture { get; } = new(Key.Right, StructuralSelectionModifiers);
    public static KeyGesture ShrinkSelectionGesture { get; } = new(Key.Left, StructuralSelectionModifiers);

    private void OnRunMenuOpened(object? sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, e.Source))
        {
            RunSelectionMenuItem.IsEnabled = DataContext is MainWindowViewModel owner && DocumentArea.CanRunActiveSelection(owner);
            CommandBuilderMenuItem.IsEnabled = DataContext is MainWindowViewModel model && CanBuildCommand(model.SelectedRunspace);
            QuickCommandHistoryMenuItem.IsEnabled = RunspaceWorkspace.CanSearchQuickCommandHistory;
            var canUseLocation = DataContext is MainWindowViewModel { CanUseWorkspaceRunspaceLocation: true };
            UseWorkspaceFolderMenuItem.IsEnabled = canUseLocation;
            RevealRunspaceLocationMenuItem.IsEnabled = canUseLocation;
        }
    }

    private async void OnRunSelectionClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel owner) await DocumentArea.RunActiveSelectionAsync(owner);
    }

    private async void OnUseWorkspaceFolderInRunspaceClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel owner && owner.CaptureExplorerRunspaceLocation() is { } useLocation)
            await useLocation();
    }

    private async void OnRevealRunspaceLocationClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel owner) await owner.RevealRunspaceLocationInExplorerAsync();
    }
}
