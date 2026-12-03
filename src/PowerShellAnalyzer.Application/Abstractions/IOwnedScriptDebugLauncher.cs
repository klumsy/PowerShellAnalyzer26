using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IOwnedScriptDebugLauncher
{
    Task<IOwnedScriptDebugInvocation> LaunchAsync(string sourcePath, string expectedSource,
        IReadOnlyList<OwnedScriptBreakpoint> breakpoints, CancellationToken ownerCancellation);

    Task<IOwnedScriptDebugInvocation> LaunchAsync(string sourcePath, string expectedSource,
        IReadOnlyList<OwnedScriptBreakpoint> breakpoints, ScriptLaunchOptions? options, CancellationToken ownerCancellation,
        bool breakOnErrors = false) =>
        throw new NotSupportedException("This debugger launcher does not support configured launches.");
}

public interface IOwnedScriptDebugInvocation : IAsyncDisposable
{
    ChannelReader<SessionEvent> Events { get; }

    Task<bool> TryResumeAsync(long stopId, DebugResumeActionKind action);

    Task<RunToCursorResult> RunToCursorAsync(long stopId, int frameIndex, RunToCursorPosition position,
        CancellationToken cancellationToken) => Task.FromResult(RunToCursorResult.StopChanged);

    Task<OwnedDebuggerSourceCapture?> ReadCapturedSourceAsync(long stopId, int frameIndex, CancellationToken cancellationToken) =>
        Task.FromResult<OwnedDebuggerSourceCapture?>(null);

    Task<bool> TryPauseAsync() => Task.FromResult(false);

    Task<bool> TryStopRunningAsync() => Task.FromResult(false);

    Task<bool> TryDetachAsync(long? stopId);

    // Null means the exact stop or frame is unavailable. Only bounded captured text crosses the private boundary.
    Task<OwnedDebuggerWatchValue?> TryReadWatchAsync(long stopId, int frameIndex, string expression,
        DebuggerWatchEvaluationMode mode, CancellationToken cancellationToken, Guid evaluationId = default) =>
        Task.FromResult<OwnedDebuggerWatchValue?>(null);

    Task<bool> TryInterruptWatchAsync(long stopId, Guid evaluationId) => Task.FromResult(false);

    Task<DebuggerLocalEditResult> SetLocalValueAsync(long stopId, int frameIndex, DebugVariableInfo local,
        string literal, CancellationToken cancellationToken) =>
        Task.FromResult(new DebuggerLocalEditResult(false, "This debugger does not support editing locals."));

    Task<InspectorCollectionEditDraft?> OpenLocalCollectionAsync(long stopId, int frameIndex, DebugVariableInfo local,
        CancellationToken cancellationToken) => Task.FromResult<InspectorCollectionEditDraft?>(null);

    Task<DebuggerLocalEditResult> ApplyLocalCollectionAsync(InspectorCollectionEditDraft draft,
        InspectorCollectionEditSubmission submission, CancellationToken cancellationToken) =>
        Task.FromResult(new DebuggerLocalEditResult(false, "This debugger does not support editing collections."));

    void DiscardLocalCollection(InspectorCollectionEditDraft draft) { }

    Task<InspectorNestedNoteDraft?> OpenLocalNoteAsync(long stopId, int frameIndex, DebugVariableInfo local,
        DebugCapturedLocalMember member, CancellationToken cancellationToken) => Task.FromResult<InspectorNestedNoteDraft?>(null);

    Task<DebuggerLocalEditResult> ApplyLocalNoteAsync(InspectorNestedNoteDraft draft, string literal,
        CancellationToken cancellationToken) =>
        Task.FromResult(new DebuggerLocalEditResult(false, "This debugger does not support editing local properties."));

    void DiscardLocalNote(InspectorNestedNoteDraft draft) { }

    // A started evaluation reports its transcript and terminal boundary on Events.
    Task<bool> TryEvaluateConsoleAsync(DebuggerConsoleRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(false);

    Task<bool> TryInterruptConsoleAsync(long stopId, Guid submissionId) => Task.FromResult(false);

    Task<IReadOnlyList<CompletionItem>> CompleteConsoleAsync(long stopId, int frameIndex, string draft,
        int caret, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<CompletionItem>>([]);

    Task<IReadOnlyList<CompletionItem>> CompleteWatchAsync(long stopId, int frameIndex, string draft,
        int caret, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<CompletionItem>>([]);

    Task<CommandSignatureHelp?> GetConsoleSignatureAsync(long stopId, int frameIndex, string draft,
        int caret, CancellationToken cancellationToken) => Task.FromResult<CommandSignatureHelp?>(null);

    bool TryReplyToHostPrompt(Guid requestId, HostPromptResponse response) => false;

    Task<bool> TryCancelHostPromptAsync(Guid requestId) => Task.FromResult(false);
}
