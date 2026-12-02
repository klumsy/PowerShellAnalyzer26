using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private RunspaceActionWindow? _runspaceActionWindow;

    private async void OnRenameRunspaceMenuClick(object? sender, RoutedEventArgs e) => await ForSelectedRunspaceAsync(RunspaceAction.Rename);
    private async void OnCloseRunspaceMenuClick(object? sender, RoutedEventArgs e) => await ForSelectedRunspaceAsync(RunspaceAction.Close);
    private async void OnResetRunspaceMenuClick(object? sender, RoutedEventArgs e) => await ForSelectedRunspaceAsync(RunspaceAction.Reset);

    private Task ForSelectedRunspaceAsync(RunspaceAction action) => DataContext is MainWindowViewModel { SelectedRunspace: { } runspace }
        ? ShowRunspaceActionAsync(runspace, action) : Task.CompletedTask;

    internal async Task ShowRunspaceActionAsync(RunspaceTabViewModel runspace, RunspaceAction action)
    {
        if (_runspaceActionWindow is not null || DataContext is not MainWindowViewModel model ||
            (action == RunspaceAction.Rename ? !model.CanRenameRunspace(runspace) : !model.CanRemoveRunspace(runspace, action == RunspaceAction.Reset))) return;

        var reviewedExecution = runspace.LatestExecutionRequestId;
        var reviewedDraft = runspace.CommandTextRevision;
        var dialog = new RunspaceActionWindow(action, runspace.Name,
            action == RunspaceAction.Rename ? name => model.GetRunspaceNameError(runspace, name) : null);
        _runspaceActionWindow = dialog;
        try
        {
            var answer = await dialog.ShowDialog<string?>(this);
            if (answer is null || !IsVisible || !ReferenceEquals(DataContext, model)) return;

            var succeeded = action == RunspaceAction.Rename ? model.TryRenameRunspace(runspace, answer) :
                await model.RemoveRunspaceAsync(runspace, action == RunspaceAction.Reset, reviewedExecution, reviewedDraft);
            if (!succeeded) model.StatusText = "The runspace changed. Review the current tab before trying again.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            model.StatusText = $"Could not {action.ToString().ToLowerInvariant()} {runspace.Name}: {error.Message}";
        }
        finally { _runspaceActionWindow = null; }
    }
}
