using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private QuickWatchWindow? _quickWatchWindow;

    private void OnQuickWatchMenuItemClick(object? sender, RoutedEventArgs e) => ShowQuickWatch(useEditorContext: true);

    private void ShowQuickWatch(bool useEditorContext)
    {
        if (DataContext is not MainWindowViewModel { CanOpenQuickWatch: true } viewModel)
        {
            return;
        }

        if (_quickWatchWindow is { } existing)
        {
            existing.Activate();
            return;
        }

        var restoreEditorFocus = DocumentArea.ActiveEditorHasFocus();
        var expression = useEditorContext ? DocumentArea.GetActiveQuickWatchExpression() : null;
        if (viewModel.OpenQuickWatch(expression) is not { } quickWatch)
        {
            return;
        }

        var window = new QuickWatchWindow { DataContext = quickWatch };
        _quickWatchWindow = window;
        window.Closed += (_, _) =>
        {
            _quickWatchWindow = null;
            var closedByUser = ReferenceEquals(viewModel.QuickWatch, quickWatch);
            viewModel.DismissQuickWatch(quickWatch);
            if (closedByUser && restoreEditorFocus)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (IsVisible && _quickWatchWindow is null && ReferenceEquals(DataContext, viewModel) &&
                        ReferenceEquals(viewModel.SelectedRunspace, quickWatch.Runspace))
                    {
                        DocumentArea.FocusActiveEditor();
                    }
                }, DispatcherPriority.Input);
            }
        };
        window.Show(this);
    }

    private void CloseInvalidatedQuickWatch()
    {
        if (_quickWatchWindow is { } window &&
            !ReferenceEquals(window.DataContext, (DataContext as MainWindowViewModel)?.QuickWatch))
        {
            window.Close();
        }
    }
}
