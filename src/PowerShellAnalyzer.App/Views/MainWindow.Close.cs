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

        if (_closeReviewPending)
        {
            _resumeApplicationQuit |= reason == WindowCloseReason.ApplicationShutdown;
            return true;
        }

        var viewModel = DataContext as MainWindowViewModel;
        if (viewModel is not null && (_isWorkspacePickerOpen || viewModel.IsDocumentFileOperationInProgress))
        {
            viewModel.StatusText = "Finish the current file operation, then try closing again.";
            return true;
        }

        var noDirtyDocuments = viewModel is null || !viewModel.Documents.Any(document => document.IsDirty);
        var noPendingWork = viewModel is not { IsProfileWritePending: true } &&
            viewModel is not { IsOwnedDebuggerCleanupPending: true } && _retiredOwnedDebuggerCleanup.IsCompleted;
        if (noDirtyDocuments && (noPendingWork || reason == WindowCloseReason.OSShutdown))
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

    private async void ReviewAndCloseAsync(MainWindowViewModel? viewModel)
    {
        try
        {
            if (!IsVisible || !ReferenceEquals(viewModel, DataContext))
            {
                return;
            }

            Func<bool>? canClose = viewModel is null ? static () => true : await viewModel.ReviewWindowCloseAsync();
            if (canClose is null || !IsVisible || !ReferenceEquals(viewModel, DataContext))
            {
                return;
            }

            if (viewModel is not null)
            {
                await viewModel.FlushProfileWritesAsync();
            }
            if (!IsVisible || !ReferenceEquals(viewModel, DataContext) || !canClose())
            {
                return;
            }

            // Keep the lifetime and dispatcher available until accepted shutdown has released the private session.
            await Task.WhenAll(viewModel?.StopOwnedScriptDebuggerAsync() ?? Task.CompletedTask, _retiredOwnedDebuggerCleanup);
            _reviewedClose = () => ReferenceEquals(viewModel, DataContext) && !_isWorkspacePickerOpen &&
                viewModel is not { IsDocumentFileOperationInProgress: true } &&
                viewModel is not { IsProfileWritePending: true } && _retiredOwnedDebuggerCleanup.IsCompleted && canClose();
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
