using Avalonia.Controls;
using Avalonia.Interactivity;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private void OnEditorOutlineMenuClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: EditorOutlineAction action })
        {
            DocumentArea.ApplyOutlineAction(action);
        }
    }
}
