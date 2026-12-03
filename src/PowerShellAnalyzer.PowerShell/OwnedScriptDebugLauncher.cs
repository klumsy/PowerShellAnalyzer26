using System.Threading.Channels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed class OwnedScriptDebugLauncher(IObjectInspectionService objectInspection) : IOwnedScriptDebugLauncher
{
    public Task<IOwnedScriptDebugInvocation> LaunchAsync(string sourcePath, string expectedSource,
        IReadOnlyList<OwnedScriptBreakpoint> breakpoints, CancellationToken ownerCancellation) =>
        LaunchAsync(sourcePath, expectedSource, breakpoints, null, ownerCancellation);

    public Task<IOwnedScriptDebugInvocation> LaunchAsync(string sourcePath, string expectedSource,
        IReadOnlyList<OwnedScriptBreakpoint> breakpoints, ScriptLaunchOptions? options, CancellationToken ownerCancellation,
        bool breakOnErrors = false)
    {
        var frozenBreakpoints = breakpoints.ToArray();
        return Task.Run<IOwnedScriptDebugInvocation>(async () =>
        {
            ownerCancellation.ThrowIfCancellationRequested();
            var session = new PowerShellSession("Owned script", objectInspection);
            try
            {
                var invocation = session.PrepareOwnedDebugInvocation(sourcePath, expectedSource, frozenBreakpoints, options, breakOnErrors);
                var lease = invocation is null ? null : session.TryAcquireOwnedDebugLease(invocation, invocation.Identity);
                if (lease is null)
                {
                    throw new InvalidOperationException("The private runspace could not reserve the debugger invocation.");
                }

                var events = await session.ExecuteOwnedDebugInvocationAsync(lease.Invocation, ownerCancellation).ConfigureAwait(false);
                return new Handle(session, lease, events);
            }
            catch
            {
                await session.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }, ownerCancellation);
    }

    private sealed class Handle(
        PowerShellSession session, PowerShellSession.OwnedDebugLease lease, ChannelReader<SessionEvent> events)
        : IOwnedScriptDebugInvocation
    {
        public ChannelReader<SessionEvent> Events => events;

        public Task<bool> TryResumeAsync(long stopId, DebugResumeActionKind action) =>
            Task.Run(() => lease.TryResume(stopId, action));

        public Task<RunToCursorResult> RunToCursorAsync(long stopId, int frameIndex, RunToCursorPosition position,
            CancellationToken cancellationToken) => session.RunToOwnedCursorAsync(lease, stopId, frameIndex, position, cancellationToken);

        public Task<OwnedDebuggerSourceCapture?> ReadCapturedSourceAsync(long stopId, int frameIndex, CancellationToken cancellationToken) =>
            Task.Run(() => session.ReadOwnedCapturedSource(lease, stopId, frameIndex, cancellationToken), cancellationToken);

        public Task<bool> TryPauseAsync() => lease.TryPauseAsync();

        public Task<bool> TryStopRunningAsync() => lease.TryStopRunningAsync();

        public Task<bool> TryDetachAsync(long? stopId) => Task.Run(() => lease.TryDetach(stopId));

        public Task<OwnedDebuggerWatchValue?> TryReadWatchAsync(long stopId, int frameIndex, string expression,
            DebuggerWatchEvaluationMode mode, CancellationToken cancellationToken, Guid evaluationId = default) =>
            lease.TryReadWatchAsync(stopId, frameIndex, expression, mode, cancellationToken, evaluationId);

        public Task<bool> TryInterruptWatchAsync(long stopId, Guid evaluationId) => lease.TryInterruptWatchAsync(stopId, evaluationId);

        public Task<DebuggerLocalEditResult> SetLocalValueAsync(long stopId, int frameIndex, DebugVariableInfo local,
            string literal, CancellationToken cancellationToken) =>
            session.SetOwnedLocalValueAsync(lease, stopId, frameIndex, local, literal, cancellationToken);

        public Task<InspectorCollectionEditDraft?> OpenLocalCollectionAsync(long stopId, int frameIndex, DebugVariableInfo local,
            CancellationToken cancellationToken) => session.OpenOwnedLocalCollectionAsync(lease, stopId, frameIndex, local, cancellationToken);

        public Task<DebuggerLocalEditResult> ApplyLocalCollectionAsync(InspectorCollectionEditDraft draft,
            InspectorCollectionEditSubmission submission, CancellationToken cancellationToken) =>
            session.ApplyOwnedLocalCollectionAsync(lease, draft, submission, cancellationToken);

        public void DiscardLocalCollection(InspectorCollectionEditDraft draft) => session.DiscardOwnedLocalCollection(lease, draft);

        public Task<InspectorNestedNoteDraft?> OpenLocalNoteAsync(long stopId, int frameIndex, DebugVariableInfo local,
            DebugCapturedLocalMember member, CancellationToken cancellationToken) =>
            session.OpenOwnedLocalNoteAsync(lease, stopId, frameIndex, local, member, cancellationToken);

        public Task<DebuggerLocalEditResult> ApplyLocalNoteAsync(InspectorNestedNoteDraft draft, string literal,
            CancellationToken cancellationToken) => session.ApplyOwnedLocalNoteAsync(lease, draft, literal, cancellationToken);

        public void DiscardLocalNote(InspectorNestedNoteDraft draft) => session.DiscardOwnedLocalNote(lease, draft);

        public Task<bool> TryEvaluateConsoleAsync(DebuggerConsoleRequest request, CancellationToken cancellationToken) =>
            lease.TryEvaluateConsoleAsync(request, cancellationToken);

        public Task<bool> TryInterruptConsoleAsync(long stopId, Guid submissionId) => lease.TryInterruptConsoleAsync(stopId, submissionId);

        public Task<IReadOnlyList<CompletionItem>> CompleteConsoleAsync(long stopId, int frameIndex, string draft,
            int caret, CancellationToken cancellationToken) => lease.CompleteConsoleAsync(stopId, frameIndex, draft, caret, cancellationToken);

        public Task<IReadOnlyList<CompletionItem>> CompleteWatchAsync(long stopId, int frameIndex, string draft,
            int caret, CancellationToken cancellationToken) => lease.CompleteWatchAsync(stopId, frameIndex, draft, caret, cancellationToken);

        public Task<CommandSignatureHelp?> GetConsoleSignatureAsync(long stopId, int frameIndex, string draft,
            int caret, CancellationToken cancellationToken) => lease.GetConsoleSignatureAsync(stopId, frameIndex, draft, caret, cancellationToken);

        public bool TryReplyToHostPrompt(Guid requestId, HostPromptResponse response) => lease.TryReplyToHostPrompt(requestId, response);

        public Task<bool> TryCancelHostPromptAsync(Guid requestId) => lease.TryCancelHostPromptAsync(requestId);

        public ValueTask DisposeAsync() => session.DisposeAsync();
    }
}
