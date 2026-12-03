using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Runtime.CompilerServices;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private const int TracepointHitLimit = 1000;
    private const int TracepointVariableLimit = 16;
    private const int TracepointNameLimit = 128;
    private const int TracepointTextLimit = TracepointMessageTemplate.MaxLength;
    private readonly ConditionalWeakTable<ScriptBlock, TracepointRegistration> _tracepointActions = new();
    private int _tracepointHits;

    public Task<bool> SetLineBreakpointTracepointAsync(
        int breakpointId, TracepointInfo? tracepoint, CancellationToken cancellationToken = default) =>
        RunBreakpointOperationAsync(() => SetLineBreakpointTracepoint(breakpointId, tracepoint), cancellationToken);

    public Task<bool> TrySetLineBreakpointTracepointAsync(int breakpointId, TracepointInfo? tracepoint,
        BreakpointEditContext context, CancellationToken cancellationToken = default) =>
        TryEditBreakpointAsync(() => SetLineBreakpointTracepoint(breakpointId, tracepoint), context, cancellationToken);

    private bool SetLineBreakpointTracepoint(int breakpointId, TracepointInfo? tracepoint)
    {
        if (_runspace.Debugger.GetBreakpoint(breakpointId) is not LineBreakpoint breakpoint)
        {
            return false;
        }

        var previous = GetTracepointRegistration(breakpoint);
        if (tracepoint is null)
        {
            if (previous is null) return true;
            // Preserve the independent stop instead of creating a second one while clearing the trace.
            if (_runspace.Debugger.GetBreakpoints().OfType<LineBreakpoint>().Any(point => point.Id != breakpoint.Id &&
                point.Line == breakpoint.Line && SameBreakpointPath(point.Script, breakpoint.Script) &&
                GetTracepointRegistration(point) is null)) return _runspace.Debugger.RemoveBreakpoint(breakpoint);
            return ReplaceLineBreakpoint(breakpoint, breakpoint.Script, breakpoint.Line, null);
        }

        if (breakpoint.Action is not null && previous is null)
        {
            throw new InvalidOperationException(GetBreakpointPolicy(breakpoint) is not null
                ? "Clear the breakpoint condition and hit filter before adding a tracepoint."
                : "This breakpoint has a custom PowerShell action. Edit it in PowerShell.");
        }

        var definition = PrepareTracepoint(tracepoint);
        if (previous is not null && previous.Info.SameDefinition(definition.Info))
        {
            return true;
        }

        var action = CreateTracepointAction();
        RegisterTracepointAction(action, breakpointId, definition);
        return ReplaceLineBreakpoint(breakpoint, breakpoint.Script, breakpoint.Line, action);
    }

    private static TracepointDefinition PrepareTracepoint(TracepointInfo tracepoint)
    {
        ArgumentNullException.ThrowIfNull(tracepoint.Message);
        ArgumentNullException.ThrowIfNull(tracepoint.Variables);
        if (tracepoint.Message.Length > TracepointTextLimit)
        {
            throw new ArgumentException($"The tracepoint message cannot exceed {TracepointTextLimit} characters.", nameof(tracepoint));
        }

        var variableCount = tracepoint.Variables.Count;
        if (variableCount > TracepointVariableLimit)
        {
            throw new ArgumentException($"A tracepoint can capture at most {TracepointVariableLimit} variables or stored paths.", nameof(tracepoint));
        }

        var names = new string[variableCount];
        var paths = new TracepointCapturePath[variableCount];
        for (var index = 0; index < variableCount; index++)
        {
            var name = tracepoint.Variables[index];
            if (string.IsNullOrWhiteSpace(name) || name.Length > TracepointNameLimit || name.Any(char.IsControl))
            {
                throw new ArgumentException(
                    $"Enter a variable or stored path of 1 to {TracepointNameLimit} characters for capture {index + 1}.", nameof(tracepoint));
            }

            names[index] = name;
            paths[index] = TracepointCapturePath.Parse(name) ?? throw new ArgumentException(
                $"Capture {index + 1} must be an unqualified variable or stored path, such as $item.Tags['state'] or $samples[0].", nameof(tracepoint));
        }

        TracepointMessageTemplate? template = null;
        if (tracepoint.UseCapturePlaceholders && !TracepointMessageTemplate.TryCreate(tracepoint.Message, variableCount, out template, out var error))
        {
            throw new ArgumentException(error, nameof(tracepoint));
        }

        return new TracepointDefinition(tracepoint with { Variables = Array.AsReadOnly(names) }, paths, template);
    }

    private static ScriptBlock CreateTracepointAction()
    {
        // The engine supplies the native breakpoint as $_. The action is not bound to a module
        // and never contains user inputs or invokes commands in the runspace. Keep the call
        // inside a pure condition: a standalone expression statement would overwrite $?.
        var action = ScriptBlock.Create("""
            if ($ExecutionContext.SessionState.LanguageMode -eq 'FullLanguage' -and
                [PowerShellAnalyzer.PowerShell.PowerShellSession+TracepointAction]::Capture($_, $ExecutionContext.SessionState, $?)) {}
            """);
        action.DebuggerHidden = true;
        return action;
    }

    private void RegisterTracepointAction(ScriptBlock action, int breakpointId, TracepointDefinition definition,
        OwnedScriptBreakpointBinding? owned = null)
    {
        _tracepointActions.Add(action, new TracepointRegistration(breakpointId, definition, owned));
        TracepointAction.Register(this);
    }

    private TracepointRegistration? GetTracepointRegistration(LineBreakpoint breakpoint) =>
        breakpoint.Action is { } action && _tracepointActions.TryGetValue(action, out var registration) &&
        registration.BreakpointId == breakpoint.Id ? registration : null;

    private void CaptureTracepoint(LineBreakpoint breakpoint, SessionState hitSessionState, bool executionStatus)
    {
        if (_activeEventWriter is not { } writer || _tracepointHits > TracepointHitLimit ||
            GetTracepointRegistration(breakpoint) is not { } registration ||
            !ReferenceEquals(_runspace.Debugger.GetBreakpoint(breakpoint.Id), breakpoint) ||
            OwnedDebuggerNativeContext.GetLineActionHit(breakpoint, _runspace.Debugger.GetCallStack()) is not { } hit ||
            hit.Position is not { File: { Length: > 0 } path } ||
            !SameBreakpointPath(path, breakpoint.Script) || hit.Position.StartLineNumber != breakpoint.Line)
        {
            return;
        }

        if (registration.Owned is { } owned)
        {
            if (!ReferenceEquals(owned.Point, breakpoint) || hit.Position.StartColumnNumber != breakpoint.Column ||
                !string.Equals(hit.Position.StartScriptPosition.GetFullScript(), owned.Invocation.Request.ExpectedSavedFileText,
                    StringComparison.Ordinal))
            {
                return;
            }
            lock (_debugSync)
            {
                if (!CanCaptureOwnedTracepoint(owned, writer)) return;
            }
        }

        var values = _tracepointHits == TracepointHitLimit ? [] :
            ReadTracepointValues(registration, hit.Frame, hitSessionState, executionStatus);
        if (registration.Owned is { } binding)
        {
            lock (_debugSync)
            {
                // Detach/retirement wins even if the running action already read its passive values.
                if (CanCaptureOwnedTracepoint(binding, writer)) PublishTracepoint(writer, breakpoint, registration, values);
            }
        }
        else
        {
            PublishTracepoint(writer, breakpoint, registration, values);
        }
    }

    private bool CanCaptureOwnedTracepoint(OwnedScriptBreakpointBinding binding, ExecutionEventStream writer) =>
        CanCaptureOwnedTracepoint(binding.Invocation, writer) && binding.Invocation.EntryPublished;

    // Caller holds _debugSync. Before entry is published the native stop must establish
    // its own exact frame; subsequent snapshots also require the established owner thread.
    private bool CanCaptureOwnedTracepoint(OwnedDebugInvocation invocation, ExecutionEventStream writer) =>
        ReferenceEquals(_activeEventWriter, writer) &&
        (!invocation.EntryPublished || ReferenceEquals(invocation.EntryExecutionThread, Thread.CurrentThread)) &&
        invocation.Lease is { } lease && OwnsRunningInvocation(lease);

    private PendingSteppedTrace? SnapshotSteppedTrace(OwnedDebugInvocation invocation, DebuggerStopEventArgs stop,
        ExecutionEventStream writer)
    {
        if (stop.Breakpoints.Count != 0 || _tracepointHits > TracepointHitLimit ||
            invocation.Request.SourcePath is not { } expectedPath || !SameBreakpointPath(stop.InvocationInfo.ScriptName, expectedPath) ||
            invocation.NativeBreakpoints.FirstOrDefault(binding => binding.IsTracepoint && binding.Point is LineBreakpoint line &&
                line.Line == stop.InvocationInfo.ScriptLineNumber &&
                line.Column == stop.InvocationInfo.OffsetInLine) is not { Point: LineBreakpoint point } binding)
        {
            return null;
        }
        lock (_debugSync)
        {
            if (_debuggerPauseRequested || !CanCaptureOwnedTracepoint(invocation, writer)) return null;
        }

        var debugger = _runspace.Debugger;
        if (!ReferenceEquals(debugger.GetBreakpoint(point.Id), point) ||
            GetTracepointRegistration(point) is not { } registration || !ReferenceEquals(registration.Owned, binding) ||
            OwnedDebuggerNativeContext.GetSteppedLineHit(debugger, stop, point) is not { } hit ||
            hit.Position is not { File: { Length: > 0 } path } ||
            !SameBreakpointPath(path, point.Script) ||
            (hit.Position.StartLineNumber, hit.Position.StartColumnNumber) != (point.Line, point.Column) ||
            !string.Equals(hit.Position.StartScriptPosition.GetFullScript(), invocation.Request.ExpectedSavedFileText,
                StringComparison.Ordinal))
        {
            return null;
        }

        // Collect before debugger commands can change the paused scope. The stored
        // frame is exact; inherited lookup and debugger-modified automatic values are not.
        var values = _tracepointHits == TracepointHitLimit ? [] :
            ReadTracepointValues(registration, hit.Frame, hitSessionState: null, executionStatus: null,
                OwnedDebuggerNativeContext.GetCurrentFrameStoredVariables(hit.Frame));
        return new(binding, point, registration, values);
    }

    private static TracepointValue[] ReadTracepointValues(TracepointRegistration registration, CallStackFrame frame,
        SessionState? hitSessionState, bool? executionStatus, IReadOnlyDictionary<string, PSVariable>? exactScopeVariables = null)
    {
        var paths = registration.Definition.Paths;
        var values = new TracepointValue[paths.Length];
        if (values.Length != 0)
        {
            var frameVariables = frame.GetFrameVariables();
            for (var index = 0; index < values.Length; index++)
            {
                var name = registration.Info.Variables[index];
                var path = paths[index];
                var lookup = path.Root;
                if (lookup == "?")
                {
                    values[index] = executionStatus is { } status && path.Accesses.Length == 0
                        ? new TracepointValue(name, "System.Boolean", status.ToString(), true)
                        : new TracepointValue(name, string.Empty, "<unavailable>", false);
                    continue;
                }

                // PowerShell injects this variable before raising the stop event and
                // removes it before resuming. It is not a value at the traced statement.
                if (executionStatus is null && lookup.Equals("PSDebugContext", StringComparison.OrdinalIgnoreCase))
                {
                    values[index] = new TracepointValue(name, string.Empty, "<unavailable>", false);
                    continue;
                }

                var variable = frameVariables.GetValueOrDefault(lookup) ?? exactScopeVariables?.GetValueOrDefault(lookup);
                // The action has a child scope. Its own automatic variables are not hit values.
                if (variable is null && !ActionAutomaticVariables.Contains(lookup))
                {
                    variable = hitSessionState?.PSVariable.Get(lookup);
                }

                if (variable is null || !IsStoredDebuggerVariable(variable) || !path.TryRead(variable.Value, out var value))
                {
                    values[index] = new TracepointValue(name, string.Empty, "<unavailable>", false);
                    continue;
                }

                var (typeName, display) = DebuggerLocalPreview.Describe(value);
                values[index] = new TracepointValue(name, LimitTracepointText(typeName),
                    display is null ? "<type only>" : LimitTracepointText(display), true);
            }
        }
        return values;
    }

    private void PublishTracepoint(ExecutionEventStream writer, LineBreakpoint breakpoint,
        TracepointRegistration registration, TracepointValue[] values)
    {
        if (_tracepointHits > TracepointHitLimit) return;
        var timestamp = DateTimeOffset.UtcNow;
        if (_tracepointHits++ == TracepointHitLimit)
        {
            WriteEvent(writer, new TracepointLimitReachedEvent(TracepointHitLimit, timestamp));
            return;
        }
        var message = registration.Definition.Template?.Render(values) ?? registration.Info.Message;
        WriteEvent(writer, new TracepointHitEvent(new TracepointHit(breakpoint.Id, breakpoint.HitCount,
            breakpoint.Script, breakpoint.Line, message, Array.AsReadOnly(values))
        {
            OwnedVisit = registration.Owned is { } binding ? ++binding.TraceVisitCount : null
        }, timestamp));
    }

    private static readonly HashSet<string> ActionAutomaticVariables = new(StringComparer.OrdinalIgnoreCase)
    {
        "_", "args", "input", "MyInvocation", "PSScriptRoot", "PSCommandPath"
    };

    private static string LimitTracepointText(string text)
    {
        if (text.Length <= TracepointTextLimit)
        {
            return text;
        }

        var length = char.IsSurrogatePair(text, TracepointTextLimit - 1) ? TracepointTextLimit - 1 : TracepointTextLimit;
        return text[..length];
    }

    private sealed record TracepointDefinition(TracepointInfo Info, TracepointCapturePath[] Paths, TracepointMessageTemplate? Template);

    private sealed record PendingSteppedTrace(OwnedScriptBreakpointBinding Binding, LineBreakpoint Point, TracepointRegistration Registration,
        TracepointValue[] Values);

    private sealed record TracepointRegistration(int BreakpointId, TracepointDefinition Definition, OwnedScriptBreakpointBinding? Owned)
    {
        public TracepointInfo Info => Definition.Info;
    }

    // Public only so the native action can call it. The weak mapping adds no runspace commands or variables.
    public static class TracepointAction
    {
        private static readonly ConditionalWeakTable<Runspace, PowerShellSession> Sessions = new();

        internal static void Register(PowerShellSession session) => Sessions.TryAdd(session._runspace, session);

        internal static void Unregister(PowerShellSession session) => Sessions.Remove(session._runspace);

        public static bool Capture(LineBreakpoint breakpoint, SessionState hitSessionState, bool executionStatus)
        {
            if (breakpoint is not null && hitSessionState is not null && Runspace.DefaultRunspace is { } runspace &&
                runspace.Debugger.InBreakpoint && Sessions.TryGetValue(runspace, out var session))
            {
                session.CaptureTracepoint(breakpoint, hitSessionState, executionStatus);
            }

            return false;
        }
    }
}
