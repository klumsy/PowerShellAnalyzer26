using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private void OnToggleConsoleScrollingClick(object? sender, RoutedEventArgs e) =>
        RunspaceWorkspace.ToggleConsoleScrolling();

    private async void OnSaveConsoleTranscriptClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel workspace || workspace.SelectedRunspace is not { } owner) return;
        if (ConsoleTranscriptSnapshot.Capture(owner) is not { } transcript)
        {
            workspace.StatusText = "There is no Console transcript to save.";
            return;
        }

        var name = owner.Name;
        var path = await PickWorkspacePathAsync(workspace, () => _workspacePicker.PickConsoleTranscriptPathAsync(this));
        if (path is null) return;

        string status;
        try
        {
            await transcript.WriteNewAsync(path);
            status = $"Saved Console transcript for {name}: {Path.GetFileName(path)}";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            status = $"Could not save Console transcript. Choose a new, writable file. {error.Message}";
        }

        if (IsVisible && ReferenceEquals(DataContext, workspace)) workspace.StatusText = status;
    }
}
