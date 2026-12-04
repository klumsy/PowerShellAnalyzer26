using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private void OnFocusScopeTrailClick(object? sender, RoutedEventArgs e)
    {
        if (!DocumentArea.FocusActiveStickyScopeTrail() && DataContext is MainWindowViewModel owner)
            owner.StatusText = "No offscreen enclosing scopes in the active editor pane.";
    }
}
