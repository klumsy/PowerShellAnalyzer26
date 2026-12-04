using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal bool CanCompareExplorerFiles => _folderSearchRoot is not null;

    internal ExplorerFileComparisonViewModel? CaptureExplorerComparison(FileExplorerItemViewModel baseline,
        FileExplorerItemViewModel current, Func<bool> selectionIsCurrent)
    {
        if (_folderSearchRoot is not { } anchor || PathsEqual(baseline.FullPath, current.FullPath) || !IsCurrent() ||
            ReadExplorerComparisonInput(baseline, anchor) is not { } left || ReadExplorerComparisonInput(current, anchor) is not { } right) return null;
        return new(left, right, IsCurrent);

        bool IsCurrent() => !_isDisposing && ReferenceEquals(_folderSearchRoot, anchor) && selectionIsCurrent();

    }

    private ExplorerFileComparisonViewModel.Input? ReadExplorerComparisonInput(FileExplorerItemViewModel item, IWorkspaceFolderSearchRoot anchor)
    {
        if (item.IsDirectory || CaptureExplorerRow(item) is not { } row) return null;
        return ReadExplorerComparisonInput(item.FullPath, row.RelativePath, row.IsCurrent, anchor);
    }

    private ExplorerFileComparisonViewModel.Input ReadExplorerComparisonInput(string path, string relativePath,
        Func<bool> isCurrent, IWorkspaceFolderSearchRoot anchor,
        Func<CancellationToken, Task<WorkspaceDocumentText?>>? readDisk = null, string? diskLabel = null)
    {
        var draft = FindDraft();
        var revision = draft?.TextRevision;
        var pathRevision = draft?.SourcePathRevision;
        var snapshot = draft is null ? null : new WorkspaceDocumentText(draft.Text, draft.DiskBaseline.Encoding);
        return new(relativePath, draft is not null, snapshot is null
            ? readDisk ?? (token => anchor.ReadExplicitFileAsync(path, token))
            : _ => Task.FromResult<WorkspaceDocumentText?>(snapshot),
            () => isCurrent() && ReferenceEquals(FindDraft(), draft) && draft?.TextRevision == revision &&
                draft?.SourcePathRevision == pathRevision && draft?.DiskBaseline.Encoding == snapshot?.Encoding,
            draft is null ? diskLabel : null);

        DocumentTabViewModel? FindDraft() => Documents.FirstOrDefault(document => document.IsDirty &&
            PathsEqual(document.SourcePath, path));
    }
}
