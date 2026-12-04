using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal ReferenceSearch? CreateWorkspaceReferenceSearch(int caret, bool allowSourceVariable = false, bool parameterOnly = false)
    {
        if (SelectedDocument is not { } origin || SelectedRunspace is not { } runspace)
            return null;
        var canReadCommands = !runspace.IsBusy && !runspace.IsDebuggerStopped;
        if (!canReadCommands && !allowSourceVariable) return null;

        var root = CanOpenWorkspaceQuickOpen ? WorkspaceFolderPath : null;
        var revision = DefinitionWorkspaceRevision;
        var runspaceId = runspace.Session.ActiveLocalRunspaceId;
        var executionRevision = runspace.ExecutionRevision;
        var originTextRevision = origin.TextRevision;
        var originPathRevision = origin.SourcePathRevision;
        var renameSourceIntent = Interlocked.Read(ref _sourceRunIntent);
        var drafts = new Dictionary<WorkspaceSymbolBuffer, (DocumentTabViewModel Document, long Text, long Path)>(
            ReferenceEqualityComparer.Instance);
        foreach (var document in Documents)
            drafts.Add(new(document.Title, document.SourcePath, document.Text, ReferenceEquals(document, origin)),
                (document, document.TextRevision, document.SourcePathRevision));
        var openScripts = drafts.Where(entry => entry.Key.Path is not null)
            .Select(entry => new WorkspaceScriptSnapshot(entry.Key.Path!, entry.Key.Text, entry.Value.Text)).ToArray();

        (WorkspaceSources Sources, WorkspaceReferences References, string NewName, WorkspaceReplacementFile[] Files)? renamePreview = null;
        return new(BuildAsync, (result, entry, token) => OpenAsync(result.AnchorWitness, entry, token, result.IsSourceVariable),
            BuildHierarchyAsync, OpenHierarchyAsync, root is null || !canReadCommands ? null : CreateRename);

        bool IsOriginCurrent() => !_isDisposing && revision == DefinitionWorkspaceRevision &&
            ReferenceEquals(SelectedDocument, origin) && ReferenceEquals(SelectedRunspace, runspace) &&
            Documents.Contains(origin) && origin.TextRevision == originTextRevision && origin.SourcePathRevision == originPathRevision &&
            (origin.SourcePath is not { } path || _activeExplorerRelocation?.Contains(path) != true);

        bool IsCurrent() => canReadCommands && IsOriginCurrent() &&
            runspace.Session.ActiveLocalRunspaceId == runspaceId && !runspace.IsBusy && !runspace.IsDebuggerStopped &&
            runspace.ExecutionRevision == executionRevision &&
            Documents.Count == drafts.Count && drafts.All(entry =>
                Documents.Contains(entry.Value.Document) && entry.Value.Document.TextRevision == entry.Value.Text &&
                entry.Value.Document.SourcePathRevision == entry.Value.Path &&
                (entry.Key.Path is not { } path || _activeExplorerRelocation?.Contains(path) != true));

        async Task<WorkspaceReferenceRequest?> CaptureRequestAsync(CancellationToken token, bool includeManifests = false)
        {
            if (!IsCurrent()) return null;
            var catalog = await _workspaceSymbolIndex.ReadSourcesAsync(root, drafts.Keys.ToArray(), token, includeManifests);
            if (!IsCurrent() || catalog.Entries.FirstOrDefault(entry => entry.Buffer?.IsCurrent == true) is not { } source)
                return null;
            return new(root, source, caret, catalog, openScripts);
        }

        async Task<WorkspaceReferences?> BuildAsync(CancellationToken token)
        {
            var buffer = drafts.Keys.Single(draft => draft.IsCurrent);
            if (!parameterOnly)
            {
                var variable = await PowerShellScriptParseService.GetSourceVariableNavigationAsync(
                    new(buffer.Path, buffer.Path ?? buffer.Title, buffer.Text, buffer), caret, token);
                if (variable.IsVariable) return IsOriginCurrent() ? variable.References : null;
            }
            if (await CaptureRequestAsync(token) is not { } request) return null;
            var result = await runspace.Session.FindWorkspaceParameterReferencesAsync(request, token);
            if (!IsCurrent()) return null;
            if (!parameterOnly && result is null)
            {
                result = await runspace.Session.FindWorkspaceTypeReferencesAsync(request, token);
                if (!IsCurrent()) return null;
                result ??= await runspace.Session.FindWorkspaceReferencesAsync(request, token);
            }
            return IsCurrent() ? result : null;
        }

        async Task<WorkspaceCallHierarchy?> BuildHierarchyAsync(WorkspaceCallHierarchy? parent,
            WorkspaceCallGroup? follow, CancellationToken token)
        {
            if (parent is not null && (follow?.Declaration is null ||
                !await CheckHierarchyTargetAsync(parent.Declaration, token) ||
                !await CheckHierarchyTargetAsync(follow.Declaration, token) ||
                !await CheckHierarchyTargetAsync(follow.Sites[0], token)))
                return null;

            if (await CaptureRequestAsync(token) is not { } request) return null;
            if (follow?.Declaration is { } target)
            {
                if (request.Sources.Entries.FirstOrDefault(source => source == target.Source) is not { } exact)
                    return null;
                request = request with { Origin = exact, Caret = target.Offset };
            }
            var graph = await runspace.Session.GetWorkspaceCallHierarchyAsync(request, token);
            return IsCurrent() ? graph : null;
        }

        async Task<WorkspaceSymbolNavigation?> OpenHierarchyAsync(WorkspaceCallHierarchy graph,
            WorkspaceReference entry, CancellationToken token) =>
            await CheckHierarchyTargetAsync(graph.Declaration, token)
                ? await OpenAsync(graph.Declaration.Witness, entry, token) : null;

        async Task<bool> CheckHierarchyTargetAsync(WorkspaceReference entry, CancellationToken token)
        {
            if (!IsCurrent() || (entry.Witness is { } witness && !await witness.IsCurrentAsync(token)))
                return false;

            if (entry.Source.Buffer is null)
            {
                if (root is null || entry.Source.Path is not { } path ||
                    await _workspaceTextSearch.ReadSourceAsync(root, path, token) != entry.Source.Text)
                    return false;
            }
            return IsCurrent() && !token.IsCancellationRequested;
        }

        WorkspaceReplaceViewModel CreateRename(Func<bool> isDialogCurrent) =>
            new(root!, ReviewRenameAsync, ApplyRenameAsync, isDialogCurrent, WorkspaceEditMode.RenameSymbol);

        async Task<WorkspaceReplacementReview> ReviewRenameAsync(string _, string newName, bool __, bool unusedRegex,
            WorkspaceSearchPathFilter? unusedFilter, CancellationToken token)
        {
            renamePreview = null;
            if (!CanApplyRename() || await CaptureRequestAsync(token, includeManifests: true) is not { } request || !CanApplyRename())
                return StaleRename();
            var analysis = await runspace.Session.AnalyzeWorkspaceRenameAsync(request, newName, token);
            if (!CanApplyRename()) return StaleRename();
            if (analysis.References is not { } matches) return new([], analysis.Message);

            var files = new List<WorkspaceReplacementFile>();
            foreach (var group in matches.Entries.GroupBy(entry => entry.Source))
            {
                var source = group.Key;
                if (source.Path is not { } filePath) return StaleRename();
                var change = await Task.Run(() => WorkspaceReplacement.ComposeRename(source, group.ToArray(),
                    matches.Name, newName, token), token);
                if (!CanApplyRename() || change is not { Edits.Count: > 0 }) return StaleRename();
                WorkspaceReplacementBuffer? buffer = source.Buffer is { } open && drafts.TryGetValue(open, out var draft)
                    ? new(new(filePath, source.Text, draft.Document.IsDirty, draft.Document.LastSavedText), draft.Document, draft.Text, draft.Path)
                    : null;
                files.Add(new(filePath, source.DisplayPath, buffer, change, canExclude: false));
            }

            var reviewed = files.ToArray();
            renamePreview = (request.Sources, matches, newName, reviewed);
            return new(reviewed, analysis.Message);
        }

        async Task<string?> ApplyRenameAsync(IReadOnlyList<WorkspaceReplacementFile> selected, CancellationToken token)
        {
            if (root is null || renamePreview is not { } review || !review.Files.SequenceEqual(selected) ||
                !CanApplyRename() || await CaptureRequestAsync(token, includeManifests: true) is not { } current ||
                current.Sources.LimitReached || current.Sources.SkippedSources != 0 ||
                !current.Sources.Entries.SequenceEqual(review.Sources.Entries))
                return StaleRename().Message;

            foreach (var witness in review.References.Entries.Select(entry => entry.Witness).Prepend(review.References.AnchorWitness)
                .OfType<IDefinitionDiskWitness>().Distinct<IDefinitionDiskWitness>(ReferenceEqualityComparer.Instance))
            {
                if (!await witness.IsCurrentAsync(token)) return StaleRename().Message;
            }

            if (token.IsCancellationRequested || !CanApplyRename() || selected.Any(file =>
                file.Buffer is { } open && !open.IsCurrent(Documents.FirstOrDefault(tab => PathsEqual(tab.SourcePath, file.FullPath)))))
                return StaleRename().Message;

            ApplyWorkspaceDraftEdits(root, revision, "Rename Symbol", selected,
                $"Renamed {review.References.Name} to {review.NewName}");
            return null;
        }

        bool CanApplyRename() => IsCurrent() && renameSourceIntent == Interlocked.Read(ref _sourceRunIntent) &&
            !_documentFileOperationInProgress && _activeExplorerRelocation is null;

        static WorkspaceReplacementReview StaleRename() => new([], "Workspace sources changed. Nothing was renamed.");

        async Task<WorkspaceSymbolNavigation?> OpenAsync(IDefinitionDiskWitness? anchorWitness, WorkspaceReference entry,
            CancellationToken token, bool sourceOnly = false)
        {
            if (!IsNavigationCurrent() || !await VerifyAsync(anchorWitness) || !IsNavigationCurrent() ||
                (!ReferenceEquals(anchorWitness, entry.Witness) && !await VerifyAsync(entry.Witness)) ||
                !IsNavigationCurrent() || token.IsCancellationRequested)
                return null;

            if (entry.Source.Buffer is { } buffer && drafts.TryGetValue(buffer, out var draft))
            {
                var point = CaptureSourceNavigationPoint();
                draft.Document.KeepOpen();
                SelectedDocument = draft.Document;
                SetCaret(draft.Document);
                RecordSourceJump(point, draft.Document, entry.Offset);
                return new(draft.Document, entry.Offset);
            }
            if (sourceOnly || root is null || entry.Source.Path is not { } filePath || _activeExplorerRelocation?.Contains(filePath) == true)
                return null;

            DocumentTabViewModel? opened = null;
            var success = await OpenDocumentFromPathAsync(filePath, token,
                () => IsCurrent() && _activeExplorerRelocation?.Contains(filePath) != true,
                text => text == entry.Source.Text, document =>
                {
                    opened = document;
                    SetCaret(document);
                }, readToken => _workspaceTextSearch.ReadSourceAsync(root, filePath, readToken), recordSourceJump: true);
            return success && opened is not null ? new(opened, entry.Offset) : null;

            async Task<bool> VerifyAsync(IDefinitionDiskWitness? witness) =>
                witness is null || await witness.IsCurrentAsync(token);
            bool IsNavigationCurrent() => sourceOnly ? IsOriginCurrent() : IsCurrent();
            void SetCaret(DocumentTabViewModel document)
            {
                document.CaretOffset = entry.Offset;
                document.CaretLine = entry.Line;
                document.CaretColumn = entry.Column;
            }
        }
    }

    internal sealed record ReferenceSearch(Func<CancellationToken, Task<WorkspaceReferences?>> Build,
        Func<WorkspaceReferences, WorkspaceReference, CancellationToken, Task<WorkspaceSymbolNavigation?>> Open,
        Func<WorkspaceCallHierarchy?, WorkspaceCallGroup?, CancellationToken, Task<WorkspaceCallHierarchy?>> BuildHierarchy,
        Func<WorkspaceCallHierarchy, WorkspaceReference, CancellationToken, Task<WorkspaceSymbolNavigation?>> OpenHierarchy,
        Func<Func<bool>, WorkspaceReplaceViewModel>? CreateRename);
}
