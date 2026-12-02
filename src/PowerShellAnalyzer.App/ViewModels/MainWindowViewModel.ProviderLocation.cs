using CommunityToolkit.Mvvm.Input;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly HashSet<RunspaceTabViewModel> _providerLocationPending = [];

    public IAsyncRelayCommand SetSelectedProviderLocationCommand { get; }

    private bool CanSetSelectedProviderLocation() =>
        SelectedRunspace is { } runspace && ProviderActionTarget(runspace) is { } item &&
        CanSetProviderLocation(runspace, item);

    private Task SetSelectedProviderLocationAsync() =>
        SelectedRunspace is { } runspace && ProviderActionTarget(runspace) is { } item
            ? SetProviderLocationAsync(runspace, item) : Task.CompletedTask;

    internal bool CanSetProviderLocation(RunspaceTabViewModel runspace, ProviderItemViewModel item) =>
        !_isDisposing && ReferenceEquals(SelectedRunspace, runspace) &&
        runspace is { IsRetired: false, IsBusy: false, IsDebuggerStopped: false, IsStartingProfile: false,
            SelectedWorkspaceTab: RunspaceWorkspaceTab.ProviderExplorer } &&
        !_providerLocationPending.Contains(runspace) &&
        item is { IsContainer: true, IsPlaceholder: false, LocationPath: { Length: > 0 } };

    internal async Task SetProviderLocationAsync(RunspaceTabViewModel runspace, ProviderItemViewModel item)
    {
        if (!CanSetProviderLocation(runspace, item) || item.LocationPath is not { } path) return;
        if (runspace.Session.CaptureProviderLocationContext() is not { } context)
        {
            Report(ProviderLocationChange.Unavailable.Error!);
            return;
        }

        var request = runspace.LatestExecutionRequestId;
        _providerLocationPending.Add(runspace);
        SetSelectedProviderLocationCommand.NotifyCanExecuteChanged();
        InvalidateCommandSuggestions(runspace);
        try
        {
            var result = await runspace.Session.TrySetProviderLocationAsync(context, path).ConfigureAwait(false);
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (_isDisposing || runspace.IsRetired || runspace.LatestExecutionRequestId != request) return;
                if (result.Path is not { } destination)
                {
                    Report(result.Error ?? "The location could not be changed.");
                    return;
                }

                runspace.CurrentLocationPath = destination;
                Report($"Location set to {destination}.");
            });
            if (result.Path is not null && runspace.LatestExecutionRequestId == request)
                await RefreshPromptAsync(runspace, appendToTranscript: false).ConfigureAwait(false);
        }
        catch (ObjectDisposedException) when (_isDisposing || runspace.IsRetired) { }
        finally
        {
            await _uiDispatcher.InvokeAsync(() =>
            {
                _providerLocationPending.Remove(runspace);
                if (_isDisposing || runspace.IsRetired) return;
                SetSelectedProviderLocationCommand.NotifyCanExecuteChanged();
                QueueCompletionRefresh(runspace);
            });
        }

        void Report(string message)
        {
            runspace.StatusText = message;
            if (ReferenceEquals(SelectedRunspace, runspace)) StatusText = message;
        }
    }
}
