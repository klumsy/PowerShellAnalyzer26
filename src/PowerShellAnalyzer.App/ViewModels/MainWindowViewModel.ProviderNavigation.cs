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

            runspace.IsApplyingProviderVisit = true;
            try
            {
                ProviderItemViewModel target;
                if (FindLoadedProviderAddress(runspace, entry) is { } known)
                {
                    target = known.Item;
                    if (known.Path.Count > 1) source.Expand(known.Path.Slice(0, known.Path.Count - 1));
                    selection.SelectedIndex = known.Path;
                }
                else
                {
                    // Only an address outside the loaded tree needs a transient root.
                    target = CreateProviderItemViewModel(runspace, entry);
                    if (runspace.ProviderAddressRoot is { } previous) runspace.ProviderItems.Remove(previous);
                    runspace.ProviderAddressRoot = target;
                    runspace.ProviderItems.Insert(0, target);
                    selection.SelectedIndex = new IndexPath(0);
                }
                runspace.SelectedProvider = target;
                runspace.RecordProviderVisit(target, historyIndex);
                return target;
            }
            finally { runspace.IsApplyingProviderVisit = false; }
        });
    }

    private static (ProviderItemViewModel Item, IndexPath Path)? FindLoadedProviderAddress(RunspaceTabViewModel runspace, ProviderEntry entry)
    {
        if (entry.LiteralProviderPath is not { Length: > 0 } literal || entry.LocationPath is not { Length: > 0 } location) return null;
        var comparison = OperatingSystem.IsWindows() && entry.ProviderName == "FileSystem"
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var remaining = 4096;
        return Find(runspace.ProviderItems, default);

        (ProviderItemViewModel Item, IndexPath Path)? Find(IReadOnlyList<ProviderItemViewModel> items, IndexPath parent)
        {
            for (var i = 0; i < items.Count && remaining > 0; i++)
            {
                remaining--;
                var item = items[i];
                if (item.IsPlaceholder) continue;
                if (item.IsContainer == entry.IsContainer && item.ProviderName == entry.ProviderName &&
                    string.Equals(item.LiteralProviderPath, literal, comparison) && string.Equals(item.LocationPath, location, comparison))
                    return (item, parent.Append(i));
            }
            if (parent.Count < 31)
            {
                for (var i = 0; i < items.Count && remaining > 0; i++)
                    if (items[i] is { HasLoadedChildren: true, Children.Count: > 0 } item &&
                        Find(item.Children, parent.Append(i)) is { } found) return found;
            }

            return null;
        }
    }
}
