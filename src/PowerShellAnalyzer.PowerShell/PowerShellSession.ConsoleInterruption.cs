using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private NativePausedWatchEvaluation? _workbenchConsoleEvaluation; // _debugSync

    private Task<bool>? TryQueueInterruptibleDebuggerConsoleAsync(DebuggerConsoleRequest request, CancellationToken cancellationToken)
    {
        lock (_debugSync)
        {
            if (_disposed || _activeOwnedDebugInvocation is not null || _debugResumeSource?.Task.IsCompleted != false ||
                _completionDebugStop?.StopId != request.StopId || _workbenchWatchEvaluation is not null ||
                _workbenchConsoleEvaluation is not null)
            {
                return Task.FromResult(false);
            }

            if (!OwnedDebuggerNativeContext.CanIdentifyLocalCommand || request.SubmissionId == Guid.Empty ||
                _attachedStopDebugger is not null || _completionDebugStop is not { IsAttachedRunspace: false } stop ||
                !stop.CallStack.Any(frame => frame.Index == request.FrameIndex && !frame.IsHostInfrastructure && frame.HasVerifiedLocalScope) ||
                NativeDebuggerResumeCommands.Contains(request.CommandText.Trim()))
            {
                return null;
            }

            if (_admittedDebuggerConsoleCommands != 0)
            {
                return Task.FromResult(false);
            }

            var evaluation = new NativePausedWatchEvaluation(request.StopId, request.SubmissionId);
            var work = new DebuggerRequest<bool>(() =>
                ExecuteDebuggerCommandWhileStopped(request.CommandText, request.FrameIndex, request, evaluation) is not null,
                cancellationToken, static () => false);
            _pausedSignatureRevision++;
            _workbenchConsoleEvaluation = evaluation;
            _debugCommandQueue.Enqueue(work);
            return WaitForRetirementAsync(work, evaluation);
        }
    }

    public Task<bool> TryInterruptDebuggerConsoleCommandAsync(long stopId, Guid submissionId) =>
        InterruptDebuggerConsoleCommandAsync(stopId, submissionId, disposing: false);

    private Task<bool> InterruptDebuggerConsoleCommandAsync(long stopId, Guid submissionId, bool disposing) =>
        Task.Run(() => InterruptWatchCommandAsync(stopId, submissionId, () =>
            (!_disposed || disposing) && _activeOwnedDebugInvocation is null ? _workbenchConsoleEvaluation : null));

    private async Task<bool> WaitForRetirementAsync(DebuggerRequest<bool> work, NativePausedWatchEvaluation evaluation)
    {
        try
        {
            return await work.Completion.Task.ConfigureAwait(false);
        }
        finally
        {
            ReleaseDebuggerConsoleEvaluation(evaluation);
        }
    }

    private void ReleaseDebuggerConsoleEvaluation(NativePausedWatchEvaluation evaluation)
    {
        lock (_debugSync)
        {
            if (ReferenceEquals(_workbenchConsoleEvaluation, evaluation))
            {
                _workbenchConsoleEvaluation = null;
            }
        }
    }

    private bool TrackDebuggerConsoleCommand(NativePausedWatchEvaluation evaluation, string? script)
    {
        lock (_debugSync)
        {
            evaluation.Started = true;
            return TrackWatchCommand(evaluation, script);
        }
    }

    private bool WasDebuggerConsoleInterrupted(NativePausedWatchEvaluation? evaluation)
    {
        lock (_debugSync)
        {
            return evaluation?.InterruptRequested == true;
        }
    }
}
