using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentAreaView
{
    private async void OnDocumentDiskActionClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: DocumentTabViewModel tab } &&
            this.FindAncestorOfType<MainWindow>() is { } window)
            await window.ReviewOpenDocumentDiskStateAsync(tab);
    }

    private async void OnDocumentDiskRecheckClick(object? sender, RoutedEventArgs e)
    {
        if (this.FindAncestorOfType<MainWindow>() is { DataContext: MainWindowViewModel owner })
            await owner.CheckOpenDocumentDiskStatesAsync();
    }
}
