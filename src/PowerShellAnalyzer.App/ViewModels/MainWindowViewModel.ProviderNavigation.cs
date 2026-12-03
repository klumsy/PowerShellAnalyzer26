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
        var token = request.Token;
        runspace.ProviderAddressRequest = request;
        runspace.ProviderAddressError = null;
        ProviderPathResolution result;
        (ProviderItemViewModel Item, IndexPath Path)? revealed = null;
        try
        {
            result = await runspace.Session.TryResolveProviderPathAsync(context, literalPath, token).ConfigureAwait(false);
            if (result.Entry is { } entry)
                revealed = await _uiDispatcher.InvokeAsync(() => RevealMountedProviderAddressAsync(runspace, source, entry, IsCurrent, token))
                    .ConfigureAwait(false);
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
            var currentRequest = IsCurrent();
            runspace.ProviderAddressRequest = null;
            if (!currentRequest || !runspace.CanBrowseProviderAddress) return null;
            if (result.Entry is not { } entry)
            {
                runspace.ProviderAddressError = result.Error ?? "Could not resolve the requested path.";
                return null;
            }

            runspace.IsApplyingProviderVisit = true;
            try
            {
                ProviderItemViewModel target;
                var known = revealed is { } route && source.TryGetModelAt(route.Path, out var current) && ReferenceEquals(current, route.Item)
                    ? revealed : FindLoadedProviderAddress(runspace, entry);
                if (known is { } loaded)
                {
                    target = loaded.Item;
                    if (loaded.Path.Count > 1) source.Expand(loaded.Path.Slice(0, loaded.Path.Count - 1));
                    selection.SelectedIndex = loaded.Path;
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

        bool IsCurrent() => !_isDisposing && !token.IsCancellationRequested && ReferenceEquals(SelectedRunspace, runspace) &&
            ReferenceEquals(runspace.ProviderAddressRequest, request) && ReferenceEquals(runspace.ProviderTreeSource, source) &&
            runspace.LatestExecutionRequestId == execution && runspace is { IsRetired: false, IsBusy: false, IsDebuggerStopped: false,
                IsStartingProfile: false, SelectedWorkspaceTab: RunspaceWorkspaceTab.ProviderExplorer };
    }

    private async Task<(ProviderItemViewModel Item, IndexPath Path)?> RevealMountedProviderAddressAsync(RunspaceTabViewModel runspace,
        HierarchicalTreeDataGridSource<ProviderItemViewModel> source, ProviderEntry entry, Func<bool> isCurrent, CancellationToken token)
    {
        if (!isCurrent() || entry is not { ProviderName: "FileSystem", LocationPath: { } address, Root: { } actualRoot } ||
            !Path.IsPathFullyQualified(entry.DisplayPath) || !Path.IsPathFullyQualified(actualRoot) ||
            address.IndexOf(':') is not (> 0 and var separator)) return null;
        if (FindLoadedProviderAddress(runspace, entry) is { } known) return known;

        var name = address[..separator];
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var nativeRoot = Path.TrimEndingDirectorySeparator(actualRoot);
        var root = runspace.ProviderItems.FirstOrDefault(item => !ReferenceEquals(item, runspace.ProviderAddressRoot) &&
            item is { IsPlaceholder: false, IsContainer: true, ProviderName: "FileSystem" } &&
            item.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
            Path.TrimEndingDirectorySeparator(item.DisplayPath).Equals(nativeRoot, comparison));
        if (root is null) return null;

        var relative = Path.GetRelativePath(nativeRoot, entry.DisplayPath);
        if (relative == "." || Path.IsPathRooted(relative)) return null;
        var names = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        if (names.Length is < 1 or > 31 || names.Any(part => part is "." or "..")) return null;

        var item = root;
        var path = new IndexPath(runspace.ProviderItems.IndexOf(item));
        var physical = nativeRoot;
        for (var depth = 0; depth < names.Length; depth++)
        {
            if (!IsCurrentItem()) return null;
            await LoadProviderChildrenAsync(runspace, item).WaitAsync(token);
            if (!IsCurrentItem()) return null;
            physical = Path.Combine(physical, names[depth]);
            var container = depth + 1 < names.Length || entry.IsContainer;
            var child = item.Children.FirstOrDefault(candidate => !candidate.IsPlaceholder &&
                candidate.ProviderName == "FileSystem" && candidate.IsContainer == container &&
                candidate.LocationPath?.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase) == true &&
                candidate.DisplayPath.Equals(physical, comparison));
            if (child is null) return null;
            path = path.Append(item.Children.IndexOf(child));
            item = child;
        }
        return IsCurrentItem() && string.Equals(item.LiteralProviderPath, entry.LiteralProviderPath, comparison) ? (item, path) : null;

        // Do not expand or move the selection until the entire verified chain is ready.
        bool IsCurrentItem() => isCurrent() && source.TryGetModelAt(path, out var current) && ReferenceEquals(current, item);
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
