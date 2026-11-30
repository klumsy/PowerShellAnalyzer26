using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private bool _closeReviewPending;
    private bool _resumeApplicationQuit;
    private Func<bool>? _reviewedClose;

    internal IClassicDesktopStyleApplicationLifetime? DesktopLifetime { get; init; }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel)
        {
            e.Cancel = ShouldDeferClose(e.CloseReason);
        }
    }

    private bool ShouldDeferClose(WindowCloseReason reason)
    {
        if (_reviewedClose is { } canClose && reason != WindowCloseReason.OSShutdown)
        {
            return !canClose();
        }

        if (DataContext is not MainWindowViewModel viewModel)
        {
            return false;
        }

        if (_closeReviewPending)
        {
            _resumeApplicationQuit |= reason == WindowCloseReason.ApplicationShutdown;
            return true;
        }

        if (_isWorkspacePickerOpen || viewModel.IsDocumentFileOperationInProgress)
        {
            viewModel.StatusText = "Finish the current file operation, then try closing again.";
            return true;
        }

        if (!viewModel.Documents.Any(document => document.IsDirty) &&
            (!viewModel.IsBreakpointWorkspaceWritePending || reason == WindowCloseReason.OSShutdown))
        {
            return false;
        }

        // The workbench owns the document workspace. Its close reason distinguishes app quit from OS shutdown.
        if (reason is WindowCloseReason.WindowClosing or WindowCloseReason.ApplicationShutdown)
        {
            _closeReviewPending = true;
            _resumeApplicationQuit = reason == WindowCloseReason.ApplicationShutdown;
            // Return cancellation to Avalonia before opening a dialog or retrying a close.
            Dispatcher.UIThread.Post(() => ReviewAndCloseAsync(viewModel));
        }

        return true;
    }

    private async void ReviewAndCloseAsync(MainWindowViewModel viewModel)
    {
        try
        {
            if (!IsVisible || !ReferenceEquals(viewModel, DataContext) ||
                await viewModel.ReviewWindowCloseAsync() is not { } canClose ||
                !IsVisible || !ReferenceEquals(viewModel, DataContext))
            {
                return;
            }

            await viewModel.FlushBreakpointWorkspaceAsync();
            _reviewedClose = () => ReferenceEquals(viewModel, DataContext) && !_isWorkspacePickerOpen &&
                !viewModel.IsDocumentFileOperationInProgress && !viewModel.IsBreakpointWorkspaceWritePending && canClose();
            if (_resumeApplicationQuit && DesktopLifetime is { } desktop)
            {
                desktop.TryShutdown();
            }
            else
            {
                Close();
            }
        }
        finally
        {
            _reviewedClose = null;
            _closeReviewPending = false;
            _resumeApplicationQuit = false;
        }
    }
}
