using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private RunspaceProfileWindow? _runspaceProfileWindow;

    private async void OnRunspaceStartupProfileClick(object? sender, RoutedEventArgs e)
    {
        if (_runspaceProfileWindow is not null || !IsVisible || DataContext is not MainWindowViewModel model) return;
        var dialog = new RunspaceProfileWindow(model);
        _runspaceProfileWindow = dialog;
        try
        {
            if (await dialog.ShowDialog<bool>(this) && IsVisible && ReferenceEquals(DataContext, model))
                model.StatusText = "Saved runspace startup profile. Existing sessions were not changed.";
        }
        finally { _runspaceProfileWindow = null; }
    }
}
