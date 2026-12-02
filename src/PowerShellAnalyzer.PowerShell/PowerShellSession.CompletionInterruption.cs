using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private NativePausedWatchEvaluation? _workbenchCompletion; // _debugSync

    private IReadOnlyList<CompletionItem> CompleteWorkbenchAtStop(DebugStopInfo stop, CancellationToken token,
        Func<Func<string?, bool>?, IReadOnlyList<CompletionItem>> expand)
    {
        token.ThrowIfCancellationRequested();
        var supported = OwnedDebuggerNativeContext.CanIdentifyLocalCommand;
        var operation = supported ? new NativePausedWatchEvaluation(stop.StopId, Guid.NewGuid()) : null;
        lock (_debugSync)
        {
            if (_disposed || _attachedStopDebugger is not null || !IsCompletionStopCurrentLocked(stop))
                return [];

            _workbenchCompletion = operation;
        }

        if (operation is null)
            return expand(null);

        try
        {
            using var cancel = token.Register(() => _ = InterruptWorkbenchCompletionAsync(operation));
            var items = expand(Track);
            lock (_debugSync)
            {
                return !operation.InterruptRequested && IsCompletionStopCurrentLocked(stop) ? items : [];
            }
        }
        finally
        {
            lock (_debugSync)
            {
                if (ReferenceEquals(_workbenchCompletion, operation))
                    _workbenchCompletion = null;
            }
        }

        bool Track(string? script)
        {
            lock (_debugSync)
            {
                return TrackDebuggerConsoleCommand(operation, script) || token.IsCancellationRequested ||
                    !IsCompletionStopCurrentLocked(stop);
            }
        }
    }

    private Task<bool> InterruptWorkbenchCompletionAsync(NativePausedWatchEvaluation operation) => Task.Run(() =>
        InterruptWatchCommandAsync(operation.StopId, operation.Id, () => _workbenchCompletion,
            allowReleasingStop: true, allowNamedCompletion: true));

    // Caller holds _debugSync. The debugger applies its resume action after the nested command returns.
    private void InterruptWorkbenchCompletionOnResume()
    {
        if (_workbenchCompletion is { } operation)
            _ = InterruptWorkbenchCompletionAsync(operation);
    }
}
