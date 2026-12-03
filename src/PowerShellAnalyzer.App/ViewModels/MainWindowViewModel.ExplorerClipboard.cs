using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed record ExplorerClipboardReview(string Destination, IReadOnlyList<ExplorerClipboardReview.Entry> Entries,
    Func<CancellationToken, Task<string?>> Apply)
{
    public string Caption => $"Copy {Entries.Count} item{(Entries.Count == 1 ? "" : "s")} into the workspace";
    public string Action => $"Copy {Entries.Count} item{(Entries.Count == 1 ? "" : "s")}";
    internal sealed record Entry(string Source, string Name, bool IsDirectory)
    {
        public string Kind => IsDirectory ? "Folder" : "File";
    }
}

public sealed partial class MainWindowViewModel
{
    internal Func<IReadOnlyList<DroppedWorkspaceItem>, ExplorerClipboardReview?>? CaptureExplorerClipboardImport(
        FileExplorerItemViewModel? item, Func<bool>? routeIsCurrent = null)
    {
        var root = WorkspaceFolderPath;
        var row = item is null ? null : CaptureExplorerRow(item);
        var folder = item is null ? root : item.IsDirectory ? item.FullPath : Path.GetDirectoryName(item.FullPath);
        var workspace = Volatile.Read(ref _workspaceOpenRequest);
        if (!IsFileExplorerVisible || item is not null && row is null ||
            folder is null || GetMoveSegments(root, folder) is not { } parent)
            return null;

        return Review;

        ExplorerClipboardReview? Review(IReadOnlyList<DroppedWorkspaceItem> items)
        {
            if (!DestinationIsCurrent()) return null;
            if (items.Count is 0 or > ExplorerTransferLimit)
            {
                StatusText = items.Count == 0 ? "The system clipboard does not contain any files or folders." :
                    $"Copy up to {ExplorerTransferLimit} local clipboard items at a time.";
                return null;
            }

            var entries = new List<ExplorerClipboardReview.Entry>();
            var seen = new HashSet<string>(ExplorerPathComparer);
            foreach (var payload in items)
            {
                try
                {
                    if (!Path.IsPathFullyQualified(payload.Path)) throw new ArgumentException();
                    var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(payload.Path));
                    var name = Path.GetFileName(path);
                    if (!WorkspaceEntryName.CanImport(name)) throw new ArgumentException();
                    if (seen.Add(path)) entries.Add(new(path, name, payload.IsDirectory));
                }
                catch (Exception error) when (IsWorkspaceFileError(error))
                {
                    StatusText = "Clipboard items must be local files or folders with portable names.";
                    return null;
                }
            }
            var directories = entries.Where(entry => entry.IsDirectory).Select(entry => entry.Source).ToHashSet(ExplorerPathComparer);
            entries.RemoveAll(entry => HasSelectedExplorerAncestor(Path.GetPathRoot(entry.Source)!, entry.Source, directories));
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                if (!names.Add(NameKey(entry.Name)))
                {
                    StatusText = $"More than one clipboard item would be named {entry.Name}. Copy them separately.";
                    return null;
                }
                if (entry.IsDirectory && GetMoveSegments(entry.Source, folder) is not null)
                {
                    StatusText = $"Choose a destination outside {entry.Name}.";
                    return null;
                }
            }

            return new(folder, entries.ToArray(), ApplyAsync);

            async Task<string?> ApplyAsync(CancellationToken token)
            {
                if (!DestinationIsCurrent()) return "The selected destination changed. No items were copied.";
                if (_documentFileOperationInProgress) return "Finish the current file action before pasting.";

                var selection = _fileExplorerSelectionRevision;
                var copied = 0;
                string? issue = null;
                await RunDocumentFileOperationAsync(async () =>
                {
                    try
                    {
                        var children = await _workspaceFileService.GetEntriesAsync(folder, token);
                        token.ThrowIfCancellationRequested();
                        var conflict = children.FirstOrDefault(child => names.Contains(NameKey(child.Name)))?.Name ??
                            Documents.FirstOrDefault(tab => tab.SourcePath is { } path && ExplorerPathComparer.Equals(Path.GetDirectoryName(path), folder) &&
                                names.Contains(NameKey(Path.GetFileName(path))))?.Title;
                        if (conflict is not null)
                        {
                            issue = $"{conflict} already uses a destination path. No items were copied.";
                            return;
                        }
                        foreach (var entry in entries)
                        {
                            token.ThrowIfCancellationRequested();
                            if (!DestinationIsCurrent())
                            {
                                issue = "The selected destination changed.";
                                break;
                            }
                            StatusText = $"Importing {copied + 1} of {entries.Count}: {entry.Name}...";
                            await _workspaceFileService.ImportLocalEntryAsync(entry.Source, entry.IsDirectory, root, parent,
                                entry.Name, token);
                            copied++;
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { issue = "Import canceled."; }
                    catch (Exception error) when (IsWorkspaceFileError(error) || error is EntryPointNotFoundException)
                    {
                        issue = $"Import stopped: {error.Message}";
                    }
                    if (!WorkspaceIsCurrent()) return;
                    if (copied == 0)
                    {
                        if (issue is not null) StatusText = issue;
                        return;
                    }
                    var first = entries[0];
                    var status = copied == entries.Count ? $"Imported {copied} item{(copied == 1 ? "" : "s")} into {folder}." :
                        $"Imported {copied} of {entries.Count} items. Completed copies were kept.";
                    RefreshFileExplorerCommand.Cancel();
                    var reveal = copied == entries.Count && !token.IsCancellationRequested && DestinationIsCurrent();
                    await RefreshFileExplorerAsync(CancellationToken.None, null, copy: new(
                        Path.Combine(folder, first.Name), first.IsDirectory, parent, selection, status,
                        () => reveal && routeIsCurrent?.Invoke() != false));
                });
                return issue is null ? null : copied == 0 ? issue : $"{issue} Copied {copied} of {entries.Count}; completed copies were kept.";
            }
        }

        bool WorkspaceIsCurrent() => !_isDisposing && root == WorkspaceFolderPath &&
            workspace == Volatile.Read(ref _workspaceOpenRequest);
        bool DestinationIsCurrent() => WorkspaceIsCurrent() && IsFileExplorerVisible &&
            (row is null || row.Value.IsCurrent()) && routeIsCurrent?.Invoke() != false;

        static string NameKey(string name) => WorkspaceEntryName.CanImport(name) ? name.Normalize() : name;
    }
}
