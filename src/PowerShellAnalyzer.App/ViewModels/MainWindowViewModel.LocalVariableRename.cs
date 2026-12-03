using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal WorkspaceReplaceViewModel? CreateLocalVariableRename(int caret, Func<bool> isDialogCurrent,
        Func<DocumentTabViewModel, WorkspaceReplacement.Change, bool> applyEditorChange)
    {
        if (SelectedDocument is not { } draft) return null;
        var root = WorkspaceFolderPath;
        var workspaceRequest = Volatile.Read(ref _workspaceOpenRequest);
        var executionIntent = Interlocked.Read(ref _sourceRunIntent);
        var path = draft.SourcePath ?? draft.Title;
        var buffer = new WorkspaceReplacementBuffer(new(path, draft.Text, draft.IsDirty, draft.LastSavedText),
            draft, draft.TextRevision, draft.SourcePathRevision);
        var source = new WorkspaceSource(draft.SourcePath, path, draft.Text, new(draft.Title, draft.SourcePath, draft.Text, true));
        var runspace = SelectedRunspace;
        (WorkspaceReplacementFile File, string OldName, string NewName)? preview = null;
        return new(path, ReviewAsync, ApplyAsync, isDialogCurrent, WorkspaceEditMode.RenameLocalVariable);

        bool CanEdit() => !_isDisposing && isDialogCurrent() && Documents.Contains(draft) && buffer.IsCurrent(SelectedDocument) &&
            ReferenceEquals(runspace, SelectedRunspace) && executionIntent == Interlocked.Read(ref _sourceRunIntent) &&
            root == WorkspaceFolderPath && workspaceRequest == Volatile.Read(ref _workspaceOpenRequest) &&
            !_documentFileOperationInProgress && _activeExplorerRelocation is null;

        async Task<WorkspaceReplacementReview> ReviewAsync(string _, string name, bool __, bool unusedRegex,
            WorkspaceSearchPathFilter? unusedFilter, CancellationToken token)
        {
            preview = null;
            if (!CanEdit()) return Stale();
            var analysis = await PowerShellScriptParseService.AnalyzeSourceVariableRenameAsync(source, caret, name, token);
            if (!CanEdit()) return Stale();
            if (analysis.References is not { } matches) return new([], analysis.Message);
            var change = await Task.Run(() => WorkspaceReplacement.ComposeRename(source, matches.Entries, matches.Name, name, token), token);
            token.ThrowIfCancellationRequested();
            if (!CanEdit() || change is not { Edits.Count: > 0 }) return Stale();

            var file = new WorkspaceReplacementFile(path, draft.Title, buffer, change, canExclude: false);
            preview = (file, matches.Name, name);
            return new([file], analysis.Message);
        }

        Task<string?> ApplyAsync(IReadOnlyList<WorkspaceReplacementFile> selected, CancellationToken token)
        {
            if (token.IsCancellationRequested || !CanEdit() || preview is not { } reviewed ||
                selected.Count != 1 || !ReferenceEquals(selected[0], reviewed.File))
                return Task.FromResult<string?>(Stale().Message);

            var beforeCaret = draft.CaretOffset;
            var savedText = draft.LastSavedText;
            var wasDirty = draft.IsDirty;
            var change = reviewed.File.Change;
            if (!applyEditorChange(draft, change))
                return Task.FromResult<string?>(Stale().Message);
            draft.CaretOffset = TranslateCaret(beforeCaret, change.Edits);
            RecordWorkspaceDraftEdits(root, workspaceRequest, "Rename Local Variable",
                [new(draft, draft.TextRevision, draft.SourcePathRevision, savedText, wasDirty, change)],
                $"Renamed ${reviewed.OldName} to ${reviewed.NewName}");
            return Task.FromResult<string?>(null);
        }

        static WorkspaceReplacementReview Stale() => new([], "The active draft or workspace changed. Nothing was renamed.");
    }
}
