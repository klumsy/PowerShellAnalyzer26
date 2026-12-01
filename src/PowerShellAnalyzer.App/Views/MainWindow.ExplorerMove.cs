using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    internal async Task MoveExplorerItemAsync(FileExplorerItemViewModel item)
    {
        if (DataContext is MainWindowViewModel viewModel && viewModel.CaptureExplorerMove(item) is { } move &&
            await PickWorkspacePathAsync(viewModel, () => _workspacePicker.PickMoveFolderAsync(this, move.Root)) is { } path && move.IsCurrent())
        {
            var error = await move.Apply(path);
            if (error is not null && move.IsCurrent() && IsVisible && ReferenceEquals(DataContext, viewModel))
            {
                viewModel.StatusText = error;
            }
        }
    }
}
