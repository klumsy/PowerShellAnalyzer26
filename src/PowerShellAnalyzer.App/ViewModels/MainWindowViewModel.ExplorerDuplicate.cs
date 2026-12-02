using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal (string SuggestedName, Func<string?, Task<string?>> Duplicate)? CaptureExplorerDuplicate(FileExplorerItemViewModel item)
    {
        var root = WorkspaceFolderPath;
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        if (item.IsDirectory || CaptureExplorerRow(item) is not { } row ||
            GetWorkspaceFileSegments(root, item.FullPath) is not { Length: > 0 } segments)
        {
            return null;
        }

        var parentSegments = segments[..^1];
        var suggested = SuggestExplorerCopyName(item.Name);
        return (WorkspaceEntryName.IsPortable(suggested) ? suggested : string.Empty, DuplicateAsync);

        async Task<string?> DuplicateAsync(string? name)
        {
            if (!row.IsCurrent())
            {
                return "The Explorer file changed. Reopen Duplicate File from the current row.";
            }
            if (!WorkspaceEntryName.IsPortable(name) || string.Equals(name, item.Name, StringComparison.OrdinalIgnoreCase))
            {
                return "Enter a different portable filename, not a path. Include the file extension if you want to keep it.";
            }
            if (_documentFileOperationInProgress)
            {
                return "Finish the current file action before duplicating.";
            }

            var destination = Path.Combine(Path.GetDirectoryName(item.FullPath)!, name!);
            if (Documents.Any(document => string.Equals(document.SourcePath, destination, StringComparison.OrdinalIgnoreCase)))
            {
                return "A document with that path is already open.";
            }

            string? error = null;
            await RunDocumentFileOperationAsync(async () =>
            {
                var reveal = ++_fileExplorerRevealRevision;
                var selection = _fileExplorerSelectionRevision;
                try
                {
                    await _workspaceFileService.DuplicateWorkspaceFileAsync(root, parentSegments, segments[^1], name!);
                }
                catch (Exception failure) when (IsWorkspaceFileError(failure) || failure is EntryPointNotFoundException)
                {
                    error = $"Could not duplicate {item.Name}: {failure.Message}";
                    return;
                }

                if (!IsSameWorkspace())
                {
                    return;
                }

                AddSavedFileToExplorer(destination);
                if (!CanReveal() || FindSiblings(root, parentSegments)?.FirstOrDefault(candidate =>
                    !candidate.IsDirectory && PathsEqual(candidate.FullPath, destination)) is not { } copy)
                {
                    return;
                }

                selection = SetFileExplorerSelection(copy);
                if (CanReveal())
                {
                    StatusText = $"Duplicated {item.Name} as {name}.";
                    FileExplorerRevealRequested?.Invoke(copy, () => CanReveal() && CaptureExplorerRow(copy) is not null);
                }

                bool CanReveal() => IsSameWorkspace() && row.IsCurrent() && reveal == _fileExplorerRevealRevision &&
                    selection == _fileExplorerSelectionRevision;
            });
            return error;
        }

        bool IsSameWorkspace() => !_isDisposing && workspaceRequest == Volatile.Read(ref _workspaceOpenRequest) && root == WorkspaceFolderPath;
    }

    private static string SuggestExplorerCopyName(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        return (stem.Length == 0 ? "Copy" : stem + " copy") + Path.GetExtension(name);
    }
}
