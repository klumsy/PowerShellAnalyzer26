using System.Management.Automation;
using System.Management.Automation.Language;
using System.Management.Automation.Runspaces;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using PowerShellAnalyzer.Application.Models;
using NativePowerShell = System.Management.Automation.PowerShell;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private static IReadOnlyList<(OwnedScriptBreakpoint Spec, int Column)> ResolveOwnedScriptBreakpoints(OwnedDebugInvocation? invocation)
    {
        if (invocation is not { Breakpoints.Count: > 0 })
        {
            return [];
        }

        if (invocation.Breakpoints.Any(point => point.Line < 1 || point.HitFilter is { IsValid: false } ||
                point.Tracepoint is not null && (point.HitFilter is not null || point.Condition is not null)) ||
            invocation.Breakpoints.Select(point => (point.Line, IsTracepoint: point.Tracepoint is not null)).Distinct().Count() != invocation.Breakpoints.Count)
        {
            throw new DebugSourceVerificationException("Invalid or duplicate owned breakpoint locations or hit rules.");
        }
        var source = invocation.Request.ExpectedSavedFileText!;
        var sourceLineCount = 0;
        foreach (var _ in source.AsSpan().EnumerateLines())
        {
            sourceLineCount++;
        }
        ILookup<int, int>? columnsByLine = null;
        var locations = new List<(OwnedScriptBreakpoint Spec, int Column)>();
        foreach (var spec in invocation.Breakpoints.OrderBy(point => point.Line))
        {
            if (spec is { Condition: null, HitFilter: null, Tracepoint: null })
            {
                // F9 describes a line, not a statement. Let the engine bind it in the executing block.
                if (spec.Line <= sourceLineCount)
                {
                    locations.Add((spec, 0));
                }
                continue;
            }

            columnsByLine ??= FindExecutableStatementStarts(source).ToLookup(
                position => position.StartLineNumber, position => position.StartColumnNumber);
            var columns = columnsByLine[spec.Line].Distinct().Take(2).ToArray();
            if (columns is [var column])
            {
                locations.Add((spec, column));
            }
            else if (spec.Condition is not null || spec.Tracepoint is not null)
            {
                throw new DebugSourceVerificationException(
                    $"The owned {(spec.Tracepoint is not null ? "tracepoint" : "reviewed conditional breakpoint")} at line {spec.Line} requires exactly one executable statement on that line.");
            }
        }
        return locations;
    }

    private void InstallOwnedScriptBreakpoints(OwnedDebugInvocation invocation,
        IReadOnlyList<(OwnedScriptBreakpoint Spec, int Column)> locations)
    {
        // Compile the entire plan without discovery before registering any native breakpoint.
        var plans = locations.Select(location => PrepareOwnedBreakpointAction(location.Spec, location.Column)).ToArray();
        // These IDs belong only to this invocation, never to the workbench or its persistence.
        foreach (var (spec, column, action, actionSource, conditionKey, trace) in plans)
        {
            var point = new LineBreakpoint(invocation.Request.SourcePath!, spec.Line, column, action);
            var binding = new OwnedScriptBreakpointBinding(invocation, point, spec.HitFilter, actionSource, conditionKey,
                isTracepoint: trace is not null);
            // Set notifies SDK observers after registration and can throw without returning the point.
            invocation.NativeBreakpoints.Add(binding);
            if (action is not null && trace is not null)
            {
                RegisterTracepointAction(action, point.Id, trace, binding);
            }
            else if (action is not null)
            {
                _breakpointPolicies.Add(action, new(spec.Condition, spec.HitFilter));
            }
            _runspace.Debugger.SetBreakpoints([point]);
            if (!ReferenceEquals(_runspace.Debugger.GetBreakpoint(point.Id), point))
            {
                throw new DebugSourceVerificationException($"PowerShell could not bind the owned breakpoint at line {spec.Line}.");
            }
            if (action is not null && trace is null)
            {
                OwnedBreakpointHitAction.Register(binding);
            }
        }
    }

    private const string OwnedHitBridge = "[PowerShellAnalyzer.PowerShell.PowerShellSession+OwnedBreakpointHitAction]";

    private static (OwnedScriptBreakpoint Spec, int Column, ScriptBlock? Action, string? Source, string? ConditionKey, TracepointDefinition? Trace)
        PrepareOwnedBreakpointAction(OwnedScriptBreakpoint spec, int column)
    {
        if (spec.Tracepoint is { } trace)
        {
            return (spec, column, CreateTracepointAction(), null, null, PrepareTracepoint(trace));
        }
        if (spec.Condition is null && spec.HitFilter is null)
        {
            return (spec, column, null, null, null, null);
        }

        var key = Guid.NewGuid().ToString("N");
        if (spec.Condition is { } condition &&
            (CommandSignatureContext.ParseWithoutDiscovery(condition, out _, out var errors) is not
                { ParamBlock: null, BeginBlock: null, ProcessBlock: null, CleanBlock: null, UsingStatements.Count: 0,
                    EndBlock: { Unnamed: true, Statements: [PipelineAst { PipelineElements: [CommandExpressionAst { Redirections.Count: 0 }] }] } } expression ||
             errors.Length != 0 || condition.Contains("#requires", StringComparison.OrdinalIgnoreCase) ||
             expression.Find(node => node is BreakStatementAst or ContinueStatementAst or ReturnStatementAst or ExitStatementAst or
                 UsingExpressionAst, searchNestedScriptBlocks: true) is not null))
        {
            throw new DebugSourceVerificationException($"The owned condition at line {spec.Line} needs a single expression without discovery directives or explicit flow control.");
        }

        // An unavailable bridge requests a callback without admission. The callback fails closed.
        var source = spec.Condition is null ? $$"""
            # Private hit guard {{key}}
            try {
                if ($ExecutionContext.SessionState.LanguageMode -ne 'FullLanguage' -or
                    {{OwnedHitBridge}}::ShouldBreak($_)) { break }
            } catch { break }
            """ : $$"""
            # Private condition guard {{key}}
            try {
                if ($ExecutionContext.SessionState.LanguageMode -ne 'FullLanguage') { break }
                try {
                    if ({{OwnedHitBridge}}::TryEnterCondition($_, '{{key}}')) {
                        if ((
                            {{spec.Condition}}
                        )) {
                            if ($ExecutionContext.SessionState.LanguageMode -ne 'FullLanguage' -or
                                {{OwnedHitBridge}}::AcceptCondition('{{key}}')) { break }
                        }
                        if ($ExecutionContext.SessionState.LanguageMode -ne 'FullLanguage') { break }
                    } elseif ($ExecutionContext.SessionState.LanguageMode -ne 'FullLanguage' -or
                        {{OwnedHitBridge}}::NeedsConditionFault($_)) {
                        break
                    }
                } finally {
                    if ($ExecutionContext.SessionState.LanguageMode -eq 'FullLanguage' -and
                        {{OwnedHitBridge}}::ReleaseCondition('{{key}}')) {}
                }
                if ({{OwnedHitBridge}}::HasUnreleasedCondition('{{key}}')) { break }
            } catch {
                try {
                    if ({{OwnedHitBridge}}::HasUnreleasedCondition('{{key}}')) { break }
                } catch { break }
            }
            """;
        if (CommandSignatureContext.ParseWithoutDiscovery(source, out _, out var actionErrors) is not { } ast || actionErrors.Length != 0)
        {
            throw new DebugSourceVerificationException($"Could not compile the owned breakpoint at line {spec.Line}.");
        }
        var action = ast.GetScriptBlock();
        action.DebuggerHidden = true;
        return (spec, column, action, source, spec.Condition is null ? null : key, null);
    }

    private void ClearOwnedScriptBreakpoints(OwnedDebugInvocation invocation)
    {
        List<Exception>? failures = null;
        try
        {
            foreach (var binding in invocation.NativeBreakpoints)
            {
                var point = binding.Point;
                try
                {
                    OwnedBreakpointHitAction.Unregister(point);
                    if (ReferenceEquals(_runspace.Debugger.GetBreakpoint(point.Id), point))
                    {
                        _runspace.Debugger.RemoveBreakpoint(point);
                    }
                }
                catch (Exception error)
                {
                    // A synchronous removal observer can throw after the SDK removes the point.
                    (failures ??= []).Add(error);
                }
                finally
                {
                    // Retain the policy through the removal notification, not beyond teardown.
                    if (point.Action is { } action)
                    {
                        _breakpointPolicies.Remove(action);
                        if (binding.IsTracepoint) _tracepointActions.Remove(action);
                    }
                }
            }
        }
        finally
        {
            invocation.NativeBreakpoints.Clear();
        }

        if (failures is [var failure])
        {
            ExceptionDispatchInfo.Throw(failure);
        }
        if (failures is not null)
        {
            throw new AggregateException("Multiple owned breakpoint removals failed.", failures);
        }
    }

    private bool TryAdmitOwnedHit(OwnedScriptBreakpointBinding binding, bool evaluateCondition)
    {
        var debugger = _runspace.Debugger;
        var originalRunspace = Runspace.DefaultRunspace;
        if (originalRunspace is null || !ReferenceEquals(originalRunspace, _runspace) || !debugger.InBreakpoint ||
            !ReferenceEquals(debugger.GetBreakpoint(binding.Point.Id), binding.Point))
        {
            return false;
        }

        lock (_debugSync)
        {
            if (binding.Invocation.Lease is not { } lease || !OwnsRunningInvocation(lease))
            {
                return false;
            }
        }

        // DebuggerHidden does not hide the action frame from this API. Prove it, then inspect
        // exactly the next frame, never a matching caller farther down the stack.
        using var frames = debugger.GetCallStack().GetEnumerator();
        var point = binding.Point;
        var action = frames.MoveNext() && IsOwnedActionFrame(binding, frames.Current) ? frames.Current : null;
        var verified = action is not null && frames.MoveNext() && IsOwnedHitFrame(binding, frames.Current) &&
            (!evaluateCondition || (action.Position?.StartLineNumber == binding.EnterLine && Runspace.CanUseDefaultRunspace));
        var injectedSlot = evaluateCondition && verified ? OwnedDebuggerNativeContext.FindInjectedBreakpointSlot(action!, point) : null;

        lock (_debugSync)
        {
            if (binding.Invocation.Lease is not { } lease || !OwnsRunningInvocation(lease))
            {
                return false;
            }
            binding.AdmittedHitCount = null;
            binding.UnverifiedConditionHitCount = null;
            if (!verified)
            {
                // Do not let an unverified dispatch silently consume a hit, even if below N.
                if (evaluateCondition)
                {
                    binding.UnverifiedConditionHitCount = point.HitCount;
                }
                return !evaluateCondition;
            }
            var count = point.HitCount;
            var matches = binding.HitFilter switch
            {
                null => true,
                { Mode: BreakpointHitMode.Exactly } filter => count == filter.Count,
                { Mode: BreakpointHitMode.AtLeast } filter => count >= filter.Count,
                { Mode: BreakpointHitMode.Multiple } filter => count % filter.Count == 0,
                _ => false
            };
            if (!matches)
            {
                return false;
            }
            if (evaluateCondition)
            {
                if (injectedSlot is not { } slot)
                {
                    binding.UnverifiedConditionHitCount = count;
                    return false;
                }
                if (binding.Invocation.EvaluatingCondition is not null || binding.Invocation.Pipeline is not { } pipeline)
                {
                    return false;
                }
                var admission = new OwnedConditionAdmission(binding, count, originalRunspace, pipeline);
                if (!OwnedBreakpointHitAction.TryCaptureCondition(admission))
                {
                    return false;
                }
                // Unset only the engine-injected action variable. Native lookup then supplies the
                // caller's item (including inheritance, $PSItem aliasing, or a genuinely unset value).
                if (!slot.TryClear())
                {
                    admission.Retire();
                    binding.UnverifiedConditionHitCount = count;
                    return false;
                }
                binding.Invocation.EvaluatingCondition = admission;
            }
            else
            {
                binding.AdmittedHitCount = count;
            }
            return true;
        }
    }

    internal sealed class OwnedConditionAdmission(OwnedScriptBreakpointBinding binding, int count, Runspace originalRunspace,
        NativePowerShell pipeline)
    {
        private volatile bool _retired;
        internal OwnedScriptBreakpointBinding Binding { get; } = binding;
        internal int Count { get; } = count;
        internal Runspace OriginalRunspace { get; } = originalRunspace;
        internal NativePowerShell Pipeline { get; } = pipeline;
        internal bool IsRetired => _retired;
        internal void Retire() => _retired = true;
    }

    private static bool IsOwnedActionFrame(OwnedScriptBreakpointBinding binding, CallStackFrame frame) =>
        string.IsNullOrEmpty(frame.ScriptName) &&
        string.Equals(frame.Position?.StartScriptPosition.GetFullScript(), binding.ActionSource, StringComparison.Ordinal);

    private static bool IsOwnedHitFrame(OwnedScriptBreakpointBinding binding, CallStackFrame frame) =>
        frame.Position is { } hit && SameCursorSourcePath(frame.ScriptName, binding.Point.Script) &&
        (hit.StartLineNumber, hit.StartColumnNumber) == (binding.Point.Line, binding.Point.Column) &&
        string.Equals(hit.StartScriptPosition.GetFullScript(), binding.Invocation.Request.ExpectedSavedFileText, StringComparison.Ordinal);

    private bool IsVerifiedOwnedBreakpoint(OwnedDebugInvocation invocation, DebugStopInfo stop,
        DebuggerStopEventArgs nativeStop, LineBreakpoint point)
    {
        // Match the innermost live user frame, not a caller or a fresh read of the current file.
        var frame = stop.CallStack.FirstOrDefault(frame => !frame.IsHostInfrastructure);
        var expected = invocation.Request.ExpectedSavedFileText;
        if (frame is null || frame.Index != stop.ActiveFrameIndex ||
            !SameCursorSourcePath(stop.ScriptPath, point.Script) || !SameCursorSourcePath(frame.ScriptPath, point.Script) ||
            (frame.Line, frame.Column) != (stop.Line, stop.Column) || stop.Line < 1 || stop.Column < 1 ||
            !string.Equals(frame.DataTips?.SourceText, expected, StringComparison.Ordinal))
        {
            return false;
        }

        return point.Column == 0
            ? OwnedDebuggerNativeContext.GetBoundPlainLineHit(_runspace.Debugger, nativeStop, point) is { } position &&
                (stop.Line, stop.Column) == (position.StartLineNumber, position.StartColumnNumber) &&
                SameCursorSourcePath(position.File, point.Script) &&
                string.Equals(position.StartScriptPosition.GetFullScript(), expected, StringComparison.Ordinal)
            : (stop.Line, stop.Column) == (point.Line, point.Column);
    }

    internal sealed class OwnedScriptBreakpointBinding(OwnedDebugInvocation invocation, LineBreakpoint point,
        BreakpointHitFilter? hitFilter, string? actionSource, string? conditionKey, bool isTracepoint)
    {
        internal OwnedDebugInvocation Invocation { get; } = invocation;
        internal LineBreakpoint Point { get; } = point;
        internal bool IsTracepoint { get; } = isTracepoint;
        internal BreakpointHitFilter? HitFilter { get; } = hitFilter;
        internal string? ActionSource { get; } = actionSource;
        internal string? ConditionKey { get; } = conditionKey;
        internal int EnterLine { get; } = FindBridgePredicateLine(point.Action, conditionKey, nameof(OwnedBreakpointHitAction.TryEnterCondition));
        internal int AcceptLine { get; } = FindBridgePredicateLine(point.Action, conditionKey, nameof(OwnedBreakpointHitAction.AcceptCondition));
        internal int ReleaseLine { get; } = FindBridgePredicateLine(point.Action, conditionKey, nameof(OwnedBreakpointHitAction.ReleaseCondition));
        internal int? AdmittedHitCount { get; set; } // _debugSync
        internal int? UnverifiedConditionHitCount { get; set; } // _debugSync
        internal int TraceVisitCount { get; set; } // _debugSync; includes verified visits skipped by native stepping

        private static int FindBridgePredicateLine(ScriptBlock? action, string? key, string method)
        {
            if (key is null || action?.Ast.Find(node => node is InvokeMemberExpressionAst { Static: true,
                    Member: StringConstantExpressionAst member, Arguments: [.., StringConstantExpressionAst argument] } &&
                member.Value == method && argument.Value == key, searchNestedScriptBlocks: true) is not { } call)
            {
                return 0;
            }
            for (var node = call.Parent; node is not null; node = node.Parent)
            {
                if (node is IfStatementAst test)
                {
                    return test.Clauses[0].Item1.Extent.StartLineNumber;
                }
            }
            return 0;
        }
    }

    // Public only for the native action. The weak registration is keyed by the exact private SDK object.
    public static class OwnedBreakpointHitAction
    {
        private static readonly ConditionalWeakTable<LineBreakpoint, OwnedScriptBreakpointBinding> Bindings = new();
        // Native actions are synchronous on the hit thread. The invocation owns the strong
        // reference so an epilogue that cannot run does not root a retired invocation on that thread.
        [ThreadStatic] private static WeakReference<OwnedConditionAdmission>? _threadCondition;

        internal static void Register(OwnedScriptBreakpointBinding binding) => Bindings.Add(binding.Point, binding);
        internal static void Unregister(LineBreakpoint point) => Bindings.Remove(point);

        internal static bool TryCaptureCondition(OwnedConditionAdmission admission)
        {
            if (_threadCondition?.TryGetTarget(out var current) == true && !current.IsRetired)
            {
                return false;
            }
            _threadCondition = new(admission);
            return true;
        }

        private static OwnedConditionAdmission? GetCapturedCondition(string key) =>
            _threadCondition?.TryGetTarget(out var hit) == true && !hit.IsRetired && hit.Binding.ConditionKey == key ? hit : null;

        internal static OwnedScriptBreakpointBinding? GetRegisteredBinding(LineBreakpoint point) =>
            Bindings.TryGetValue(point, out var binding) ? binding : null;

        public static bool ShouldBreak(LineBreakpoint point) => point is not null && GetRegisteredBinding(point) is { ConditionKey: null } binding &&
            binding.Invocation.Owner.TryAdmitOwnedHit(binding, evaluateCondition: false);

        public static bool TryEnterCondition(LineBreakpoint point, string key) => point is not null &&
            GetRegisteredBinding(point) is { ConditionKey: not null } binding && binding.ConditionKey == key &&
            binding.Invocation.Owner.TryAdmitOwnedHit(binding, evaluateCondition: true);

        public static bool NeedsConditionFault(object? point)
        {
            if (point is not LineBreakpoint line || GetRegisteredBinding(line) is not { ConditionKey: not null } binding)
            {
                return false;
            }
            var owner = binding.Invocation.Owner;
            lock (owner._debugSync)
            {
                return binding.UnverifiedConditionHitCount == line.HitCount &&
                    binding.Invocation.Lease is { } lease && owner.OwnsRunningInvocation(lease);
            }
        }

        public static bool HasUnreleasedCondition(string key)
        {
            if (GetCapturedCondition(key) is not { } hit)
            {
                return false;
            }
            var invocation = hit.Binding.Invocation;
            lock (invocation.Owner._debugSync)
            {
                // A normal false or throwing condition released the reservation in finally.
                // A failed epilogue must request a native failure callback instead of continuing.
                return ReferenceEquals(invocation.EvaluatingCondition, hit);
            }
        }

        private static OwnedConditionAdmission? FindCondition(string key, bool releasing)
        {
            if (GetCapturedCondition(key) is not { } hit)
            {
                return null;
            }
            // The expression may have replaced Runspace.DefaultRunspace. Prove the epilogue
            // against the debugger captured by the admitted hit, not the mutable default.
            var debugger = hit.OriginalRunspace.Debugger;
            if (!debugger.InBreakpoint)
            {
                return null;
            }

            // A condition can read its breakpoint and action text. Do not let it impersonate
            // the generated epilogue by calling the bridge from inside the expression.
            using var frames = debugger.GetCallStack().GetEnumerator();
            var line = releasing ? hit.Binding.ReleaseLine : hit.Binding.AcceptLine;
            return line > 0 && frames.MoveNext() && frames.Current.Position?.StartLineNumber == line &&
                IsOwnedActionFrame(hit.Binding, frames.Current) && frames.MoveNext() && IsOwnedHitFrame(hit.Binding, frames.Current)
                ? hit : null;
        }

        public static bool AcceptCondition(string key)
        {
            if (FindCondition(key, releasing: false) is not { } hit)
            {
                return false;
            }
            var binding = hit.Binding;
            var owner = binding.Invocation.Owner;
            lock (owner._debugSync)
            {
                if (binding.Invocation.Lease is not { } lease || !owner.OwnsRunningInvocation(lease) ||
                    !ReferenceEquals(binding.Invocation.EvaluatingCondition, hit) || binding.Point.HitCount != hit.Count)
                {
                    return false;
                }
                binding.AdmittedHitCount = hit.Count;
                return true;
            }
        }

        public static bool ReleaseCondition(string key)
        {
            if (FindCondition(key, releasing: true) is not { } hit)
            {
                return false;
            }
            var binding = hit.Binding;
            var invocation = binding.Invocation;
            var owner = invocation.Owner;
            var original = hit.OriginalRunspace;
            var originalIsOpen = original.RunspaceStateInfo.State == RunspaceState.Opened;
            lock (owner._debugSync)
            {
                if (!ReferenceEquals(invocation.EvaluatingCondition, hit))
                {
                    return false;
                }
                if (!originalIsOpen || !ReferenceEquals(original, owner._runspace) || !owner.OwnsBoundInvocation(invocation, hit.Pipeline))
                {
                    throw new InvalidOperationException("The owned condition no longer has its original execution context.");
                }

                // This is the verified engine thread's ambient pointer, not a script variable.
                // Restore only the captured local default; never mutate or enter the redirected runspace.
                if (!ReferenceEquals(Runspace.DefaultRunspace, original))
                {
                    Runspace.DefaultRunspace = original;
                }
            }
            if (!Runspace.CanUseDefaultRunspace || !ReferenceEquals(original.Debugger.GetBreakpoint(binding.Point.Id), binding.Point))
            {
                throw new InvalidOperationException("The owned condition no longer has its original execution context or breakpoint.");
            }
            lock (owner._debugSync)
            {
                if (ReferenceEquals(invocation.EvaluatingCondition, hit))
                {
                    invocation.RetireCondition();
                    _threadCondition = null;
                }
            }
            return false;
        }
    }
}
