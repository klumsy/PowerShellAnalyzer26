using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private long _explorerSessionDisclosureRevision;
    private bool _applyingExplorerSession;

    private WorkspaceExplorerState? CaptureExplorerSession(string? workspace)
    {
        if (workspace is null) return null;
        var expanded = new List<string>();
        var remaining = WorkspaceExplorerState.MaximumCharacters - WorkspaceExplorerState.MaximumRouteLength;
        var selection = SelectedFileExplorerItem;
        string? selected = null;
        Visit(FileExplorerItems, string.Empty);
        return expanded.Count == 0 && selected is null ? null : new(expanded.ToArray(), selected, selection?.IsDirectory == true);

        void Visit(IEnumerable<FileExplorerItemViewModel> items, string parent)
        {
            foreach (var item in items)
            {
                var isSelected = ReferenceEquals(item, selection);
                if (item.IsPlaceholder || !isSelected &&
                    (!item.IsDirectory || !item.IsExpanded || expanded.Count >= WorkspaceExplorerState.MaximumExpanded)) continue;
                var route = parent.Length == 0 ? item.Name : $"{parent}/{item.Name}";
                if (!WorkspaceExplorerState.IsRoute(route)) continue;
                if (isSelected) selected = route;
                if (!item.IsDirectory || !item.IsExpanded || expanded.Count >= WorkspaceExplorerState.MaximumExpanded || route.Length > remaining)
                    continue;
                remaining -= route.Length;
                expanded.Add(route);
                Visit(item.Children, route);
            }
        }
    }

    private static string ExplorerSessionPath(string root, string route) =>
        Path.Combine(root, route.Replace('/', Path.DirectorySeparatorChar));

    private void ApplyExplorerSession(ExplorerSnapshot snapshot, WorkspaceExplorerState state)
    {
        var root = WorkspaceFolderPath;
        _applyingExplorerSession = true;
        try
        {
            ReconcileExplorerDirectory(_explorerRootItems, snapshot.Listings[root], snapshot.Listings);
            var selectedPath = state.Selected is { } route ? ExplorerSessionPath(root, route) : null;
            FileExplorerItemViewModel? selection = null;
            foreach (var item in EnumerateFileExplorerItems(FileExplorerItems))
            {
                if (item.IsDirectory && item.HasChildren && snapshot.Listings.ContainsKey(item.FullPath)) item.IsExpanded = true;
                if (item.IsDirectory == state.SelectedIsDirectory && ExplorerPathComparer.Equals(item.FullPath, selectedPath) && !item.IsPlaceholder)
                    selection = item;
            }
            SetFileExplorerSelection(selection);
        }
        finally { _applyingExplorerSession = false; }
    }

    private void RevealRestoredExplorerSelection()
    {
        if (SelectedFileExplorerItem is not { } item || !IsFileExplorerVisible) return;
        var revision = _fileExplorerSelectionRevision;
        FileExplorerRevealRequested?.Invoke(item, () => revision == _fileExplorerSelectionRevision && CaptureExplorerRow(item) is not null);
    }
}
