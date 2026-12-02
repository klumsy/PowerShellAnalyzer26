using Avalonia.Controls;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal async Task<ProviderItemViewModel?> BrowseProviderAddressAsync(RunspaceTabViewModel runspace, string literalPath, int? historyIndex)
    {
        if (_isDisposing || !ReferenceEquals(SelectedRunspace, runspace) || !runspace.CanBrowseProviderAddress ||
            runspace.ProviderTreeSource is not { RowSelection: { } selection } source || string.IsNullOrWhiteSpace(literalPath)) return null;
        if (runspace.Session.CaptureProviderLocationContext() is not { } context)
        {
            runspace.ProviderAddressError = ProviderPathResolution.Unavailable.Error;
            return null;
        }

        var execution = runspace.LatestExecutionRequestId;
        using var request = new CancellationTokenSource();
        runspace.ProviderAddressRequest = request;
        runspace.ProviderAddressError = null;
        ProviderPathResolution result;
        try
        {
            result = await runspace.Session.TryResolveProviderPathAsync(context, literalPath, request.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { result = ProviderPathResolution.Unavailable; }
        catch (ObjectDisposedException) when (_isDisposing || runspace.IsRetired) { result = ProviderPathResolution.Unavailable; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            result = new(null, error.Message);
        }

        return await _uiDispatcher.InvokeAsync(() =>
        {
            if (!ReferenceEquals(runspace.ProviderAddressRequest, request)) return null;
            runspace.ProviderAddressRequest = null;
            if (_isDisposing || request.IsCancellationRequested || !ReferenceEquals(SelectedRunspace, runspace) || !runspace.CanBrowseProviderAddress ||
                !ReferenceEquals(runspace.ProviderTreeSource, source) || runspace.LatestExecutionRequestId != execution) return null;
            if (result.Entry is not { } entry)
            {
                runspace.ProviderAddressError = result.Error ?? "Could not resolve the requested path.";
                return null;
            }

            var target = CreateProviderItemViewModel(runspace, entry);
            runspace.IsApplyingProviderVisit = true;
            try
            {
                // A direct address can lie outside every loaded branch. One transient root
                // keeps the rest of the runspace's tree, including its expansion, intact.
                if (runspace.ProviderAddressRoot is { } previous) runspace.ProviderItems.Remove(previous);
                runspace.ProviderAddressRoot = target;
                runspace.ProviderItems.Insert(0, target);
                selection.SelectedIndex = new IndexPath(0);
                runspace.SelectedProvider = target;
                runspace.RecordProviderVisit(target, historyIndex);
                return target;
            }
            finally { runspace.IsApplyingProviderVisit = false; }
        });
    }
}
