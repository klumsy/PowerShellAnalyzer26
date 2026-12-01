using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private static readonly OwnedDebuggerWatchValue CanceledOwnedWatch = new("Evaluation canceled.", OwnedDebuggerWatchValueKind.Canceled);

    // Published/cleared under _debugSync, read by the stopped callback. Live slots never leave the stopped session.
    private Dictionary<int, PSVariable[]>? _ownedWatchScopes;

    private async Task<OwnedDebuggerWatchValue?> TryReadOwnedWatchAsync(OwnedDebugLease lease, long stopId, int frameIndex,
        string expression, DebuggerWatchEvaluationMode mode, CancellationToken token, Guid evaluationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        if (expression.Length > OwnedDebuggerWatchValue.ExpressionLimit || !Enum.IsDefined(mode))
        {
            throw new ArgumentException("Invalid private Watch request.", nameof(expression));
        }

        token.ThrowIfCancellationRequested();
        var explicitEvaluation = mode == DebuggerWatchEvaluationMode.Explicit;
        var parsed = explicitEvaluation ? null :
            await Task.Run(() => AutomaticWatchExpression.Parse(expression), token).ConfigureAwait(false);
        var evaluation = explicitEvaluation ? new NativePausedWatchEvaluation(stopId, evaluationId) : null;

        DebuggerRequest<OwnedDebuggerWatchValue?> request;
        lock (_debugSync)
        {
            if (!CanRead() || evaluation is not null && lease.Invocation.HasPausedEvaluation)
            {
                return null;
            }
            if (evaluation is not null)
            {
                lease.Invocation.WatchEvaluation = evaluation;
            }
            request = new(ReadAtStop, token, static () => null);
            _debugCommandQueue.Enqueue(request);
        }

        try
        {
            return await request.Completion.Task.WaitAsync(token).ConfigureAwait(false);
        }
        finally
        {
            lock (_debugSync)
            {
                if (evaluation is not null && ReferenceEquals(lease.Invocation.WatchEvaluation, evaluation))
                {
                    lease.Invocation.WatchEvaluation = null;
                }
            }
        }

        // Both checks hold the same lock as resume and detach. The queued work is executed by this stop's callback.
        bool CanRead() => OwnsRunningInvocation(lease) && _debugResumeSource?.Task.IsCompleted == false &&
            _completionDebugStop is { } stop && stop.StopId == stopId && _attachedStopDebugger is null &&
            stop.CallStack.Any(frame => frame.Index == frameIndex && !frame.IsHostInfrastructure && frame.HasVerifiedLocalScope);

        OwnedDebuggerWatchValue? ReadAtStop()
        {
            lock (_debugSync)
            {
                if (!CanRead() || evaluation is not null && !ReferenceEquals(lease.Invocation.WatchEvaluation, evaluation))
                {
                    return null;
                }
                if (evaluation is not null)
                {
                    if (evaluation.InterruptRequested)
                    {
                        return CanceledOwnedWatch;
                    }
                    evaluation.Started = true;
                }
                lease.Invocation.ExecutingWatch = explicitEvaluation;
            }

            try
            {
                var result = explicitEvaluation
                    ? EvaluatePausedWatchWhileStopped(expression, frameIndex, script => TrackWatchCommand(evaluation!, script))
                    : RunPrivateInspectorOperation(() => AutomaticWatchExpression.Read(parsed, ReadVariable));
                lock (_debugSync)
                {
                    if (evaluation?.InterruptRequested == true)
                    {
                        return CanceledOwnedWatch;
                    }
                }
                if (result.RequiresExplicitEvaluation)
                {
                    return new("Not available from stored values", OwnedDebuggerWatchValueKind.ManualOnly);
                }

                // No PowerShell objects leave the owned session through Watch.
                return result.Errors.Count != 0
                    ? new(Bound(result.Errors[0]), OwnedDebuggerWatchValueKind.Error)
                    : new(result.OutputObjects.Count == 0 ? "<no output>" : Bound(result.DisplayValue), OwnedDebuggerWatchValueKind.Value);
            }
            finally
            {
                lock (_debugSync)
                {
                    lease.Invocation.ExecutingWatch = false;
                }
            }
        }

        static string Bound(string text) => text.Length <= OwnedDebuggerWatchValue.TextLimit
            ? text : string.Concat(text.AsSpan(0, OwnedDebuggerWatchValue.TextLimit - 3), "...");

        bool ReadVariable(VariablePath path, out object? value)
        {
            if ((path.IsLocal || path.IsUnqualified) && _ownedWatchScopes?.GetValueOrDefault(frameIndex) is { } slots)
            {
                var name = path.IsLocal ? path.UserPath[(path.UserPath.IndexOf(':') + 1)..] : path.UserPath;
                var slot = slots.FirstOrDefault(variable => string.Equals(variable.Name, name, StringComparison.OrdinalIgnoreCase));
                if (slot is not null)
                {
                    var isStored = IsStoredDebuggerVariable(slot);
                    value = isStored ? slot.Value : null;
                    return isStored;
                }
            }

            return TryReadStoredWatchVariable(path, frameIndex, out value);
        }
    }

    private Task<bool> TryInterruptOwnedWatchAsync(OwnedDebugLease lease, long stopId, Guid evaluationId) =>
        InterruptWatchCommandAsync(stopId, evaluationId, () => OwnsRunningInvocation(lease) ? lease.Invocation.WatchEvaluation : null);
}
