using PowerShellAnalyzer.Application.Models;
using NativePowerShell = System.Management.Automation.PowerShell;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private static readonly DebuggerWatchResult InterruptedWatch = new([], []) { WasCanceled = true };
    private NativePausedWatchEvaluation? _workbenchWatchEvaluation; // _debugSync
    private int _admittedDebuggerConsoleCommands; // _debugSync

    public bool SupportsPausedWatchInterruption => OwnedDebuggerNativeContext.CanIdentifyLocalCommand;

    public async Task<DebuggerWatchResult?> TryEvaluateInterruptibleWatchAsync(long stopId, string expression, int frameIndex,
        Guid evaluationId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        cancellationToken.ThrowIfCancellationRequested();
        if (evaluationId == Guid.Empty || !SupportsPausedWatchInterruption)
        {
            return null;
        }

        var evaluation = new NativePausedWatchEvaluation(stopId, evaluationId);
        DebuggerRequest<DebuggerWatchResult?> request;
        lock (_debugSync)
        {
            if (_workbenchWatchEvaluation is not null || _workbenchConsoleEvaluation is not null ||
                _admittedDebuggerConsoleCommands != 0 || !CanEvaluate())
            {
                return null;
            }
            _workbenchWatchEvaluation = evaluation;
            _pausedSignatureRevision++;
            request = new(Evaluate, CancellationToken.None, static () => null);
            _debugCommandQueue.Enqueue(request);
        }

        try
        {
            // After admission, only the debugger worker can release the stop reservation.
            return await request.Completion.Task.ConfigureAwait(false);
        }
        finally
        {
            lock (_debugSync)
            {
                if (ReferenceEquals(_workbenchWatchEvaluation, evaluation))
                {
                    _workbenchWatchEvaluation = null;
                }
            }
        }

        bool CanEvaluate() => !_disposed && _activeOwnedDebugInvocation is null && _attachedStopDebugger is null &&
            _debugResumeSource?.Task.IsCompleted == false && _completionDebugStop is { IsAttachedRunspace: false } stop &&
            stop.StopId == stopId && stop.CallStack.Any(frame => frame.Index == frameIndex && !frame.IsHostInfrastructure && frame.HasVerifiedLocalScope);

        DebuggerWatchResult? Evaluate()
        {
            lock (_debugSync)
            {
                if (!CanEvaluate() || !ReferenceEquals(_workbenchWatchEvaluation, evaluation))
                {
                    return null;
                }
                if (evaluation.InterruptRequested)
                {
                    return InterruptedWatch;
                }
                if (cancellationToken.IsCancellationRequested)
                {
                    return null;
                }
                evaluation.Started = true;
            }

            var result = EvaluatePausedWatchWhileStopped(expression, frameIndex, script => TrackWatchCommand(evaluation, script));
            lock (_debugSync)
            {
                return evaluation.InterruptRequested ? InterruptedWatch : result;
            }
        }
    }

    public Task<bool> TryInterruptPausedWatchAsync(long stopId, Guid evaluationId) => Task.Run(() =>
        InterruptWatchCommandAsync(stopId, evaluationId, () => !_disposed && _activeOwnedDebugInvocation is null ? _workbenchWatchEvaluation : null));

    private bool TrackWatchCommand(NativePausedWatchEvaluation evaluation, string? script)
    {
        lock (_debugSync)
        {
            evaluation.CommandText = script;
            evaluation.CommandReturned = script is null;
            return evaluation.InterruptRequested;
        }
    }

    private async Task<bool> InterruptWatchCommandAsync(long stopId, Guid evaluationId, Func<NativePausedWatchEvaluation?> findOwner,
        bool allowReleasingStop = false, bool allowNamedCompletion = false)
    {
        if (evaluationId == Guid.Empty)
        {
            return false;
        }

        // The SDK may not have published its pipeline yet. Wait only for this identity,
        // and never wait under the lock used by the stopped thread.
        for (var attempt = 0; attempt < 25; attempt++)
        {
            NativePausedWatchEvaluation evaluation;
            string? script;
            lock (_debugSync)
            {
                if (FindCurrentEvaluation() is not { } current)
                {
                    return false;
                }
                evaluation = current;
                if (!evaluation.Started)
                {
                    evaluation.InterruptRequested = true;
                    return true;
                }
                script = evaluation.CommandText;
            }

            if (script is not null && OwnedDebuggerNativeContext.GetRunningLocalCommand(_runspace, script, allowNamedCompletion) is NativePowerShell exact)
            {
                lock (_debugSync)
                {
                    if (!ReferenceEquals(FindCurrentEvaluation(), evaluation) || !ReferenceEquals(evaluation.CommandText, script))
                    {
                        return false;
                    }
                    evaluation.InterruptRequested = true;
                }
                try
                {
                    exact.BeginStop(null, null);
                }
                catch (InvalidOperationException)
                {
                    // The exact instance finished on its own during handoff; it is not reused.
                }
                return true;
            }

            await Task.Delay(10).ConfigureAwait(false);
        }
        return false;

        NativePausedWatchEvaluation? FindCurrentEvaluation() => _debugResumeSource is { } resume &&
            (!resume.Task.IsCompleted || allowReleasingStop) &&
            _completionDebugStop?.StopId == stopId && _attachedStopDebugger is null &&
            findOwner() is { InterruptRequested: false, CommandReturned: false } evaluation &&
            evaluation.Id == evaluationId && evaluation.StopId == stopId ? evaluation : null;
    }

    internal sealed class NativePausedWatchEvaluation(long stopId, Guid id)
    {
        internal long StopId { get; } = stopId;
        internal Guid Id { get; } = id;
        internal bool Started { get; set; }
        internal bool InterruptRequested { get; set; }
        internal bool CommandReturned { get; set; }
        internal string? CommandText { get; set; }
    }
}
