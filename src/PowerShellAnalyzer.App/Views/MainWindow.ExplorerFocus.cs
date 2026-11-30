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

    private void RequestExplorerFocus(bool fromMenu = false)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        var request = ++_explorerFocusRequest;
        var workspace = viewModel.WorkspaceFolderPath;
        var origin = FocusManager?.GetFocusedElement();
        viewModel.IsFileExplorerVisible = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (request != _explorerFocusRequest || !IsVisible || !ReferenceEquals(DataContext, viewModel) ||
                !viewModel.IsFileExplorerVisible || workspace != viewModel.WorkspaceFolderPath)
            {
                return;
            }

            // A closing menu or disappearing restore button can legitimately move focus before layout.
            if (!fromMenu && origin is Control { IsEffectivelyVisible: true } &&
                FocusManager?.GetFocusedElement() is { } focused && !ReferenceEquals(focused, origin))
            {
                return;
            }

            WorkbenchSidebar.FocusExplorer(viewModel);
        }, DispatcherPriority.Loaded);
    }
}
