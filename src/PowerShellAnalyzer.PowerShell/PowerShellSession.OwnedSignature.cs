using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private async Task<CommandSignatureHelp?> GetOwnedConsoleSignatureAsync(OwnedDebugLease lease, long stopId,
        int frameIndex, string draft, int caret, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (draft.Length is 0 or > OwnedDebuggerConsoleEvent.CommandLimit || (uint)caret > (uint)draft.Length)
        {
            return null;
        }

        var (method, command) = await Task.Run(() => CommandSignatureContext.FindSignature(draft, caret, includeDraft: false),
            token).ConfigureAwait(false);
        if (method is null && command is null)
        {
            return null;
        }

        var reservation = new object();
        DebuggerRequest<OwnedSignatureCapture?> request;
        lock (_debugSync)
        {
            if (!IsCurrent() || lease.Invocation.HasPausedEvaluation)
            {
                return null;
            }

            lease.Invocation.ImmediateSignature = reservation;
            request = new(ReadAtStop, token, static () => null);
            _debugCommandQueue.Enqueue(request);
        }

        try
        {
            // Release the native reservation only after the stopped worker has returned.
            var capture = await request.Completion.Task.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var help = capture?.Command is { } descriptor && command is not null
                ? await Task.Run(() => capture.IsCaller ? ProjectCallerSignature(descriptor, command, token) :
                    ProjectPausedSignature(descriptor, command, token), token).ConfigureAwait(false)
                : capture?.Method;
            token.ThrowIfCancellationRequested();
            lock (_debugSync)
            {
                return IsCurrent() ? help : null;
            }
        }
        finally
        {
            lock (_debugSync)
            {
                if (ReferenceEquals(lease.Invocation.ImmediateSignature, reservation))
                {
                    lease.Invocation.ImmediateSignature = null;
                }
            }
        }

        bool IsCurrent() => OwnsRunningInvocation(lease) && _attachedStopDebugger is null &&
            _debugResumeSource?.Task.IsCompleted == false && _completionDebugStop is { IsAttachedRunspace: false } stop &&
            stop.StopId == stopId && stop.CallStack.Any(frame =>
                frame.Index == frameIndex && frame.HasVerifiedLocalScope && !frame.IsHostInfrastructure);

        OwnedSignatureCapture? ReadAtStop()
        {
            bool active;
            lock (_debugSync)
            {
                if (!IsCurrent() || !ReferenceEquals(lease.Invocation.ImmediateSignature, reservation))
                {
                    return null;
                }
                active = _completionDebugStop!.ActiveFrameIndex == frameIndex;
            }

            return RunPrivateInspectorOperation(() => method is not null
                ? new OwnedSignatureCapture(ProjectMethodSignature(method, ReadReceiver,
                    active ? CommandSignatureSource.DebuggerFrame : CommandSignatureSource.DebuggerCaller), null)
                : command is not null ? active ? new(null, ReadPausedSignatureCommand(command, token)) :
                    new(null, ReadCallerMetadata(frameIndex, () => ReadPausedSignatureCommand(command, token)), IsCaller: true) : null);

            bool ReadReceiver(VariablePath path, out object? value)
            {
                value = null;
                if ((path.IsLocal || path.IsUnqualified) && _ownedWatchScopes?.GetValueOrDefault(frameIndex) is { } slots)
                {
                    var name = path.IsLocal ? path.UserPath[(path.UserPath.IndexOf(':') + 1)..] : path.UserPath;
                    if (slots.FirstOrDefault(slot => slot is not null && slot.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } variable)
                    {
                        var stored = IsStoredDebuggerVariable(variable);
                        value = stored ? variable.Value : null;
                        return stored;
                    }
                }

                // A caller cannot fall back to another frame or to global state.
                return active && TryReadStoredWatchVariable(path, frameIndex, out value);
            }
        }
    }

    private sealed record OwnedSignatureCapture(CommandSignatureHelp? Method, PausedSignatureCommand? Command, bool IsCaller = false);
}
