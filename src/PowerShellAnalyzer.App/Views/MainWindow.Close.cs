using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private bool _closeReviewPending;
    private bool _resumeApplicationQuit;
    private Func<bool>? _reviewedClose;

    internal IClassicDesktopStyleApplicationLifetime? DesktopLifetime { get; init; }

    private void OnExitApplicationClick(object? sender, RoutedEventArgs e)
    {
        if (DesktopLifetime is { } desktop)
            desktop.TryShutdown();
        else
            Close();
    }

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
        if (viewModel is not null && (_isWorkspacePickerOpen || viewModel.IsDocumentFileOperationInProgress ||
            viewModel.IsRestoringWorkspaceSession || viewModel.IsWorkspaceRecoveryPreferencePending))
        {
            viewModel.StatusText = "Finish the current file operation, then try closing again.";
            return true;
        }

        var noDirtyDocuments = viewModel is null || !viewModel.Documents.Any(document => document.IsDirty);
        var noPendingWork = viewModel is not { IsProfileWritePending: true } &&
            viewModel is not { IsOwnedDebuggerCleanupPending: true } && _retiredOwnedDebuggerCleanup.IsCompleted;
        if (noDirtyDocuments && (reason == WindowCloseReason.OSShutdown ||
            noPendingWork && viewModel is not { OwnsWorkspaceSession: true }))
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

            var review = viewModel is null ? new WorkspaceCloseReview(static () => true, new HashSet<DocumentTabViewModel>())
                : await viewModel.ReviewWindowCloseAsync();
            if (review is null || !IsVisible || !ReferenceEquals(viewModel, DataContext))
            {
                return;
            }

            if (viewModel is not null)
            {
                await viewModel.FlushProfileWritesAsync();
            }
            if (!IsVisible || !ReferenceEquals(viewModel, DataContext) || !review.IsCurrent())
            {
                return;
            }

            // Keep the lifetime and dispatcher available until accepted shutdown has released the private session.
            await Task.WhenAll(viewModel?.StopOwnedScriptDebuggerAsync() ?? Task.CompletedTask, _retiredOwnedDebuggerCleanup);
            if (!IsVisible || !ReferenceEquals(viewModel, DataContext) || !review.IsCurrent())
                return;

            using var pauseRecovery = viewModel is null ? null : await viewModel.PauseWorkspaceRecoveryAsync();
            if (!IsVisible || !ReferenceEquals(viewModel, DataContext) || !review.IsCurrent() ||
                viewModel is { IsWorkspaceRecoveryPreferencePending: true })
                return;

            using var prepared = viewModel is null ? null : await viewModel.PrepareWorkspaceCloseAsync(review);
            if (!IsVisible || !ReferenceEquals(viewModel, DataContext)) return;

            // Preparing the checkpoint yields to the dispatcher. A newly queued profile write
            // must finish before the synchronous Closing callback can publish that checkpoint.
            if (viewModel is { IsProfileWritePending: true })
            {
                viewModel.StatusText = "Finishing workspace profile writes...";
                await viewModel.FlushProfileWritesAsync();
            }
            if (!IsVisible || !ReferenceEquals(viewModel, DataContext) || !review.IsCurrent()) return;

            _reviewedClose = ConfirmReviewedClose;
            if (_resumeApplicationQuit && DesktopLifetime is { } desktop)
            {
                desktop.TryShutdown();
            }
            else
            {
                Close();
            }

            bool ConfirmReviewedClose()
            {
                if (!ReferenceEquals(viewModel, DataContext)) return false;
                if (_isWorkspacePickerOpen || viewModel is { IsDocumentFileOperationInProgress: true } or { IsProfileWritePending: true } ||
                    !_retiredOwnedDebuggerCleanup.IsCompleted)
                {
                    if (viewModel is not null) viewModel.StatusText = "Workspace work is still in progress. Try closing again when it finishes.";
                    return false;
                }
                return review.IsCurrent() && PublishCheckpoint();
            }

            bool PublishCheckpoint()
            {
                if (prepared is null) return true;
                if (!prepared.IsCurrent())
                {
                    viewModel!.StatusText = "The workspace changed during quit. Review the current tabs and try again.";
                    return false;
                }
                try
                {
                    prepared.Checkpoint.Commit();
                    return true;
                }
                catch (Exception error) when (MainWindowViewModel.IsWorkspaceSessionError(error))
                {
                    viewModel!.StatusText = $"Could not checkpoint the workspace: {error.Message}";
                    return false;
                }
            }
        }
        catch (Exception error) when (viewModel is not null && MainWindowViewModel.IsWorkspaceSessionError(error))
        {
            viewModel.StatusText = $"Could not checkpoint the workspace: {error.Message}";
        }
        finally
        {
            _reviewedClose = null;
            _closeReviewPending = false;
            _resumeApplicationQuit = false;
        }
    }
}
