using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private OwnedConsoleCapture? _ownedImmediateOutput; // _consoleSync

    private async Task<bool> TryEvaluateOwnedConsoleAsync(OwnedDebugLease lease, DebuggerConsoleRequest request, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.CommandText);
        token.ThrowIfCancellationRequested();
        if (request.SubmissionId == Guid.Empty || request.CommandText.Length > OwnedDebuggerConsoleEvent.CommandLimit)
        {
            return false;
        }

        var evaluation = new NativePausedWatchEvaluation(request.StopId, request.SubmissionId);
        DebuggerRequest<bool> work;
        lock (_debugSync)
        {
            if (!CanEvaluate() || lease.Invocation.HasPausedEvaluation)
            {
                return false;
            }

            lease.Invocation.ImmediateEvaluation = evaluation;
            work = new(RunAtStop, token, static () => false);
            _debugCommandQueue.Enqueue(work);
        }

        try
        {
            return await work.Completion.Task.ConfigureAwait(false);
        }
        finally
        {
            Release();
        }

        bool CanEvaluate() => OwnsRunningInvocation(lease) && _debugResumeSource?.Task.IsCompleted == false &&
            _attachedStopDebugger is null && _completionDebugStop is { IsAttachedRunspace: false } stop &&
            stop.StopId == request.StopId && stop.CallStack.Any(frame =>
                frame.Index == request.FrameIndex && !frame.IsHostInfrastructure && frame.HasVerifiedLocalScope);

        bool RunAtStop()
        {
            lock (_debugSync)
            {
                if (!CanEvaluate() || !ReferenceEquals(lease.Invocation.ImmediateEvaluation, evaluation))
                {
                    return false;
                }
            }

            var writer = _activeEventWriter;
            void Publish(OwnedDebuggerConsoleEventKind kind, string text) =>
                WriteEvent(writer, new OwnedDebuggerConsoleEvent(request.StopId, request.SubmissionId, kind, text, DateTimeOffset.UtcNow));
            var capture = new OwnedConsoleCapture(Publish);
            Publish(OwnedDebuggerConsoleEventKind.Started, string.Empty);
            lock (_consoleSync)
            {
                _ownedImmediateOutput = capture;
            }

            try
            {
                var text = request.CommandText.Trim();
                if (NativeDebuggerResumeCommands.Contains(text) ||
                    text.Equals("detach", StringComparison.OrdinalIgnoreCase) || text.Equals("d", StringComparison.OrdinalIgnoreCase))
                {
                    capture.Write("Use the debugger controls to step, continue, stop, or detach.", newline: true);
                    return true;
                }

                // Keep PowerShell statements separate from the SDK's whole-line debugger controls.
                _ = request.FrameIndex > 0 ? InvokeCallerDebuggerCommand(request.FrameIndex, request.CommandText, ProcessCommand)
                    : ProcessCommand($"& {{\n{request.CommandText}\n}}");

                DebuggerCommandResults? ProcessCommand(string script)
                {
                    if (TrackDebuggerConsoleCommand(evaluation, script)) return null;
                    using var output = new PSDataCollection<PSObject>();
                    output.DataAdded += (_, _) =>
                    {
                        lock (_consoleSync)
                        {
                            foreach (var item in output.ReadAll())
                            {
                                if (item?.BaseObject is InformationRecord { MessageData: HostInformationMessage host })
                                {
                                    capture.Write(host.Message ?? string.Empty, newline: host.NoNewLine != true);
                                }
                                else
                                {
                                    capture.Write(DescribeImmediateOutput(item?.BaseObject), newline: true);
                                }
                            }
                        }
                    };
                    return _runspace.Debugger.ProcessCommand(new PSCommand().AddScript(script, useLocalScope: true), output);
                }
            }
            catch (PipelineStoppedException) when (WasDebuggerConsoleInterrupted(evaluation))
            {
            }
            catch (Exception error)
            {
                lock (_consoleSync)
                {
                    capture.Write($"ERROR: {error.Message}", newline: true);
                }
            }
            finally
            {
                var canceled = TrackDebuggerConsoleCommand(evaluation, null);
                lock (_consoleSync)
                {
                    _ownedImmediateOutput = null;
                }
                Release();
                Publish(canceled ? OwnedDebuggerConsoleEventKind.Canceled : OwnedDebuggerConsoleEventKind.Completed, string.Empty);
            }

            return true;
        }

        void Release()
        {
            lock (_debugSync)
            {
                if (ReferenceEquals(lease.Invocation.ImmediateEvaluation, evaluation))
                {
                    lease.Invocation.ImmediateEvaluation = null;
                }
            }
        }
    }

    private Task<bool> TryInterruptOwnedConsoleAsync(OwnedDebugLease lease, long stopId, Guid submissionId, bool disposing = false) =>
        Task.Run(() => InterruptWatchCommandAsync(stopId, submissionId, () =>
            (disposing ? ReferenceEquals(_activeOwnedDebugInvocation, lease.Invocation) &&
                ReferenceEquals(lease.Invocation.Lease, lease) : OwnsRunningInvocation(lease))
                ? lease.Invocation.ImmediateEvaluation ?? lease.Invocation.ImmediateCompletion : null, allowReleasingStop: disposing));

    private static string DescribeImmediateOutput(object? value) => value switch
    {
        ErrorRecord error => $"ERROR: {error.Exception.Message}",
        WarningRecord warning => $"WARNING: {warning.Message}",
        VerboseRecord verbose => $"VERBOSE: {verbose.Message}",
        DebugRecord debug => $"DEBUG: {debug.Message}",
        InformationRecord info => DescribeValue(info.MessageData),
        _ => DescribeValue(value)
    };

    private static string DescribeValue(object? value)
    {
        if (value is null or string)
        {
            return (string?)value ?? "<null>";
        }
        var (type, preview) = DebuggerLocalPreview.Describe(value);
        return preview ?? $"<{type}>";
    }

    private sealed class OwnedConsoleCapture(Action<OwnedDebuggerConsoleEventKind, string> publish)
    {
        private const int CharacterLimit = 8192;
        private const int RecordLimit = 128;
        private int _remaining = CharacterLimit;
        private int _records;
        private bool _truncated;

        public void Write(string text, bool newline)
        {
            if (!Reserve())
            {
                return;
            }

            var take = Math.Min(text.Length, _remaining);
            publish(OwnedDebuggerConsoleEventKind.Text, text[..take] + (newline && take < _remaining ? "\n" : ""));
            _remaining -= take + (newline && take < _remaining ? 1 : 0);
            if (take < text.Length)
            {
                ReportLimit();
            }
        }

        public void Clear()
        {
            if (Reserve())
            {
                publish(OwnedDebuggerConsoleEventKind.Clear, string.Empty);
            }
        }

        private bool Reserve()
        {
            if (_remaining > 0 && _records++ < RecordLimit)
            {
                return true;
            }
            ReportLimit();
            return false;
        }

        private void ReportLimit()
        {
            if (!_truncated)
            {
                _truncated = true;
                publish(OwnedDebuggerConsoleEventKind.Text, "\n[Immediate output limit reached]\n");
            }
        }
    }
}
