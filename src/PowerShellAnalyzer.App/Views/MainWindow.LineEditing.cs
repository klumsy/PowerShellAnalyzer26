using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.Editor;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    public static KeyGesture DeleteEditorLinesGesture { get; } = new(Key.Delete, KeyModifiers.Shift |
        (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control));

    private void OnEditorLineActionClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: EditorLineAction action })
            DocumentArea.GetActiveEditorView()?.EditLines(action);
    }
}
