using Avalonia.Threading;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private WorkspaceReplacementUndo? _lastWorkspaceReplacement;
    public bool HasWorkspaceReplacementUndo => _lastWorkspaceReplacement is not null;
    public string UndoWorkspaceEditLabel => $"Undo {_lastWorkspaceReplacement?.Operation ?? "Replace in Files"}";

    internal WorkspaceReplaceViewModel? CreateWorkspaceReplacement(Func<bool> isOriginCurrent)
    {
        if (!CanOpenWorkspaceQuickOpen) return null;
        var root = WorkspaceFolderPath;
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        return new(root, ReviewAsync, ApplyAsync, IsCurrent);

        bool SameWorkspace() => !_isDisposing && WorkspaceFolderPath == root && workspaceRequest == Volatile.Read(ref _workspaceOpenRequest);
        bool IsCurrent() => SameWorkspace() && isOriginCurrent();

        async Task<WorkspaceReplacementReview> ReviewAsync(string query, string replacement, bool matchCase, bool useRegex,
            WorkspaceSearchPathFilter? filter, CancellationToken token)
        {
            var open = Documents.Where(document => document.SourcePath is not null).Select(document => new WorkspaceReplacementBuffer(
                new WorkspaceTextBuffer(document.SourcePath!, document.Text, document.IsDirty, document.LastSavedText), document,
                document.TextRevision, document.SourcePathRevision)).ToArray();
            var hits = await _workspaceTextSearch.FindAsync(root, query, matchCase, open.Select(item => item.Buffer).ToArray(),
                token, filter, useRegex ? new WorkspaceRegexOptions(replacement) : null).ConfigureAwait(false);
            if (hits.Error is { } error) return new([], error);
            if (hits.ResultLimitReached || hits.ScanLimitReached)
                return new([], "Search reached a scan or result limit. Narrow the search before replacing.");

            var files = new List<WorkspaceReplacementFile>();
            foreach (var group in hits.Matches.GroupBy(match => match.FullPath, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                var first = group.First();
                var relative = Path.GetRelativePath(root, group.Key);
                if (Path.IsPathRooted(relative) || relative.Split(Path.DirectorySeparatorChar)[0] is "." or "..")
                    return new([], "A match is outside the open workspace. Nothing was reviewed.");
                if (filter?.IncludesFile(relative.Replace(Path.DirectorySeparatorChar, '/')) == false)
                    return new([], "A match is outside the file filter. Nothing was reviewed.");
                var buffer = open.FirstOrDefault(item => PathsEqual(item.Buffer.FullPath, group.Key));
                if ((buffer is not null) != first.FromOpenBuffer || group.Any(hit => hit.FromOpenBuffer != first.FromOpenBuffer))
                    return Changed(first.RelativePath);

                var original = buffer?.Buffer.Text ?? await _workspaceTextSearch.ReadSourceAsync(root, group.Key, token).ConfigureAwait(false);
                if (original is null) return Changed(first.RelativePath);
                var change = await Task.Run(() => WorkspaceReplacement.Compose(original, group.ToArray(), replacement, token, useRegex), token).ConfigureAwait(false);
                if (change is null) return Changed(first.RelativePath);
                if (change.Edits.Count > 0) files.Add(new(group.Key, relative, buffer, change));
            }
            var skipped = hits.SkippedItems > 0 ? $" {hits.SkippedItems} unreadable, binary, or oversized item(s) were skipped." : "";
            return new(files, (files.Count == 0 ? "No changes to review." : "Review the changes and choose files to edit.") + skipped);
        }

        async Task<string?> ApplyAsync(IReadOnlyList<WorkspaceReplacementFile> selected, CancellationToken token)
        {
            if (!IsCurrent() || _documentFileOperationInProgress || _activeExplorerRelocation is not null)
                return "The workspace is changing. Nothing was edited.";

            foreach (var file in selected.Where(file => file.Buffer is null))
            {
                token.ThrowIfCancellationRequested();
                var text = await _workspaceTextSearch.ReadSourceAsync(root, file.FullPath, token).ConfigureAwait(false);
                if (text != file.Change.Original) return Changed(file.RelativePath).Message;
            }

            return await Dispatcher.UIThread.InvokeAsync<string?>(() =>
            {
                if (token.IsCancellationRequested || !IsCurrent() || _documentFileOperationInProgress || _activeExplorerRelocation is not null)
                    return "The workspace changed. Nothing was edited.";
                foreach (var file in selected)
                {
                    var document = Documents.FirstOrDefault(tab => PathsEqual(tab.SourcePath, file.FullPath));
                    if (file.Buffer is not { } buffer ? document is not null : !buffer.IsCurrent(document))
                        return Changed(file.RelativePath).Message;
                }

                ApplyWorkspaceDraftEdits(root, workspaceRequest, "Replace in Files", selected,
                    $"Replaced {selected.Sum(file => file.Count)} match(es)");
                return null;
            });
        }
    }

    private void ApplyWorkspaceDraftEdits(string root, long workspaceRequest, string operation,
        IReadOnlyList<WorkspaceReplacementFile> files, string summary)
    {
        var undo = new List<WorkspaceReplacementUndoItem>(files.Count);
        foreach (var file in files)
        {
            var tab = file.Buffer?.Document;
            if (tab is null)
            {
                tab = CreateDocumentTab(Path.GetFileName(file.FullPath), file.Change.Original, file.FullPath);
                Documents.Add(tab);
            }
            var dirtyBefore = tab.IsDirty;
            var saved = tab.LastSavedText;
            var caret = tab.CaretOffset;
            tab.SetEditorText(file.Change.Updated, file.Change.Edits.Reverse()
                .Select(edit => new SourceTextEdit(edit.Offset, edit.Before, edit.After)).ToArray());
            tab.CaretOffset = TranslateCaret(caret, file.Change.Edits);
            undo.Add(new(tab, tab.TextRevision, tab.SourcePathRevision, saved, dirtyBefore, file.Change));
        }

        if (undo.All(item => !ReferenceEquals(item.Document, SelectedDocument))) SelectedDocument = undo[0].Document;
        RecordWorkspaceDraftEdits(root, workspaceRequest, operation, undo, summary);
    }

    private void RecordWorkspaceDraftEdits(string root, long workspaceRequest, string operation,
        IReadOnlyList<WorkspaceReplacementUndoItem> undo, string summary)
    {
        _lastWorkspaceReplacement = new(root, workspaceRequest, operation, undo);
        OnPropertyChanged(nameof(HasWorkspaceReplacementUndo));
        OnPropertyChanged(nameof(UndoWorkspaceEditLabel));
        StatusText = $"{summary} in {undo.Count} draft(s). Nothing was saved to disk.";
    }

    internal void UndoWorkspaceReplacement()
    {
        if (_lastWorkspaceReplacement is not { } undo) return;
        if (_documentFileOperationInProgress || _activeExplorerRelocation is not null)
        {
            StatusText = "Wait for the file operation before undoing the batch.";
            return;
        }
        ClearWorkspaceReplacementUndo();
        if (_isDisposing || undo.Root != WorkspaceFolderPath || undo.WorkspaceRequest != Volatile.Read(ref _workspaceOpenRequest) ||
            undo.Items.Any(item => !Documents.Contains(item.Document) || item.Document.TextRevision != item.TextRevision ||
                item.Document.SourcePathRevision != item.PathRevision || item.Document.LastSavedText != item.Saved || !item.Document.IsDirty))
        {
            StatusText = "Cannot undo this batch: an affected draft was edited, saved, moved, or closed. Nothing was changed.";
            return;
        }
        foreach (var item in undo.Items)
        {
            var shift = 0;
            var reverse = new List<WorkspaceReplacement.Edit>();
            foreach (var edit in item.Change.Edits)
            {
                reverse.Add(new(edit.Offset + shift, edit.After, edit.Before));
                shift += edit.After.Length - edit.Before.Length;
            }
            var caret = item.Document.CaretOffset;
            item.Document.SetEditorText(item.Change.Original, reverse.AsEnumerable().Reverse()
                .Select(edit => new SourceTextEdit(edit.Offset, edit.Before, edit.After)).ToArray());
            item.Document.CaretOffset = TranslateCaret(caret, reverse);
            item.Document.IsDirty = item.DirtyBefore;
        }
        StatusText = $"Undid {undo.Operation} in {undo.Items.Count} draft(s).";
    }

    private void ClearWorkspaceReplacementUndo()
    {
        if (_lastWorkspaceReplacement is null) return;
        _lastWorkspaceReplacement = null;
        OnPropertyChanged(nameof(HasWorkspaceReplacementUndo));
        OnPropertyChanged(nameof(UndoWorkspaceEditLabel));
    }

    private static WorkspaceReplacementReview Changed(string file) => new([], $"{file} changed or is unavailable. Review again; nothing was edited.");

    private static int TranslateCaret(int caret, IReadOnlyList<WorkspaceReplacement.Edit> edits)
    {
        var delta = 0;
        foreach (var edit in edits)
        {
            if (caret < edit.Offset) break;
            if (caret <= edit.Offset + edit.Before.Length) return edit.Offset + delta + Math.Min(caret - edit.Offset, edit.After.Length);
            delta += edit.After.Length - edit.Before.Length;
        }
        return caret + delta;
    }

    private sealed record WorkspaceReplacementUndo(string Root, long WorkspaceRequest, string Operation,
        IReadOnlyList<WorkspaceReplacementUndoItem> Items);
    private sealed record WorkspaceReplacementUndoItem(DocumentTabViewModel Document, long TextRevision, long PathRevision, string Saved,
        bool DirtyBefore, WorkspaceReplacement.Change Change);
}

internal sealed record WorkspaceReplacementBuffer(WorkspaceTextBuffer Buffer, DocumentTabViewModel Document, long TextRevision, long PathRevision)
{
    internal bool IsCurrent(DocumentTabViewModel? tab) => ReferenceEquals(Document, tab) && Document.TextRevision == TextRevision &&
        Document.SourcePathRevision == PathRevision && Document.LastSavedText == Buffer.SavedText && Document.IsDirty == Buffer.IsDirty;
}

internal sealed record WorkspaceReplacementReview(IReadOnlyList<WorkspaceReplacementFile> Files, string Message);
