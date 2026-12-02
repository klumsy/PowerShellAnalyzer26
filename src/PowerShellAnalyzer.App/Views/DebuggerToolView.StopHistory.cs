using Avalonia.Controls;
using Avalonia.Interactivity;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerToolView
{
    private async void OnDebuggerStopHistoryClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow window)
            await window.ShowDebuggerStopHistoryAsync();
    }
}
