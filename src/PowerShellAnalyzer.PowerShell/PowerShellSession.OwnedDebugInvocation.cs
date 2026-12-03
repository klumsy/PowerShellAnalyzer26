using System.Management.Automation;
using System.Management.Automation.Language;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using NativePowerShell = System.Management.Automation.PowerShell;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private static IReadOnlyList<DebugVariableInfo> ProjectDebuggerLocals(IReadOnlyList<DebugVariableInfo> locals,
        DebuggerLocalStructureCapture? capture, bool readOnly, Dictionary<string, PSVariable>? editableScope) =>
        !readOnly && capture is null ? locals : locals.Select(local => ProjectLocal(local, capture, readOnly, editableScope)).ToArray();

    private static DebugVariableInfo ProjectLocal(DebugVariableInfo local, DebuggerLocalStructureCapture? capture, bool readOnly,
        Dictionary<string, PSVariable>? editableScope)
    {
        if (DebuggerLocalPreview.TryGetScalarSnapshot(local.RawValue, out var scalar))
            return readOnly ? local with { RawValue = scalar } : local;

        var sensitive = SensitiveOutputDisplay.GetMarker(local.RawValue);
        var captureEditableNotes = editableScope?.TryGetValue(local.Name, out var variable) == true &&
            IsUnrestrictedLocal(variable) && HasEditableLocalIdentity(variable) && ReferenceEquals(variable.Value, local.RawValue);
        var structure = sensitive is null ? capture?.Capture(local.RawValue, captureEditableNotes) : null;
        // Keep the workbench's inspector/edit identity. The private window gets detached data only.
        return readOnly ? local with
        {
            RawValue = null,
            DisplayValue = sensitive ?? local.DisplayValue,
            CapturedStructure = structure
        } : structure is null ? local : local with { CapturedStructure = structure };
    }

    internal readonly record struct OwnedDebugIdentity(int ProcessId, Guid RunspaceId, Guid InvocationId);

    internal enum OwnedDebugLeaseEnd { Detached, InvocationRetired }

    // The session issues at most one current offer. Ordinary admissions and newer offers retire it.
    private OwnedDebugInvocation? _preparedOwnedDebugInvocation; // _pipelineSync
    // Protected by _debugSync. Binding/retirement at the execution gate also holds _pipelineSync.
    private OwnedDebugInvocation? _activeOwnedDebugInvocation;
    private readonly object _ownedLaunchSync = new();
    private volatile bool _ownedLaunchDisposalRequested;

    internal bool OwnedLaunchDisposalRequested => _ownedLaunchDisposalRequested;

    // Called with _pipelineSync, just before BeginInvoke. Disposal records its request
    // under the same short lock, then releases it before waiting for _pipelineSync.
    private bool TryCommitOwnedLaunch(OwnedDebugInvocation invocation, CancellationToken token)
    {
        lock (_ownedLaunchSync)
        {
            if (_ownedLaunchDisposalRequested || token.IsCancellationRequested)
            {
                return false;
            }
            invocation.LaunchCommitted = true;
            return true;
        }
    }

    internal OwnedDebugInvocation? PrepareOwnedDebugInvocation(string sourcePath, string expectedSource,
        IReadOnlyList<OwnedScriptBreakpoint>? breakpoints = null, ScriptLaunchOptions? options = null, bool breakOnErrors = false)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        ArgumentNullException.ThrowIfNull(expectedSource);
        if (!Path.IsPathFullyQualified(sourcePath) ||
            !string.Equals(Path.GetExtension(sourcePath), ".ps1", StringComparison.OrdinalIgnoreCase) ||
            (OperatingSystem.IsWindows() && sourcePath.StartsWith(@"\\", StringComparison.Ordinal)))
        {
            throw new ArgumentException("Choose an absolute local saved script path.", nameof(sourcePath));
        }

        var path = Path.GetFullPath(sourcePath);
        lock (_pipelineSync)
        {
            if (_disposed || _executionRequests != 0)
            {
                return null;
            }

            RetirePreparedOwnedDebugInvocation();
            return _preparedOwnedDebugInvocation = new OwnedDebugInvocation(this,
                new OwnedDebugIdentity(Environment.ProcessId, _runspace.InstanceId, Guid.NewGuid()),
                new ExecutionRequest($"& '{path.Replace("'", "''", StringComparison.Ordinal)}'", ExecutionKind.File,
                    Path.GetFileName(path), path, AddToHistory: false, StartInDebugger: true, StepAtEntry: true,
                    ExpectedSavedFileText: expectedSource)
                {
                    AllowHostInteraction = true,
                    ScriptLaunch = options,
                    BreakOnErrors = breakOnErrors
                }, breakpoints);
        }
    }

    internal OwnedDebugLease? TryAcquireOwnedDebugLease(OwnedDebugInvocation invocation, OwnedDebugIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        lock (_pipelineSync)
        {
            lock (_debugSync)
            {
                if (_disposed || _executionRequests != 0 || !ReferenceEquals(_preparedOwnedDebugInvocation, invocation) ||
                    invocation.Identity != identity || invocation.Lease is not null)
                {
                    return null;
                }

                return invocation.Lease = new OwnedDebugLease(invocation);
            }
        }
    }

    internal Task<ChannelReader<SessionEvent>> ExecuteOwnedDebugInvocationAsync(OwnedDebugInvocation invocation,
        CancellationToken ownerCancellation = default)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        return ExecuteCoreAsync(invocation.Request, invocation, ownerCancellation);
    }

    // Called under _pipelineSync, before any wait or start in ExecuteCoreAsync.
    private void AdmitOwnedDebugInvocation(OwnedDebugInvocation invocation)
    {
        lock (_debugSync)
        {
            if (_executionRequests != 0 || !ReferenceEquals(_preparedOwnedDebugInvocation, invocation) ||
                invocation.Lease is not { Completion.IsCompleted: false })
            {
                throw new InvalidOperationException("The owned debugger invocation is not prepared with a lease.");
            }

            _preparedOwnedDebugInvocation = null;
        }
    }

    private void RetirePreparedOwnedDebugInvocation()
    {
        var prepared = _preparedOwnedDebugInvocation;
        _preparedOwnedDebugInvocation = null;
        RetireOwnedDebugInvocation(prepared);
    }

    private void RetireOwnedDebugInvocation(OwnedDebugInvocation? invocation)
    {
        if (invocation is null)
        {
            return;
        }

        lock (_debugSync)
        {
            if (ReferenceEquals(_activeOwnedDebugInvocation, invocation))
            {
                _activeOwnedDebugInvocation = null;
            }
            invocation.Pipeline = null;
            invocation.EntryExecutionThread = null;
            invocation.ParameterDefaultStop = null;
            invocation.OwnerCancellation = default;
            invocation.RetireCondition();
            invocation.Lease?.Retire(OwnedDebugLeaseEnd.InvocationRetired);
        }
    }

    private bool OwnsBoundInvocation(OwnedDebugInvocation invocation, NativePowerShell pipeline) =>
        ReferenceEquals(_activeOwnedDebugInvocation, invocation) && ReferenceEquals(invocation.Pipeline, pipeline) &&
        ReferenceEquals(_activePowerShell, pipeline);

    private static DebugStopInfo? TryBuildOwnedParameterDefaultStop(OwnedDebugInvocation invocation, DebuggerStopEventArgs stop)
    {
        var info = stop.InvocationInfo;
        var expected = invocation.Request.ExpectedSavedFileText;
        // A compiled parameter default has a native sequence point but no separate
        // FunctionContext on the debugger call stack during parameter binding.
        if (stop.Breakpoints.Count != 0 || expected is null ||
            OwnedDebuggerNativeContext.GetSequencePoint(info) is not { File: { Length: > 0 } file } point ||
            !SameCursorSourcePath(file, invocation.Request.SourcePath) || !SameCursorSourcePath(info.ScriptName, file) ||
            (point.StartLineNumber, point.StartColumnNumber) != (info.ScriptLineNumber, info.OffsetInLine) ||
            !invocation.HasParameterDefaultSpan(point.StartOffset, point.EndOffset) ||
            !string.Equals(point.StartScriptPosition.GetFullScript(), expected, StringComparison.Ordinal))
        {
            return null;
        }

        // Show the proved location without assigning an unproven scope or the caller's locals.
        const string name = "Parameter default";
        var frame = new DebugCallStackFrameInfo(0, name, file, point.StartLineNumber, point.StartColumnNumber, name, [])
        {
            DataTips = new DebugDataTipSnapshot(expected, [])
        };
        return new DebugStopInfo(frame.ScriptPath, frame.Line, frame.Column, name, info.InvocationName, frame.Index, [], [frame], []);
    }

    private static (int Start, int End)[] FindParameterDefaultSpans(string? source) => source is not null &&
        CommandSignatureContext.ParseWithoutDiscovery(source, out _, out var errors)?.ParamBlock is { } parameters && errors.Length == 0
            ? parameters.Parameters.Select(parameter => parameter.DefaultValue?.Extent).OfType<IScriptExtent>()
                .Select(extent => (extent.StartOffset, extent.EndOffset)).ToArray()
            : [];

    private bool OwnsRunningInvocation(OwnedDebugLease lease) => !_disposed &&
        !OwnedLaunchDisposalRequested && !lease.Invocation.OwnerCancellation.IsCancellationRequested &&
        lease.Invocation.Pipeline is { } pipeline && OwnsBoundInvocation(lease.Invocation, pipeline) &&
        ReferenceEquals(lease.Invocation.Lease, lease) && !lease.Completion.IsCompleted && !lease.Invocation.StopChosen &&
        !ReferenceEquals(_pipelineStopRequested, pipeline) && _debuggerEntry?.StopRequested != true &&
        pipeline.InvocationStateInfo.State == PSInvocationState.Running;

    private bool TryResumeOwnedDebugStop(OwnedDebugLease lease, long stopId, DebugResumeActionKind action)
    {
        lock (_debugSync)
        {
            if (stopId <= 0 || !OwnsRunningInvocation(lease) || lease.Invocation.PauseArming || lease.Invocation.HasPausedEvaluation ||
                _completionDebugStop?.StopId != stopId ||
                _debugResumeSource?.TrySetResult(action) != true)
            {
                return false;
            }
            lease.Invocation.StopChosen = action == DebugResumeActionKind.Stop;
            if (lease.Invocation.StopChosen)
                _activeEventWriter?.StopDataAdmission();
            lease.Invocation.HasResumed |= action != DebugResumeActionKind.Stop;
            return true;
        }
    }

    private bool TryStopRunningOwnedDebugInvocation(OwnedDebugLease lease)
    {
        lock (_pipelineSync)
        {
            NativePowerShell pipeline;
            bool stoppedAtBreakpoint;
            lock (_debugSync)
            {
                if (!OwnsRunningInvocation(lease) || !lease.Invocation.HasResumed || lease.Invocation.HasPausedEvaluation ||
                    lease.Invocation.Pipeline is not { } active || HasOwnedHostPrompt(lease))
                {
                    return false;
                }

                // A breakpoint on this same invocation may publish while the UI still says Running.
                pipeline = _pipelineStopRequested = active;
                _activeEventWriter?.StopDataAdmission();
                stoppedAtBreakpoint = _debugResumeSource?.TrySetResult(DebugResumeActionKind.Stop) == true;
            }

            _hostInteraction?.Retire();
            if (!stoppedAtBreakpoint)
            {
                DisarmPendingPauseBeforeStop();
                // EndStop would wait for a callback that can still be entering the debugger.
                pipeline.BeginStop(null, null);
            }
            return true;
        }
    }

    private bool TryDetachOwnedDebugLease(OwnedDebugLease lease, long? expectedStopId)
    {
        NativePowerShell? pendingPause = null;
        lock (_pipelineSync)
        {
            lock (_debugSync)
            {
                // Host admission takes the same locks in this order. Detach must not orphan a request.
                if (!OwnsRunningInvocation(lease) || HasOwnedHostPrompt(lease) || lease.Invocation.PauseArming ||
                    lease.Invocation.PauseStepOutPending || lease.Invocation.EvaluatingCondition is not null || lease.Invocation.HasPausedEvaluation ||
                    _debuggerPauseRequested && _runspace.Debugger.InBreakpoint)
                {
                    return false;
                }

                // Null means running-only, not "whichever stop happens to be current".
                if (_debugResumeSource is { } resume)
                {
                    if (expectedStopId is not > 0 || _completionDebugStop?.StopId != expectedStopId ||
                        !resume.TrySetResult(DebugResumeActionKind.Continue))
                    {
                        return false;
                    }
                }
                else if (expectedStopId is not null)
                {
                    return false;
                }

                lease.Retire(OwnedDebugLeaseEnd.Detached);
                if (_debuggerPauseRequested)
                {
                    _debuggerPauseRequested = false;
                    pendingPause = lease.Invocation.Pipeline;
                }
            }

            // Disarm native stepping while the invocation is still bound, never under the stop lock.
            if (pendingPause is not null && ReferenceEquals(_activePowerShell, pendingPause))
            {
                OwnedDebuggerLocalPause.Disarm(_runspace.Debugger);
            }
            return true;
        }
    }

    internal sealed class OwnedDebugInvocation(PowerShellSession owner, OwnedDebugIdentity identity, ExecutionRequest request,
        IReadOnlyList<OwnedScriptBreakpoint>? breakpoints = null)
    {
        private readonly Lazy<(int Start, int End)[]> _parameterDefaultSpans = new(() => FindParameterDefaultSpans(request.ExpectedSavedFileText));

        internal PowerShellSession Owner { get; } = owner;
        internal OwnedDebugIdentity Identity { get; } = identity;
        internal ExecutionRequest Request { get; } = request;
        internal OwnedDebugLease? Lease { get; set; }
        internal bool EntryPublished { get; set; }
        internal bool HasResumed { get; set; } // _debugSync
        internal InvocationInfo? ParameterDefaultStop { get; set; } // _debugSync, current source-only projection for refresh
        internal Thread? EntryExecutionThread { get; set; } // _debugSync
        internal CancellationToken OwnerCancellation { get; set; } // _debugSync
        internal bool LaunchCommitted { get; set; } // _ownedLaunchSync
        internal bool StopChosen { get; set; }
        internal bool PauseArming { get; set; } // _debugSync
        internal bool PauseStepOutPending { get; set; } // _debugSync
        internal bool UsedLocalPause { get; set; } // _pipelineSync
        internal OwnedConditionAdmission? EvaluatingCondition { get; set; } // _debugSync
        internal bool EvaluatingWatch => WatchEvaluation is not null || ExecutingWatch; // _debugSync
        internal bool ExecutingWatch { get; set; } // _debugSync
        internal NativePausedWatchEvaluation? WatchEvaluation { get; set; } // _debugSync
        internal NativePausedWatchEvaluation? ImmediateEvaluation { get; set; } // _debugSync
        internal NativePausedWatchEvaluation? ImmediateCompletion { get; set; } // _debugSync
        internal object? ImmediateSignature { get; set; } // _debugSync
        internal bool EditingLocal { get; set; } // _debugSync
        internal bool HasPausedEvaluation => EvaluatingWatch || ImmediateEvaluation is not null ||
            ImmediateCompletion is not null || ImmediateSignature is not null || EditingLocal; // _debugSync
        internal string? SourceVerificationError { get; set; }
        internal IReadOnlyList<OwnedScriptBreakpoint> Breakpoints { get; } = Array.AsReadOnly(breakpoints?.Select(point =>
            point.Tracepoint is { Variables: { } names } trace
                ? point with { Tracepoint = trace with { Variables = Array.AsReadOnly(names.ToArray()) } }
                : point)
            .ToArray() ?? []);
        internal List<OwnedScriptBreakpointBinding> NativeBreakpoints { get; } = [];
        internal NativePowerShell? Pipeline { get; set; }

        internal bool HasParameterDefaultSpan(int start, int end) => _parameterDefaultSpans.Value.Contains((start, end));

        // Caller holds _debugSync. The engine thread may still retain a weak reference in its bridge.
        internal void RetireCondition()
        {
            EvaluatingCondition?.Retire();
            EvaluatingCondition = null;
        }
    }

    internal sealed class OwnedDebugLease(OwnedDebugInvocation invocation)
    {
        private readonly TaskCompletionSource<OwnedDebugLeaseEnd> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal OwnedDebugInvocation Invocation { get; } = invocation;
        // Reports retirement of control, not completion of the script or its event stream.
        internal Task<OwnedDebugLeaseEnd> Completion => _completion.Task;

        internal bool TryResume(long stopId, DebugResumeActionKind action)
        {
            if (!Enum.IsDefined(action))
            {
                throw new ArgumentOutOfRangeException(nameof(action));
            }
            return Invocation.Owner.TryResumeOwnedDebugStop(this, stopId, action);
        }

        internal bool TryDetach(long? expectedStopId) => Invocation.Owner.TryDetachOwnedDebugLease(this, expectedStopId);
        internal bool TryReplyToHostPrompt(Guid requestId, HostPromptResponse response) =>
            Invocation.Owner.TryReplyToHostPrompt(requestId, response, this);
        internal Task<bool> TryCancelHostPromptAsync(Guid requestId) => Invocation.Owner.TryCancelHostPromptAsync(requestId, this);
        internal Task<bool> TryPauseAsync() => Invocation.Owner.RequestDebuggerPauseCoreAsync(this, CancellationToken.None);
        internal Task<bool> TryStopRunningAsync() => Task.Run(() => Invocation.Owner.TryStopRunningOwnedDebugInvocation(this));
        internal Task<OwnedDebuggerWatchValue?> TryReadWatchAsync(long stopId, int frameIndex, string expression,
            DebuggerWatchEvaluationMode mode, CancellationToken token, Guid evaluationId = default) =>
            Invocation.Owner.TryReadOwnedWatchAsync(this, stopId, frameIndex, expression, mode, token, evaluationId);
        internal Task<bool> TryInterruptWatchAsync(long stopId, Guid evaluationId) =>
            Task.Run(() => Invocation.Owner.TryInterruptOwnedWatchAsync(this, stopId, evaluationId));
        internal Task<bool> TryEvaluateConsoleAsync(DebuggerConsoleRequest request, CancellationToken token) =>
            Invocation.Owner.TryEvaluateOwnedConsoleAsync(this, request, token);
        internal Task<bool> TryInterruptConsoleAsync(long stopId, Guid submissionId) =>
            Invocation.Owner.TryInterruptOwnedConsoleAsync(this, stopId, submissionId);
        internal Task<IReadOnlyList<CompletionItem>> CompleteConsoleAsync(long stopId, int frameIndex, string draft,
            int caret, CancellationToken token) => Invocation.Owner.CompleteOwnedConsoleAsync(this, stopId, frameIndex, draft, caret, token);
        internal Task<IReadOnlyList<CompletionItem>> CompleteWatchAsync(long stopId, int frameIndex, string draft,
            int caret, CancellationToken token) => Invocation.Owner.CompleteOwnedWatchAsync(this, stopId, frameIndex, draft, caret, token);
        internal Task<CommandSignatureHelp?> GetConsoleSignatureAsync(long stopId, int frameIndex, string draft,
            int caret, CancellationToken token) => Invocation.Owner.GetOwnedConsoleSignatureAsync(this, stopId, frameIndex, draft, caret, token);
        internal void Retire(OwnedDebugLeaseEnd reason) => _completion.TrySetResult(reason);
    }
}
