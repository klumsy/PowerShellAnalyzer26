using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IPowerShellSession : IAsyncDisposable
{
    Guid? ActiveLocalRunspaceId => null;

    string Name { get; }

    Task<ChannelReader<SessionEvent>> ExecuteAsync(
        ExecutionRequest request,
        CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);

    Task<bool> TryStopExecutionAsync(Guid executionId, CancellationToken cancellationToken = default) => Task.FromResult(false);

    bool TryReplyToHostPrompt(Guid requestId, HostPromptResponse response) => false;

    Task<bool> TryCancelHostPromptAsync(Guid requestId) => Task.FromResult(false);

    Task<IReadOnlyList<ParseIssue>> ParseAsync(string scriptText, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CompletionItem>> CompleteAsync(
        string scriptText,
        int cursorIndex,
        CancellationToken cancellationToken = default);

    ResultVariableContext? CaptureResultVariableContext() => null;
    Task<ResultSnapshot?> CaptureResultSnapshotAsync(IReadOnlyList<object?> outputs, int total,
        CancellationToken cancellationToken = default) =>
        Task.Run<ResultSnapshot?>(() => ResultSnapshotProjection.Capture(outputs, total, cancellationToken), cancellationToken);
    Task<ResultVariableAssignment> TryStoreResultVariableAsync(ResultVariableContext context, string name, object? value,
        CancellationToken cancellationToken = default) => Task.FromResult(ResultVariableAssignment.Unavailable);

    Task<IReadOnlyList<CompletionItem>> CompleteEditorAsync(
        string scriptText,
        int cursorIndex,
        CancellationToken cancellationToken = default) =>
        CompleteAsync(scriptText, cursorIndex, cancellationToken);

    Task<IReadOnlyList<CompletionItem>> CompleteEditorAsync(
        WorkspaceCompletionRequest request, CancellationToken cancellationToken = default) =>
        CompleteEditorAsync(request.Caller.Text, request.CaretOffset, cancellationToken);

    Task<IReadOnlyList<CompletionItem>> CompleteDraftIndexAsync(
        string text, int caret, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CompletionItem>>([]);

    Task<AliasExpansion?> GetAliasExpansionAsync(
        string scriptText, int caretOffset, CancellationToken cancellationToken = default);

    Task<string?> GetEditorCommandSynopsisAsync(
        string scriptText, int hoverOffset, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);

    Task<BufferDefinitionLocation?> GetBufferDefinitionAsync(string scriptText, int caretOffset,
        DotSourcedDefinitionRequest? workspace = null, CancellationToken cancellationToken = default) =>
        Task.FromResult<BufferDefinitionLocation?>(null);

    Task<HelpContent?> GetSourceHelpAsync(SourceHelpRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult<HelpContent?>(null);

    Task<SourceTypeDefinitionResult> GetSourceTypeDefinitionAsync(string scriptText, int caretOffset,
        WorkspaceCompletionRequest? workspace = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new SourceTypeDefinitionResult(false));

    Task<DotSourcedDefinitionLocation?> GetDotSourcedDefinitionAsync(
        DotSourcedDefinitionRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult<DotSourcedDefinitionLocation?>(null);

    Task<LoadedDefinitionLocation?> GetLoadedDefinitionAsync(string scriptText, int caretOffset,
        CancellationToken cancellationToken = default) => Task.FromResult<LoadedDefinitionLocation?>(null);

    Task<WorkspaceModuleDefinitionLocation?> GetWorkspaceModuleDefinitionAsync(
        WorkspaceCompletionRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult<WorkspaceModuleDefinitionLocation?>(null);

    Task<WorkspaceScriptDefinitionLocation?> GetWorkspaceScriptDefinitionAsync(
        WorkspaceCompletionRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult<WorkspaceScriptDefinitionLocation?>(null);

    Task<WorkspaceReferences?> FindWorkspaceReferencesAsync(WorkspaceReferenceRequest request,
        CancellationToken cancellationToken = default) => Task.FromResult<WorkspaceReferences?>(null);

    Task<WorkspaceReferences?> FindWorkspaceParameterReferencesAsync(WorkspaceReferenceRequest request,
        CancellationToken cancellationToken = default) => Task.FromResult<WorkspaceReferences?>(null);

    Task<WorkspaceReferences?> FindWorkspaceTypeReferencesAsync(WorkspaceReferenceRequest request,
        CancellationToken cancellationToken = default) => Task.FromResult<WorkspaceReferences?>(null);

    Task<WorkspaceCallHierarchy?> GetWorkspaceCallHierarchyAsync(WorkspaceReferenceRequest request,
        CancellationToken cancellationToken = default) => Task.FromResult<WorkspaceCallHierarchy?>(null);

    Task<WorkspaceRenameAnalysis> AnalyzeWorkspaceRenameAsync(WorkspaceReferenceRequest request, string newName,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new WorkspaceRenameAnalysis(null, "This runspace does not support verified symbol rename."));

    Task<CommandSignatureHelp?> GetCommandSignatureHelpAsync(
        string scriptText, int cursorIndex, CancellationToken cancellationToken = default) =>
        Task.FromResult<CommandSignatureHelp?>(null);

    Task<CommandSignatureHelp?> GetEditorCommandSignatureHelpAsync(
        string scriptText, int cursorIndex, CancellationToken cancellationToken = default) =>
        GetCommandSignatureHelpAsync(scriptText, cursorIndex, cancellationToken);

    Task<CommandSignatureHelp?> GetEditorCommandSignatureHelpAsync(
        WorkspaceSignatureHelpRequest request, CancellationToken cancellationToken = default) =>
        GetEditorCommandSignatureHelpAsync(request.Caller.Text, request.CaretOffset, cancellationToken);

    Task<CommandSignatureHelp?> GetPausedCommandSignatureHelpAsync(
        DebugStopInfo stop, string scriptText, int cursorIndex, CancellationToken cancellationToken = default) =>
        Task.FromResult<CommandSignatureHelp?>(null);

    Task<CommandSignatureHelp?> GetPausedCallerSignatureHelpAsync(DebugStopInfo stop, DebugCallStackFrameInfo frame,
        string scriptText, int cursorIndex, bool openingOnly, CancellationToken cancellationToken = default) =>
        Task.FromResult<CommandSignatureHelp?>(null);

    // Passive help only at the exact opening parenthesis of a supported method invocation.
    Task<CommandSignatureHelp?> GetMethodOpeningSignatureHelpAsync(
        string scriptText, int cursorIndex, DebugStopInfo? stop, CancellationToken cancellationToken = default) =>
        Task.FromResult<CommandSignatureHelp?>(null);

    Task<CommandSignatureHelp?> GetEditorMethodOpeningSignatureHelpAsync(
        string scriptText, int cursorIndex, CancellationToken cancellationToken = default) =>
        GetMethodOpeningSignatureHelpAsync(scriptText, cursorIndex, stop: null, cancellationToken);

    Task<CommandSignatureHelp?> GetEditorMethodOpeningSignatureHelpAsync(
        WorkspaceSignatureHelpRequest request, CancellationToken cancellationToken = default) =>
        GetEditorMethodOpeningSignatureHelpAsync(request.Caller.Text, request.CaretOffset, cancellationToken);

    // Uses the engine's stopped frame, not a selected caller. The stop must be the
    // original snapshot from DebuggerStoppedEvent; expired stops return no candidates.
    Task<IReadOnlyList<CompletionItem>> CompletePausedDebuggerAsync(
        DebugStopInfo stop,
        string scriptText,
        int cursorIndex,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CompletionItem>> CompletePausedEditorAsync(DebugStopInfo stop, string sourcePath,
        string editorText, int caretOffset, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CompletionItem>>([]);

    Task<IReadOnlyList<CompletionItem>> CompletePausedCallerAsync(DebugStopInfo stop, DebugCallStackFrameInfo frame,
        string text, int caretOffset, string? sourcePath = null, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CompletionItem>>([]);

    Task<IReadOnlyList<CompletionItem>> CompletePausedWatchAsync(DebugStopInfo stop, int frameIndex, string draft,
        int caret, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<CompletionItem>>([]);

    Task<DebuggerLocalEditResult> SetDebuggerLocalValueAsync(DebugStopInfo stop, int frameIndex,
        DebugVariableInfo local, string text, CancellationToken cancellationToken = default) =>
        Task.FromResult(new DebuggerLocalEditResult(false, "This session cannot edit debugger locals."));

    Task<InspectorCollectionEditDraft?> OpenDebuggerLocalCollectionAsync(DebugStopInfo stop, int frameIndex,
        DebugVariableInfo local, CancellationToken cancellationToken = default) =>
        Task.FromResult<InspectorCollectionEditDraft?>(null);

    Task<DebuggerLocalEditResult> ApplyDebuggerLocalCollectionAsync(InspectorCollectionEditDraft draft,
        InspectorCollectionEditSubmission submission, CancellationToken cancellationToken = default) =>
        Task.FromResult(new DebuggerLocalEditResult(false, "This session cannot edit debugger locals."));

    void DiscardDebuggerLocalCollection(InspectorCollectionEditDraft draft) { }

    Task<HelpContent> GetHelpAsync(string commandName, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<HelpTopic>> ListHelpTopicsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<HelpTopic>>(PowerShellConceptTopics.Suggested);

    Task<IReadOnlyList<ProviderEntry>> GetDrivesAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ProviderEntry>> GetChildrenAsync(string path, CancellationToken cancellationToken = default);

    ProviderLocationContext? CaptureProviderLocationContext() => null;

    Task<ProviderPathResolution> TryResolveProviderPathAsync(ProviderLocationContext context, string literalPath,
        CancellationToken cancellationToken = default) => Task.FromResult(ProviderPathResolution.Unavailable);

    Task<ProviderLocationChange> TrySetProviderLocationAsync(ProviderLocationContext context, string literalPath,
        CancellationToken cancellationToken = default) => Task.FromResult(ProviderLocationChange.Unavailable);

    Task<string?> TryGetFileSystemLocationAsync(ProviderLocationContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);

    Task<ProviderValueCapture> TryCaptureProviderValueAsync(ProviderLocationContext context, string literalPath,
        CancellationToken cancellationToken = default) => Task.FromResult(ProviderValueCapture.Unsupported);

    Task<string> GetPromptTextAsync(CancellationToken cancellationToken = default);

    Task<BreakpointInfo?> ToggleLineBreakpointAsync(
        string sourcePath,
        int line,
        int column = 0,
        CancellationToken cancellationToken = default);

    Task<BreakpointInfo> AddLineBreakpointAsync(
        string sourcePath, int line, CancellationToken cancellationToken = default, bool deferBinding = false);

    // Editor toggles address either idle (null) or one exact local debugger stop.
    // Sessions without exact admission must not fall back to the general breakpoint APIs.
    Task<BreakpointInfo?> TryAddEditorLineBreakpointAsync(string sourcePath, int line, long? expectedStopId,
        bool deferBinding = false, CancellationToken cancellationToken = default) => Task.FromResult<BreakpointInfo?>(null);

    Task<bool> TryRemoveEditorLineBreakpointAsync(int breakpointId, long? expectedStopId,
        CancellationToken cancellationToken = default) => Task.FromResult(false);

    Task<BreakpointInfo?> TryAddConfiguredLineBreakpointAsync(string sourcePath, int line, EditorLineBreakpointRule rule,
        BreakpointEditContext context, bool deferBinding = false, IReadOnlyList<BreakpointInfo>? displaced = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<BreakpointInfo?>(null);

    Task<StatementBreakpointPosition?> ResolveStatementBreakpointAsync(string source, int line, int caretOffset,
        CancellationToken cancellationToken = default) => Task.FromResult<StatementBreakpointPosition?>(null);

    Task<bool> TryEditConfiguredLineBreakpointAsync(BreakpointInfo expected, EditorLineBreakpointRule rule,
        BreakpointEditContext context, CancellationToken cancellationToken = default) => Task.FromResult(false);

    Task<BreakpointInfo> AddNamedBreakpointAsync(
        BreakpointKind kind,
        string target,
        VariableBreakpointAccess access = VariableBreakpointAccess.Write,
        string? sourcePath = null,
        CancellationToken cancellationToken = default) =>
        Task.FromException<BreakpointInfo>(new NotSupportedException("This session does not support named breakpoints."));

    Task<BreakpointInfo> RestoreWorkspaceBreakpointAsync(
        SavedWorkspaceBreakpoint definition, int? boundLine = null, CancellationToken cancellationToken = default) =>
        Task.FromException<BreakpointInfo>(new NotSupportedException("This session does not support workspace breakpoint restoration."));

    Task UpdateWorkspaceLineBindingsAsync(string sourcePath, IReadOnlyList<LineBreakpointTarget> targets,
        CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException("This session does not support source breakpoint rebinding."));

    IReadOnlyList<BreakpointInfo> GetBreakpointSnapshot();

    Task<IReadOnlyList<BreakpointInfo>?> TryCaptureIdleBreakpointSnapshotAsync(BreakpointEditContext context,
        CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BreakpointInfo>?>(null);

    Task<BreakpointSetExport?> TryExportBreakpointSetAsync(string? workspace, IReadOnlyList<BreakpointSetExportTarget> targets,
        BreakpointEditContext context, CancellationToken cancellationToken) => Task.FromResult<BreakpointSetExport?>(null);

    Task<IReadOnlyList<BreakpointSetReviewRow>?> TryReviewBreakpointSetAsync(string? workspace,
        IReadOnlyList<PortableBreakpointEntry> entries, BreakpointEditContext context, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<BreakpointSetReviewRow>?>(null);

    Task<IReadOnlyList<ImportedBreakpoint>?> TryImportBreakpointSetAsync(string? workspace,
        IReadOnlyList<PortableBreakpointEntry> entries, BreakpointEditContext context, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ImportedBreakpoint>?>(null);

    bool WorkspaceBreakpointsMuted => false;

    // Returns false when the session cannot reserve an idle runspace at submission.
    Task<bool> TrySetWorkspaceBreakpointsMutedAsync(bool muted, CancellationToken cancellationToken = default) =>
        Task.FromResult(false);

    Task<bool> SetBreakpointEnabledAsync(int breakpointId, bool enabled, CancellationToken cancellationToken = default);

    Task<bool> SetLineBreakpointConditionAsync(int breakpointId, string? condition, CancellationToken cancellationToken = default);

    Task<bool> SetLineBreakpointPolicyAsync(int breakpointId, string? condition, BreakpointHitFilter? hitFilter,
        CancellationToken cancellationToken = default) => hitFilter is null
        ? SetLineBreakpointConditionAsync(breakpointId, condition, cancellationToken)
        : Task.FromException<bool>(new NotSupportedException("This session does not support a breakpoint hit filter."));

    Task<bool> SetLineBreakpointTracepointAsync(
        int breakpointId, TracepointInfo? tracepoint, CancellationToken cancellationToken = default) =>
        Task.FromException<bool>(new NotSupportedException("This session does not support tracepoints."));

    BreakpointEditContext? CaptureBreakpointEditContext(long? expectedStopId) => null;

    Task<bool> TrySetBreakpointEnabledAsync(int breakpointId, bool enabled, BreakpointEditContext context,
        CancellationToken cancellationToken = default) => Task.FromResult(false);

    Task<bool> TryRemoveBreakpointAsync(int breakpointId, BreakpointEditContext context,
        CancellationToken cancellationToken = default) => Task.FromResult(false);

    Task<BreakpointBatchResult?> TryChangeBreakpointsAsync(IReadOnlyList<BreakpointInfo> expected,
        BreakpointBatchChange change, BreakpointEditContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult<BreakpointBatchResult?>(null);

    Task<BreakpointInfo?> TryAddNamedBreakpointAsync(BreakpointKind kind, string target, VariableBreakpointAccess access,
        string? sourcePath, BreakpointEditContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult<BreakpointInfo?>(null);

    Task<bool> TryRebindWorkspaceLineBreakpointAsync(int breakpointId, string sourcePath, int line, BreakpointEditContext context,
        CancellationToken cancellationToken = default, int? column = null) => Task.FromResult(false);

    Task<IReadOnlyList<int>?> TryRelocateWorkspaceBreakpointsAsync(IReadOnlyList<WorkspaceBreakpointRelocation> relocations,
        BreakpointEditContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<int>?>(null);

    Task<bool> TrySetLineBreakpointPolicyAsync(int breakpointId, string? condition, BreakpointHitFilter? hitFilter,
        BreakpointEditContext context, CancellationToken cancellationToken = default) => Task.FromResult(false);

    Task<bool> TrySetNamedBreakpointPolicyAsync(BreakpointInfo expected, string? condition, BreakpointHitFilter? hitFilter,
        BreakpointEditContext context, CancellationToken cancellationToken = default) => Task.FromResult(false);

    Task<bool> TrySetLineBreakpointTracepointAsync(int breakpointId, TracepointInfo? tracepoint,
        BreakpointEditContext context, CancellationToken cancellationToken = default) => Task.FromResult(false);

    Task<bool> RemoveBreakpointAsync(int breakpointId, CancellationToken cancellationToken = default);

    Task<bool> RequestDebuggerPauseAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);

    Task<bool> TryStopDebugLaunchAsync(Guid launchId, CancellationToken cancellationToken = default) => Task.FromResult(false);

    Task<RunToCursorResult> RunToCursorAsync(RunToCursorRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(RunToCursorResult.StopChanged);

    Task ResumeDebuggerAsync(DebugResumeActionKind action, CancellationToken cancellationToken = default);

    async Task<bool> TryResumeDebuggerAsync(
        DebugResumeActionKind action, long expectedStopId, CancellationToken cancellationToken = default)
    {
        if (expectedStopId != 0)
        {
            return false;
        }

        await ResumeDebuggerAsync(action, cancellationToken).ConfigureAwait(false);
        return true;
    }

    Task DetachDebuggerAsync(DebugStopInfo stop, CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException("This session does not support detaching a debugger."));

    async Task<bool> TryDetachDebuggerAsync(DebugStopInfo stop, CancellationToken cancellationToken = default)
    {
        if (stop.StopId != 0)
        {
            return false;
        }

        await DetachDebuggerAsync(stop, cancellationToken).ConfigureAwait(false);
        return true;
    }

    Task<ExecutionSummary> ExecuteDebuggerCommandAsync(
        string commandText,
        int frameIndex = 0,
        CancellationToken cancellationToken = default);

    // A started command publishes its transcript boundaries on the execution event stream.
    Task<bool> TryExecuteDebuggerCommandAsync(DebuggerConsoleRequest request,
        CancellationToken cancellationToken = default) => Task.FromResult(false);

    Task<bool> TryInterruptDebuggerConsoleCommandAsync(long stopId, Guid submissionId) => Task.FromResult(false);

    Task<DebuggerWatchResult> EvaluatePausedWatchAsync(
        string expression,
        int frameIndex,
        DebuggerWatchEvaluationMode mode,
        CancellationToken cancellationToken = default);

    // Null means the requested stop could not admit or start the evaluation.
    async Task<DebuggerWatchResult?> TryEvaluatePausedWatchAsync(
        long expectedStopId, string expression, int frameIndex, DebuggerWatchEvaluationMode mode,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return expectedStopId == 0
            ? await EvaluatePausedWatchAsync(expression, frameIndex, mode, cancellationToken).ConfigureAwait(false)
            : null;
    }

    Task<ExecutionSummary> ExecuteWatchExpressionAsync(
        string expression,
        CancellationToken cancellationToken = default);

    bool SupportsPausedWatchInterruption => false;

    Task<DebuggerWatchResult?> TryEvaluateInterruptibleWatchAsync(long stopId, string expression, int frameIndex,
        Guid evaluationId, CancellationToken cancellationToken = default) => Task.FromResult<DebuggerWatchResult?>(null);

    Task<bool> TryInterruptPausedWatchAsync(long stopId, Guid evaluationId) => Task.FromResult(false);

    Task<ObjectInspectionSnapshot?> InspectObjectAsync(object target, bool previewOnly, DebugStopInfo? debuggerStop, int debuggerFrame,
        CancellationToken cancellationToken = default, bool evaluateDeferred = false);

    Task<CapturedPropertyComparison.Pair?> CompareStoredOutputsAsync(string baselineLabel, object? baseline,
        string currentLabel, object? current, CancellationToken cancellationToken = default) =>
        Task.FromResult<CapturedPropertyComparison.Pair?>(null);

    Task<ResultPropertyReview?> OpenResultPropertyReviewAsync(IReadOnlyList<ResultTableRow> rows,
        CancellationToken cancellationToken = default) => Task.FromResult<ResultPropertyReview?>(null);

    Task<ResultPropertyApplyResult> ApplyResultPropertyReviewAsync(ResultPropertyReview review, ResultSharedProperty property,
        string literal, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ResultPropertyApplyResult([], "This session cannot edit selected outputs.", IsRetired: true));

    void DiscardResultPropertyReview(ResultPropertyReview review) { }

    // Returns null if the capture or its owning execution context can no longer be used.
    Task<ObjectInspectionSnapshot?> ReadInspectorPropertyAsync(object target, ObjectInspectionSnapshot snapshot, string propertyName,
        DebugStopInfo? debuggerStop, int debuggerFrame, CancellationToken cancellationToken = default) =>
        Task.FromResult<ObjectInspectionSnapshot?>(null);

    Task<ObjectInspectionSnapshot?> InspectDebuggerLocalAsync(DebugStopInfo stop, int frame, DebugVariableInfo local,
        CancellationToken cancellationToken = default, bool evaluateDeferred = false) => local.RawValue is { } target
            ? InspectObjectAsync(target, previewOnly: false, stop, frame, cancellationToken, evaluateDeferred)
            : Task.FromResult<ObjectInspectionSnapshot?>(null);

    Task<InspectorNestedNoteDraft?> OpenInspectorNestedNoteEditAsync(object target, ObjectInspectionSnapshot snapshot,
        string path, CancellationToken cancellationToken = default) => Task.FromResult<InspectorNestedNoteDraft?>(null);

    Task<InspectorNestedNoteEditResult> ApplyInspectorNestedNoteEditAsync(InspectorNestedNoteDraft draft, string text,
        CancellationToken cancellationToken = default) => Task.FromResult(new InspectorNestedNoteEditResult(null, "This session cannot edit nested notes."));

    void DiscardInspectorNestedNoteEdit(InspectorNestedNoteDraft draft) { }

    Task<InspectorCollectionEditDraft?> OpenInspectorCollectionEditAsync(object target, ObjectInspectionSnapshot snapshot,
        string propertyName, CancellationToken cancellationToken = default) =>
        Task.FromResult<InspectorCollectionEditDraft?>(null);

    Task<InspectorCollectionEditDraft?> OpenInspectorNestedCollectionEditAsync(object target, ObjectInspectionSnapshot snapshot,
        string path, CancellationToken cancellationToken = default) => Task.FromResult<InspectorCollectionEditDraft?>(null);

    Task<InspectorCollectionEditDraft?> OpenResultCollectionEditAsync(object output, ObjectInspectionSnapshot snapshot,
        string path, object container, object expectedValue, CancellationToken cancellationToken = default) =>
        Task.FromResult<InspectorCollectionEditDraft?>(null);

    Task<InspectorCollectionEditResult> ApplyInspectorCollectionEditAsync(InspectorCollectionEditDraft draft,
        IReadOnlyList<string?> items, CancellationToken cancellationToken = default) =>
        Task.FromResult(new InspectorCollectionEditResult(null, "This runspace cannot edit the collection."));

    Task<InspectorCollectionEditResult> ApplyInspectorDictionaryEditAsync(InspectorCollectionEditDraft draft,
        IReadOnlyList<InspectorDictionaryEntryEdit> entries, CancellationToken cancellationToken = default) =>
        Task.FromResult(new InspectorCollectionEditResult(null, "This runspace cannot edit dictionary keys."));

    Task<InspectorCollectionEditResult> ApplyInspectorMixedArrayEditAsync(InspectorCollectionEditDraft draft,
        IReadOnlyList<InspectorArrayEntryEdit> entries, CancellationToken cancellationToken = default) =>
        Task.FromResult(new InspectorCollectionEditResult(null, "This runspace cannot edit mixed array items."));

    void DiscardInspectorCollectionEdit(InspectorCollectionEditDraft draft) { }

    Task<InspectorStoredEdit?> SetCapturedInspectorNoteAsync(object target, ObjectInspectionSnapshot snapshot,
        string propertyName, object? value, CancellationToken cancellationToken = default) =>
        Task.FromException<InspectorStoredEdit?>(new InvalidOperationException("This session cannot verify stored property edits."));

    Task UndoCapturedInspectorNoteAsync(InspectorStoredEdit edit, CancellationToken cancellationToken = default) =>
        Task.FromException(new InvalidOperationException("This session cannot undo stored property edits."));

    Task SetInspectablePropertyAsync(object target, string propertyName, object? value,
        CancellationToken cancellationToken = default, DebugStopInfo? debuggerStop = null, int debuggerFrame = 0);
}
