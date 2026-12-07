using Avalonia.Interactivity;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private void OnAboutMenuItemClick(object? sender, RoutedEventArgs e)
    {
        if (OwnedWindows.OfType<AboutWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return;
        }

        new AboutWindow().Show(this);
    }
}
