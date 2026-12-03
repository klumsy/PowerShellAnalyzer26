using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private long _explorerFocusRequest;

    public static KeyGesture FocusExplorerGesture { get; } =
        new(Key.E, (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control) | KeyModifiers.Shift);

    private void OnFocusExplorerClick(object? sender, RoutedEventArgs e) =>
        RequestExplorerFocus(fromMenu: sender is MenuItem);

    private void OnExplorerViewOptionsClick(object? sender, RoutedEventArgs e) => RequestExplorerFocus(fromMenu: true, viewOptions: true);

    private void OnDocumentMapClick(object? sender, RoutedEventArgs e) => WorkbenchSidebar.FocusDocumentMap();

    private void OnToggleExplorerToolbarClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        if (viewModel.IsFileExplorerVisible)
        {
            viewModel.ToggleFileExplorerCommand.Execute(null);
        }
        else
        {
            RequestExplorerFocus();
        }
    }

    private void RequestExplorerFocus(bool fromMenu = false, bool viewOptions = false)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        var request = ++_explorerFocusRequest;
        var workspace = viewModel.WorkspaceFolderPath;
        var origin = FocusManager?.GetFocusedElement();
        viewModel.ShowDocumentMap = false;
        viewModel.IsFileExplorerVisible = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (request != _explorerFocusRequest || !IsVisible || !ReferenceEquals(DataContext, viewModel) ||
                !viewModel.IsFileExplorerVisible || viewModel.ShowDocumentMap || workspace != viewModel.WorkspaceFolderPath)
            {
                return;
            }

            // A closing menu can legitimately move focus before layout.
            if (!fromMenu && origin is Control { IsEffectivelyVisible: true } &&
                FocusManager?.GetFocusedElement() is { } focused && !ReferenceEquals(focused, origin))
            {
                return;
            }

            if (viewOptions) WorkbenchSidebar.OpenExplorerViewOptions(viewModel);
            else WorkbenchSidebar.FocusExplorer(viewModel);
        }, DispatcherPriority.Loaded);
    }
}
