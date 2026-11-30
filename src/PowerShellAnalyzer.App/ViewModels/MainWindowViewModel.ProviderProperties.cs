namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private void UpdateProviderProperties(RunspaceTabViewModel runspace, ProviderItemViewModel? item)
    {
        if (_isDisposing || ReferenceEquals(runspace.ProviderPropertiesItem, item))
        {
            return;
        }

        CancelProviderPropertiesRequest(runspace);
        runspace.ProviderPropertiesItem = item;
        if (item is null || item.IsPlaceholder)
        {
            runspace.ProviderProperties = [];
            return;
        }

        PropertyEntryViewModel[] metadata =
        [
            new("Name", item.Name),
            new("Path", item.DisplayPath),
            new("ProviderName", item.ProviderName),
            new("Kind", item.ItemKind),
        ];
        runspace.ProviderProperties = metadata;
        if (item.RawValue is not { } value)
        {
            return;
        }

        var request = new CancellationTokenSource();
        runspace.ProviderPropertiesRequest = request;
        _ = CapturePropertiesAsync();

        async Task CapturePropertiesAsync()
        {
            try
            {
                // Provider records already contain captured note properties; no live getters or stop context are needed.
                var snapshot = await runspace.Session.InspectObjectAsync(value, previewOnly: true,
                    debuggerStop: null, debuggerFrame: 0, request.Token).ConfigureAwait(false);
                if (snapshot is null || _isDisposing || request.IsCancellationRequested)
                {
                    return;
                }

                var extra = snapshot.SummaryEntries
                    .Where(entry => metadata.All(row => !row.Name.Equals(entry.Name, StringComparison.OrdinalIgnoreCase)))
                    .Select(entry => new PropertyEntryViewModel(entry.Name, entry.Value));
                PropertyEntryViewModel[] rows = [.. metadata, .. extra];
                await _uiDispatcher.InvokeAsync(() => ApplyIfCurrent(rows));
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
            }
            catch (Exception)
            {
                if (!_isDisposing && !request.IsCancellationRequested)
                {
                    await _uiDispatcher.InvokeAsync(() => ApplyIfCurrent([.. metadata, new("Captured properties", "Unavailable")]));
                }
            }
            finally
            {
                if (!request.IsCancellationRequested)
                {
                    await _uiDispatcher.InvokeAsync(() =>
                    {
                        if (ReferenceEquals(runspace.ProviderPropertiesRequest, request))
                        {
                            runspace.ProviderPropertiesRequest = null;
                        }
                    });
                }
                request.Dispose();
            }
        }

        void ApplyIfCurrent(IReadOnlyList<PropertyEntryViewModel> rows)
        {
            if (!_isDisposing && !request.IsCancellationRequested &&
                ReferenceEquals(runspace.ProviderPropertiesRequest, request) &&
                ReferenceEquals(ProviderActionTarget(runspace), item))
            {
                runspace.ProviderProperties = rows;
            }
        }
    }

    private static void CancelProviderPropertiesRequest(RunspaceTabViewModel runspace)
    {
        var request = runspace.ProviderPropertiesRequest;
        runspace.ProviderPropertiesRequest = null;
        request?.Cancel();
    }
}
